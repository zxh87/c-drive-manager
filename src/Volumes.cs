using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace DiskDesk {
    internal sealed class Volume {
        internal string Root, Id, Label, Format, Error;
        internal DriveType Type;
        internal long? Total, Free, Available;
        internal bool Ready { get { return Error==null; } }
        internal bool LocalStorage { get { return Id!=null && (Type==DriveType.Fixed || Type==DriveType.Removable); } }
        internal bool FastNtfs { get { return LocalStorage && String.Equals(Format,"NTFS",StringComparison.OrdinalIgnoreCase); } }
        internal string DisplayName {
            get {
                string name=Label;
                if(String.IsNullOrEmpty(name)){
                    switch(Type){
                        case DriveType.Removable:name="可移动磁盘";break;
                        case DriveType.Network:name="网络磁盘";break;
                        case DriveType.CDRom:name="光驱";break;
                        default:name="本地磁盘";break;
                    }
                }
                return name+" ("+Volumes.Letter(Root)+")";
            }
        }
    }

    internal static class Volumes {
        internal static readonly string SystemRoot=RootOf(Environment.SystemDirectory)??@"C:\";
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool GetVolumeNameForVolumeMountPoint(string path,StringBuilder name,int size);

        internal static string RootOf(string path){
            if(String.IsNullOrEmpty(path) || path.Length<3 || path[1]!=':' || path[2]!='\\')return null;
            char letter=Char.ToUpperInvariant(path[0]);
            return letter>='A' && letter<='Z'?letter+@":\":null;
        }
        internal static string Letter(string root){return root.Substring(0,2);}
        internal static bool OnDrive(string path,string root){return RootOf(path)==root;}
        internal static bool RootItem(string path,string name){
            string root=RootOf(path);
            return root!=null && path.Equals(Path.Combine(root,name),StringComparison.OrdinalIgnoreCase);
        }
        internal static string[] Roots(){
            return DriveInfo.GetDrives().Select(d=>RootOf(d.Name)).Where(r=>r!=null).OrderBy(r=>r).ToArray();
        }
        internal static string Id(string root){
            if(root==null || root.Length!=3 || root!=RootOf(root))return null;
            var name=new StringBuilder(64);
            return GetVolumeNameForVolumeMountPoint(root,name,name.Capacity)?name.ToString():null;
        }
        internal static bool CanRecycle(string root){
            if(Id(root)==null)return false;
            var kind=new DriveInfo(root).DriveType;
            return kind==DriveType.Fixed || kind==DriveType.Removable;
        }
        internal static Volume Read(string root){
            var volume=new Volume{Root=root};
            try{
                var drive=new DriveInfo(root);
                volume.Type=drive.DriveType;
                if(!drive.IsReady){
                    volume.Error=Letter(root)+" 未就绪。请检查磁盘连接或解锁后刷新。";
                    return volume;
                }
                volume.Id=Id(root);
                volume.Format=drive.DriveFormat;
                volume.Total=drive.TotalSize;
                volume.Free=drive.TotalFreeSpace;
                volume.Available=drive.AvailableFreeSpace;
                volume.Label=drive.VolumeLabel;
            }catch(Exception e){
                if(!(e is IOException || e is UnauthorizedAccessException))throw;
                // Capacity queries can be restricted even if directory listing works.
                if(!Directory.Exists(root))volume.Error="无法读取 "+Letter(root)+"。"+e.Message;
            }
            return volume;
        }
    }
}
