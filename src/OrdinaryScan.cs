using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace DiskDesk {
    // Keep one total per directory. File paths are materialized only for the open listing.
    internal sealed class OrdinaryScan {
        sealed class Folder {
            internal string Path;
            internal Folder Parent;
            internal long Bytes;
            internal int Unreadable;
        }
        readonly Dictionary<string,Folder> folders=new Dictionary<string,Folder>(StringComparer.Ordinal);
        internal long FileCount;
        internal int DirectoryCount { get { return folders.Count; } }
        internal int SkippedDirectories, SkippedLinks;
        internal bool FromFileTable;
        internal int IncompleteRecords;
        internal bool Contains(string path){return folders.ContainsKey(path);}

        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct FindData {
            internal FileAttributes Attributes;
            internal System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
            internal uint SizeHigh, SizeLow, Reserved0, Reserved1;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] internal string Name;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=14)] internal string ShortName;
            internal bool Link {get{return (Attributes&FileAttributes.ReparsePoint)!=0;}}
            internal bool Directory {get{return (Attributes&FileAttributes.Directory)!=0;}}
            internal long Length {get{return ((long)SizeHigh<<32)|SizeLow;}}
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern IntPtr FindFirstFileExW(string pattern,int info,out FindData data,int search,IntPtr filter,uint flags);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool FindNextFileW(IntPtr search,out FindData data);
        [DllImport("kernel32.dll")] static extern bool FindClose(IntPtr search);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern uint GetFileAttributesW(string path);

        static int Enumerate(string path,CancellationToken token,Action<FindData> visit) {
            token.ThrowIfCancellationRequested();
            string extended=@"\\?\"+path;
            uint attrs=GetFileAttributesW(extended);
            if(attrs==UInt32.MaxValue)return Marshal.GetLastWin32Error();
            if((attrs&(uint)FileAttributes.ReparsePoint)!=0)return 1920;
            FindData item;
            var handle=FindFirstFileExW(extended.TrimEnd('\\')+@"\*",1,out item,0,IntPtr.Zero,2);
            if(handle==new IntPtr(-1)){
                int error=Marshal.GetLastWin32Error();
                return error==2?0:error;
            }
            try {
                do {
                    token.ThrowIfCancellationRequested();
                    if(item.Name!="." && item.Name!="..")visit(item);
                }while(FindNextFileW(handle,out item));
                int error=Marshal.GetLastWin32Error();
                return error==18?0:error;
            }finally{FindClose(handle);}
        }
        internal static OrdinaryScan Build(string path,CancellationToken token,Action<string> progress) {
            token.ThrowIfCancellationRequested();
            Clean.CheckChain(path);
            var scan=new OrdinaryScan();
            var order=new List<Folder>{new Folder{Path=path}};
            var clock=Stopwatch.StartNew();
            for(int i=0;i<order.Count;i++) {
                Folder folder=order[i];
                scan.folders[folder.Path]=folder;
                int error=Enumerate(folder.Path,token,item=>{
                    if(item.Link){scan.SkippedLinks++;return;}
                    if(item.Directory)order.Add(new Folder{Path=Path.Combine(folder.Path,item.Name),Parent=folder});
                    else{folder.Bytes+=item.Length;scan.FileCount++;}
                });
                if(error!=0) {
                    folder.Unreadable++;scan.SkippedDirectories++;
                    if(i==0)throw new IOException("无法完整读取 "+path+"："+new Win32Exception(error).Message);
                }
                if(clock.ElapsedMilliseconds>=350) {
                    if(progress!=null)progress("普通扫描中　已读取 "+(i+1).ToString("N0")+" 个目录、"+scan.FileCount.ToString("N0")+" 个文件");
                    clock.Restart();
                }
            }
            for(int i=order.Count-1;i>0;i--) {
                var folder=order[i];
                folder.Parent.Bytes+=folder.Bytes;
                folder.Parent.Unreadable+=folder.Unreadable;
            }
            return scan;
        }
        internal static OrdinaryScan FromNtfs(string root,NtfsTotals totals,CancellationToken token) {
            var scan=new OrdinaryScan{FromFileTable=true,FileCount=totals.Files,SkippedLinks=totals.Links,
                IncompleteRecords=totals.Incomplete};
            var paths=new string[totals.Folders.Count];
            for(int i=0;i<paths.Length;i++){
                token.ThrowIfCancellationRequested();
                var folder=totals.Folders[i];
                string path=i==0?root:Path.Combine(paths[folder.Parent],folder.Name);
                paths[i]=path;
                scan.folders[path]=new Folder{Path=path,Bytes=folder.Bytes,Unreadable=totals.Incomplete};
            }
            return scan;
        }
        internal List<Entry> List(string path,CancellationToken token) {
            Clean.CheckChain(path);
            var rows=new List<Entry>();
            int error=Enumerate(path,token,item=>{
                var row=new Entry{Name=item.Name,FullPath=Path.Combine(path,item.Name),Folder=item.Directory,Link=item.Link,Percent=-1};
                if(!row.Link) {
                    if(!row.Folder)row.Size=item.Length;
                    else {
                        Folder folder;
                        if(folders.TryGetValue(row.FullPath,out folder)) {
                            row.Partial=folder.Unreadable>0;
                            if(!row.Partial || folder.Bytes>0)row.Size=folder.Bytes;
                        }
                    }
                }
                rows.Add(row);
            });
            if(error!=0)throw new IOException("无法完整读取 "+path+"："+new Win32Exception(error).Message);
            return rows.OrderByDescending(row=>row.Size).ThenBy(row=>row.Name,StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
}
