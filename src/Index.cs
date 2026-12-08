using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace DiskDesk {
    public sealed class Entry {
        public string FullPath { get; set; }
        public string Name { get; set; }
        public bool Folder { get; set; }
        public bool Link { get; set; }
        public long? Size { get; set; }
        public bool Partial { get; set; }
        public double Percent { get; set; }
        public string Description { get; set; }
        public CleanupAdvice Advice { get; set; }
        public string RowActionLabel { get { return RankActions.Label(RankActions.Resolve(this)); } }
        public string AdviceSummary { get { return Description + Environment.NewLine + Advice.Label + " · " + Advice.Detail; } }
        public string SizeLabel { get { return (Partial && Size.HasValue?"≥ ":"")+Format.Bytes(Size); } }
        public string Share { get { return Percent < 0 ? "—" : Percent.ToString("0.#") + "%"; } }
        public string Kind { get { return Link ? "链接" : Folder ? "目录" : "文件"; } }
    }
    public static class Format {
        public static string Bytes(long? value) {
            if (!value.HasValue) return "未知";
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double size = value.Value;
            int unit = 0;
            while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
            return size.ToString(unit == 0 ? "0" : "0.##") + " " + units[unit];
        }
    }
    public sealed class Page {
        public List<Entry> Rows = new List<Entry>();
        public uint Total;
        public string Issue;
    }
    public static class Index {
        const string Dll = "Everything64.dll";
        public const uint Limit = 200;
        static readonly object Gate = new object();
        [DllImport(Dll)] static extern uint Everything_GetMajorVersion();
        [DllImport(Dll)] static extern bool Everything_IsDBLoaded();
        [DllImport(Dll)] static extern bool Everything_IsFileInfoIndexed(uint field);
        [DllImport(Dll)] static extern uint Everything_GetLastError();
        [DllImport(Dll)] static extern void Everything_Reset();
        [DllImport(Dll, CharSet=CharSet.Unicode, ExactSpelling=true)] static extern void Everything_SetSearchW(string search);
        [DllImport(Dll)] static extern void Everything_SetRequestFlags(uint flags);
        [DllImport(Dll)] static extern void Everything_SetMax(uint count);
        [DllImport(Dll)] static extern void Everything_SetOffset(uint offset);
        [DllImport(Dll)] static extern void Everything_SetSort(uint sort);
        [DllImport(Dll)] static extern bool Everything_QueryW(bool wait);
        [DllImport(Dll)] static extern uint Everything_GetNumResults();
        [DllImport(Dll)] static extern uint Everything_GetTotResults();
        [DllImport(Dll)] static extern bool Everything_IsFolderResult(uint i);
        [DllImport(Dll)] static extern IntPtr Everything_GetResultFileNameW(uint i);
        [DllImport(Dll)] static extern bool Everything_GetResultSize(uint i, out long size);
        [DllImport(Dll)] static extern uint Everything_GetResultAttributes(uint i);

        public static Page Read(string directory, uint fileOffset, uint folderOffset) {
            lock (Gate) {
                var page = new Page();
                if (Everything_GetMajorVersion() == 0)
                    page.Issue = "无法连接 Everything。请启动 Everything 搜索客户端，并让两个软件以相同权限运行。";
                else if (!Everything_IsDBLoaded())
                    page.Issue = "Everything 正在准备索引。完成后点击「重新检测」。";
                else if (!Everything_IsFileInfoIndexed(1) || !Everything_IsFileInfoIndexed(2))
                    page.Issue = "请在 Everything 的「工具 → 选项 → 索引」中勾选「索引文件大小」和「索引文件夹大小」，点击确定。索引完成后重新检测。";
                if (page.Issue != null) return page;
                // Everything 1.4 sorts files and directories in separate groups.
                if (fileOffset == 0 && folderOffset == 0) {
                    page = Query(directory, "", 0);
                    if (page.Total <= Limit) {
                        page.Rows = page.Rows.OrderByDescending(row => row.Size).ToList();
                        return page;
                    }
                }
                var files = Query(directory, "file: ", fileOffset);
                var folders = Query(directory, "folder: ", folderOffset);
                return new Page { Total = files.Total + folders.Total, Rows = files.Rows.Concat(folders.Rows)
                    .OrderByDescending(row => row.Size).Take((int)Limit).ToList() };
            }
        }

        static Page Query(string directory, string filter, uint offset) {
                var page = new Page();
                Everything_Reset();
                Everything_SetSearchW(filter + "parent:\"" + directory + "\"");
                Everything_SetRequestFlags(0x111); // Name, logical size, attributes
                Everything_SetMax(Limit);
                Everything_SetOffset(offset);
                Everything_SetSort(6);
                if (!Everything_QueryW(true)) throw new IOException("Everything 查询失败，错误码 " + Everything_GetLastError());
                page.Total = Everything_GetTotResults();
                for (uint i = 0; i < Everything_GetNumResults(); i++) {
                    string name = Marshal.PtrToStringUni(Everything_GetResultFileNameW(i));
                    uint attributes = Everything_GetResultAttributes(i);
                    bool link = attributes != uint.MaxValue && (attributes & 1024) != 0;
                    long size;
                    bool known = Everything_GetResultSize(i, out size) && size >= 0;
                    bool folder = Everything_IsFolderResult(i);
                    var entry = new Entry { Name = name, FullPath = Path.Combine(directory, name), Folder = folder,
                        Link = link, Size = known && !(link && folder) ? (long?)size : null, Percent = -1 };
                    entry.Advice = CleanupAdvice.For(entry);
                    entry.Description = EntryHelp.Describe(entry);
                    page.Rows.Add(entry);
                }
                return page;
        }
    }
}
