using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using FILETIME=System.Runtime.InteropServices.ComTypes.FILETIME;

namespace DiskDesk {
    internal struct FileSnapshot {
        internal ulong Volume, IdLow, IdHigh;
        internal bool ExtendedId;
        internal long Size, CreationTime, WriteTime;
        internal FileAttributes Attributes;
        internal uint Links;

        internal bool Matches(FileSnapshot current) {
            return Volume==current.Volume && IdLow==current.IdLow && IdHigh==current.IdHigh &&
                ExtendedId==current.ExtendedId && Size==current.Size &&
                CreationTime==current.CreationTime && WriteTime==current.WriteTime;
        }
    }

    internal static class CleanupFile {
        [StructLayout(LayoutKind.Sequential)]
        struct HandleInfo {
            public uint Attributes;
            public FILETIME Created, Accessed, Written;
            public uint Volume, SizeHigh, SizeLow, Links, IdHigh, IdLow;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct FileIdInfo {
            public ulong Volume, Low, High;
        }

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle file,out HandleInfo info);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int kind,out FileIdInfo info,uint bytes);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern uint GetFinalPathNameByHandle(SafeFileHandle handle,StringBuilder path,uint size,uint flags);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle file,int kind,ref byte disposition,uint size);

        internal static SafeFileHandle Open(string path,bool forDelete) {
            const uint readAttributes=0x80, delete=0x10000, openExisting=3, openReparsePoint=0x00200000;
            var handle=CreateFile(@"\\?\"+path,forDelete?readAttributes|delete:readAttributes,forDelete?0u:7u,
                IntPtr.Zero,openExisting,openReparsePoint,IntPtr.Zero);
            if(!handle.IsInvalid)return handle;
            int error=Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error);
        }
        internal static void VerifyPath(SafeFileHandle handle,string path) {
            var final=new StringBuilder(32768);
            uint length=GetFinalPathNameByHandle(handle,final,(uint)final.Capacity,0);
            if(length==0 || length>=final.Capacity || !final.ToString().Equals(@"\\?\"+path,StringComparison.OrdinalIgnoreCase))
                throw new IOException("实际文件路径与预览不一致");
        }
        internal static FileSnapshot Read(SafeFileHandle handle) {
            HandleInfo info;
            if(!GetFileInformationByHandle(handle,out info))throw new Win32Exception();
            FileIdInfo id;
            // Prefer the full ID so files on ReFS cannot collide through their 64-bit IDs.
            bool extended=GetFileInformationByHandleEx(handle,18,out id,24);
            if(!extended){
                int error=Marshal.GetLastWin32Error();
                if(error!=1 && error!=50 && error!=87 && error!=120 && error!=124)throw new Win32Exception(error);
                id=new FileIdInfo{Volume=info.Volume,Low=((ulong)info.IdHigh<<32)|info.IdLow};
            }
            if(id.Low==0 && id.High==0)throw new IOException("无法验证文件身份");
            return new FileSnapshot{Volume=id.Volume,IdLow=id.Low,IdHigh=id.High,ExtendedId=extended,
                Size=((long)info.SizeHigh<<32)|info.SizeLow,CreationTime=FileTime(info.Created),WriteTime=FileTime(info.Written),
                Attributes=(FileAttributes)info.Attributes,Links=info.Links};
        }
        static long FileTime(FILETIME value){return ((long)value.dwHighDateTime<<32)|(uint)value.dwLowDateTime;}

        internal static void Delete(SafeFileHandle handle) {
            byte disposition=1;
            if(!SetFileInformationByHandle(handle,4,ref disposition,1))throw new Win32Exception();
        }
    }
}
