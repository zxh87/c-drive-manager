using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.ComponentModel;

namespace DiskDesk {
    public sealed class Candidate : INotifyPropertyChanged {
        bool selected;
        public string FullPath { get; set; }
        public long? Size { get; set; }
        public string SizeLabel { get { return Format.Bytes(Size); } }
        public DateTime Modified { get; set; }
        internal FileSnapshot? Snapshot;
        public bool Selected {
            get { return selected; }
            set {
                if (selected == value) return;
                selected = value;
                var changed = PropertyChanged;
                if (changed != null) changed(this, new PropertyChangedEventArgs("Selected"));
            }
        }
        public event PropertyChangedEventHandler PropertyChanged;
    }
    public sealed class Analysis {
        public List<Candidate> Items = new List<Candidate>();
        public List<string> Skipped = new List<string>();
    }
    public sealed class Outcome {
        public long ProcessedAllocation;
        public List<string> Done = new List<string>(), Skipped = new List<string>(), Failed = new List<string>();
        public void Run(string path, Action work) {
            try { work(); Done.Add(path); }
            catch (Exception e) {
                bool skip = e is IOException || e is UnauthorizedAccessException || e is OperationCanceledException ||
                    e is COMException || e is Win32Exception;
                (skip ? Skipped : Failed).Add(path + "   ·   " + e.Message);
            }
        }
    }
    public static class Clean {
        static readonly StringComparison CI = StringComparison.OrdinalIgnoreCase;
        [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
        static string Known(string guid) {
            Guid id = new Guid(guid); IntPtr ptr;
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out ptr) != 0) return "";
            try { return Marshal.PtrToStringUni(ptr); } finally { Marshal.FreeCoTaskMem(ptr); }
        }
        public static readonly string[] Personal = new[] {
            "B4BFCC3A-DB2C-424C-B029-7FE99A87C641", "374DE290-123F-4565-9164-39C4925E467B",
            "FDD39AD0-238F-46AF-ADB4-6C85480369C7", "33E28130-4E1E-4676-835A-98395C3BC3BB",
            "4BD8D571-6D19-48D3-BE97-422220080E43", "18989B1D-99B5-455B-841C-AB7C74E4DDFC"
        }.Select(Known).Where(p=>Volumes.RootOf(p)!=null && p.Length>3).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        public static bool Below(string path,string root) {
            return path.StartsWith(root.TrimEnd('\\') + "\\", CI);
        }
        public static bool PersonalPath(string path) {
            return Personal.Any(root=>Below(path,root)) && !Personal.Any(root=>root.Equals(path,CI) || Below(root,path));
        }
        internal static void CheckChain(string path) {
            for (string p = path; p != null; p = Path.GetDirectoryName(p)) {
                if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("路径包含链接或联接点");
            }
        }
        public static void Recycle(string path) {
            path = Path.GetFullPath(path);
            if (!PersonalPath(path)) throw new IOException("仅支持个人目录内的项目");
            if (!Volumes.CanRecycle(Volumes.RootOf(path))) throw new IOException("此磁盘不支持移动到 Windows 回收站");
            CheckChain(path);
            RecycleShell.Send(path);
        }
        public static string TempRoot() {
            string root = Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\');
            var profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!Volumes.CanRecycle(Volumes.RootOf(root)) ||
                !(Below(root,profile) || Below(root,local)))
                throw new IOException("当前临时目录位于本机用户目录范围之外");
            CheckChain(root);
            return root;
        }
        public static Analysis AnalyzeTemp(string root,CancellationToken token) {
            var result = new Analysis();
            var dirs = new Stack<string>();
            dirs.Push(root);
            DateTime cutoff = DateTime.UtcNow.AddDays(-7);
            while (dirs.Count != 0) {
                string dir = dirs.Pop();
                try {
                    CheckChain(dir);
                    foreach (string path in Directory.EnumerateFileSystemEntries(dir)) {
                        token.ThrowIfCancellationRequested();
                        try {
                            var attributes=File.GetAttributes(path);
                            if ((attributes & FileAttributes.ReparsePoint) != 0) { result.Skipped.Add(path + " · 链接"); continue; }
                            if ((attributes & FileAttributes.Directory) != 0) { dirs.Push(path); continue; }
                            using(var handle=CleanupFile.Open(path,false)){
                                var snapshot=CleanupFile.Read(handle);
                                if((snapshot.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
                                    throw new IOException("文件类型已变化");
                                DateTime modified=DateTime.FromFileTimeUtc(snapshot.WriteTime);
                                result.Items.Add(new Candidate{FullPath=path,Size=snapshot.Size,Modified=modified,
                                    Selected=modified<cutoff,Snapshot=snapshot});
                            }
                        } catch (IOException e) { result.Skipped.Add(path + " · " + e.Message); }
                          catch (UnauthorizedAccessException e) { result.Skipped.Add(path + " · " + e.Message); }
                          catch (Win32Exception e) { result.Skipped.Add(path + " · " + e.Message); }
                    }
                } catch (IOException e) { result.Skipped.Add(dir + " · " + e.Message); }
                  catch (UnauthorizedAccessException e) { result.Skipped.Add(dir + " · " + e.Message); }
            }
            return result;
        }
        public static void DeleteTemp(Candidate item) {
            string path = Path.GetFullPath(item.FullPath);
            if (!Below(path,TempRoot())) throw new IOException("超出临时目录");
            if(!item.Snapshot.HasValue)throw new IOException("缺少文件身份，请重新分析");
            CheckChain(path);
            // Hold the same exclusive handle from identity checks through deletion.
            using(var handle=CleanupFile.Open(path,true)){
                CleanupFile.VerifyPath(handle,path);
                var current=CleanupFile.Read(handle);
                if((current.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0 ||
                    !item.Snapshot.Value.Matches(current))
                    throw new IOException("分析后文件已替换或修改，请重新分析");
                CleanupFile.Delete(handle);
            }
        }
        public static Task<T> Sta<T>(Func<T> action) {
            var source = new TaskCompletionSource<T>();
            var thread = new Thread(()=>{ try { source.SetResult(action()); } catch (Exception e) { source.SetException(e); } });
            thread.IsBackground = true; thread.SetApartmentState(ApartmentState.STA); thread.Start();
            return source.Task;
        }
    }

    public sealed class BinListing {
        public List<Candidate> Items = new List<Candidate>();
        public long Count, Bytes;
        internal string Root, VolumeId;
    }
    public static class Bin {
        [StructLayout(LayoutKind.Sequential)] struct Info { public uint cb; public long bytes,count; }
        [DllImport("shell32.dll",CharSet=CharSet.Unicode)] static extern int SHQueryRecycleBin(string root,ref Info info);
        [DllImport("shell32.dll",CharSet=CharSet.Unicode)] static extern int SHEmptyRecycleBin(IntPtr hwnd,string root,uint flags);
        internal static void Release(object o) { if(o!=null && Marshal.IsComObject(o)) Marshal.FinalReleaseComObject(o); }
        static string RequireVolume(string root){
            if(root==null || root!=Volumes.RootOf(root))throw new ArgumentException("需要明确指定单个盘符根目录");
            string id=Volumes.Id(root);
            if(id==null || !Volumes.CanRecycle(root))throw new IOException(Volumes.Letter(root)+" 的回收站不可用");
            return id;
        }
        public static BinListing List(string root) {
            var result = new BinListing{Root=root,VolumeId=RequireVolume(root)};
            var info = new Info { cb=(uint)Marshal.SizeOf(typeof(Info)) };
            Marshal.ThrowExceptionForHR(SHQueryRecycleBin(root,ref info));
            result.Count=info.count; result.Bytes=info.bytes;
            if(info.count==0) return result;
            dynamic shell=null,folder=null,items=null;
            try {
                shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                folder=shell.NameSpace(10); items=folder.Items();
                int count=(int)items.Count;
                for(int i=0;i<count;i++) {
                    dynamic item=items.Item(i);
                    try {
                        string physical=(string)item.Path;
                        if(!Volumes.OnDrive(physical,root))continue;
                        string parent=Convert.ToString(item.ExtendedProperty("System.Recycle.DeletedFrom"));
                        if(!Volumes.OnDrive(parent,root))continue;
                        string name=Convert.ToString(item.ExtendedProperty("System.FileName"));
                        if(String.IsNullOrEmpty(name) || name.StartsWith("$R",StringComparison.OrdinalIgnoreCase)) name=(string)item.Name;
                        object bytes=item.ExtendedProperty("System.Size");
                        result.Items.Add(new Candidate { FullPath=Path.Combine(parent,name), Size=bytes==null?(long?)null:Convert.ToInt64(bytes) });
                    } finally { Release(item); }
                }
            } finally { Release(items); Release(folder); Release(shell); }
            if(Volumes.Id(root)!=result.VolumeId)throw new IOException("磁盘已更换，请重新分析回收站");
            return result;
        }
        public static void Empty(string root) {
            RequireVolume(root);
            Marshal.ThrowExceptionForHR(SHEmptyRecycleBin(IntPtr.Zero,root,7));
        }
        internal static void EmptyChecked(BinListing preview){
            if(preview.VolumeId!=RequireVolume(preview.Root))throw new IOException("磁盘已更换，请重新分析回收站");
            Marshal.ThrowExceptionForHR(SHEmptyRecycleBin(IntPtr.Zero,preview.Root,7));
        }
    }
}
