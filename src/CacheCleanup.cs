using System;
using System.IO;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace DiskDesk {
    public sealed class CacheFile : INotifyPropertyChanged {
        public string FullPath { get; internal set; }
        public string Root { get; internal set; }
        public long Allocated { get; internal set; }
        public string SizeLabel { get { return Format.Bytes(Allocated); } }
        bool selected;
        public bool Selected {
            get { return selected; }
            set {
                if(selected==value)return;
                selected=value;
                var handler=PropertyChanged;
                if(handler!=null)handler(this,new PropertyChangedEventArgs("Selected"));
            }
        }
        public event PropertyChangedEventHandler PropertyChanged;
        internal FileSnapshot Snapshot;
    }
    internal sealed class CachePreview {
        public readonly List<CacheFile> Files=new List<CacheFile>();
        public readonly List<string> Skipped=new List<string>();
        public int Recent;
    }
    internal static class CacheCleanup {
        [StructLayout(LayoutKind.Sequential)]
        struct StandardInfo { public long Allocation, Length; public uint Links; public byte DeletePending, Directory; }
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int kind,out StandardInfo info,uint bytes);

        static void VerifyRoot(string root) {
            if(!Volumes.CanRecycle(Volumes.RootOf(root)) ||
                !CleanupAdvice.DirectRoots().Contains(root,StringComparer.OrdinalIgnoreCase)) throw new IOException("目录不在可清理范围内");
            Clean.CheckChain(root);
            if (!Directory.Exists(root)) throw new IOException("目录已不存在");
        }
        static void VerifyAppClosed(string root) {
            if(CleanupAdvice.IsTemp(root))return;
            var rule=CleanupAdvice.CacheAt(root);
            foreach(string name in rule.Processes) {
                var running=Process.GetProcessesByName(name);
                foreach(var process in running)process.Dispose();
                if(running.Length>0)throw new IOException("请先完全退出 "+rule.Software+"，再预览清理");
            }
        }
        static bool Expected(Exception e){return e is IOException || e is UnauthorizedAccessException || e is Win32Exception;}
        public static CachePreview Scan(IEnumerable<string> roots,CancellationToken cancel) {
            var result=new CachePreview();
            var cutoff=DateTime.UtcNow.AddDays(-7);
            foreach(string root in roots.Distinct(StringComparer.OrdinalIgnoreCase)) {
                cancel.ThrowIfCancellationRequested();
                try {
                    if(!Directory.Exists(root))continue;
                    VerifyRoot(root); VerifyAppClosed(root);
                    var dirs=new Stack<string>(); dirs.Push(root);
                    while(dirs.Count>0) {
                        cancel.ThrowIfCancellationRequested();
                        string dir=dirs.Pop();
                        try {
                            Clean.CheckChain(dir);
                            foreach(var path in Directory.EnumerateFileSystemEntries(dir)) {
                                cancel.ThrowIfCancellationRequested();
                                try {
                                    var attrs=File.GetAttributes(path);
                                    if((attrs&FileAttributes.ReparsePoint)!=0)throw new IOException("链接或重解析点");
                                    if((attrs&FileAttributes.Directory)!=0){dirs.Push(path);continue;}
                                    if(CleanupAdvice.IsTemp(root) && File.GetLastWriteTimeUtc(path)>=cutoff){result.Recent++;continue;}
                                    result.Files.Add(Inspect(root,path,null));
                                }catch(Exception e){if(!Expected(e))throw;result.Skipped.Add(path+" · "+e.Message);}
                            }
                        }catch(Exception e){if(!Expected(e))throw;result.Skipped.Add(dir+" · "+e.Message);}
                    }
                }catch(Exception e){if(!Expected(e))throw;result.Skipped.Add(root+" · "+e.Message);}
            }
            return result;
        }
        // Preview and commit use the same checks; only a matching receipt can mark a file for deletion.
        static CacheFile Inspect(string root,string path,CacheFile prior) {
            path=Path.GetFullPath(path);
            if(!Clean.Below(path,root))throw new IOException("超出预览目录");
            using(var h=CleanupFile.Open(path,true)) {
                CleanupFile.VerifyPath(h,path);
                var info=CleanupFile.Read(h);
                StandardInfo standard;
                if(!GetFileInformationByHandleEx(h,1,out standard,(uint)Marshal.SizeOf(typeof(StandardInfo))))
                    throw new Win32Exception();
                if((info.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Directory|FileAttributes.ReadOnly|FileAttributes.System))!=0 ||
                    info.Links!=1 || standard.DeletePending!=0) throw new IOException("受保护、已挂起删除或具有多个硬链接");
                if(CleanupAdvice.IsTemp(root) && DateTime.FromFileTimeUtc(info.WriteTime)>=DateTime.UtcNow.AddDays(-7))
                    throw new IOException("临时文件最近仍在使用");
                if(prior!=null) {
                    if(!prior.Snapshot.Matches(info) || standard.Allocation!=prior.Allocated)
                        throw new IOException("预览后文件已变化，请重新分析");
                    CleanupFile.Delete(h);
                    return prior;
                }
                return new CacheFile{Root=root,FullPath=path,Allocated=standard.Allocation,Snapshot=info,Selected=true};
            }
        }
        public static Outcome Commit(IEnumerable<CacheFile> confirmed) {
            var result=new Outcome();
            foreach(var group in confirmed.GroupBy(x=>x.Root,StringComparer.OrdinalIgnoreCase)) {
                try {VerifyRoot(group.Key);VerifyAppClosed(group.Key);}
                catch(Exception e){if(!Expected(e))throw;result.Skipped.AddRange(group.Select(x=>x.FullPath+" · "+e.Message));continue;}
                foreach(var file in group)result.Run(file.FullPath,()=>{
                    Clean.CheckChain(file.FullPath);Inspect(group.Key,file.FullPath,file);
                    result.ProcessedAllocation+=file.Allocated;
                });
            }
            return result;
        }
    }
}
