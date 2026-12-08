using System;
using System.IO;
using System.Collections.Generic;
using Microsoft.Win32;

namespace DiskDesk {
    internal static class EntryHelp {
        static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
        static readonly string SystemRoot=Volumes.SystemRoot;
        static readonly Dictionary<string,string> Folders = new Dictionary<string,string>(IgnoreCase) {
            {SystemRoot+"Users","各个 Windows 用户的个人文件和设置"},
            {SystemRoot+@"Users\Default","创建新用户时使用的默认配置模板"},
            {SystemRoot+@"Users\Public","这台电脑上各用户共享的文件"},
            {SystemRoot+"Windows","Windows 系统文件、组件和更新"},
            {SystemRoot+@"Windows\System32","Windows 核心程序、系统库和驱动程序"},
            {SystemRoot+@"Windows\WinSxS","Windows 组件库，供系统更新和修复使用"},
            {SystemRoot+@"Windows\Temp","Windows 服务和安装程序使用的临时目录"},
            {SystemRoot+"Program Files","已安装应用的程序文件"},
            {SystemRoot+"Program Files (x86)","32 位应用的程序文件"},
            {SystemRoot+@"Program Files\Common Files","多个应用共用的组件"},
            {SystemRoot+@"Program Files (x86)\Common Files","多个 32 位应用共用的组件"},
            {SystemRoot+"ProgramData","各用户共用的应用设置和数据"},
            {SystemRoot+"Boot","Windows 启动管理器使用的配置和资源"},
            {SystemRoot+"Recovery","Windows 恢复环境使用的文件"},
            {SystemRoot+"inetpub","通常用于 Windows IIS 的网站内容或服务文件"}
        };
        static readonly Dictionary<string,string> Files = new Dictionary<string,string>(IgnoreCase) {
            {SystemRoot+"swapfile.sys","Windows 用于换出应用内存的系统文件"},
            {SystemRoot+"hiberfil.sys","保存休眠或快速启动所需的系统状态"},
            {SystemRoot+"bootmgr","Windows 启动管理器，用来引导系统启动"}
        };
        static readonly Dictionary<string,string> ProfileItems = new Dictionary<string,string>(IgnoreCase) {
            {"Desktop","此用户桌面上的文件和快捷方式"}, {"Downloads","此用户保存下载文件的目录"},
            {"Documents","此用户的文档"}, {"Pictures","此用户的图片"}, {"Videos","此用户的视频"},
            {"Music","此用户的音乐"}, {"AppData","此用户的应用设置、缓存和其他数据"},
            {@"AppData\Local","仅在本机使用的应用数据和缓存"}, {@"AppData\Local\Temp","应用运行时生成的临时文件"},
            {@"AppData\LocalLow","以较低权限运行的应用在本机保存的数据"},
            {@"AppData\Roaming","此用户的应用设置，可随漫游配置同步"},
            {@"AppData\Local\pip","Python 包管理器 pip 的本地数据，包括下载缓存"},
            {@"AppData\Local\pip\cache","pip 缓存的下载内容和已构建的 Python 包"},
            {@"AppData\Local\npm-cache","npm 下载的软件包、运行日志和 npx 缓存"},
            {@"AppData\Local\Unity","Unity 编辑器的本机设置、许可证和缓存"},
            {@"AppData\Local\Tencent","腾讯应用保存在本机的数据，如 QQ 浏览器数据"},
            {@"AppData\Local\Programs","仅为这个 Windows 用户安装的程序"},
            {@"AppData\Local\Doubao","豆包桌面客户端的程序文件和用户数据"},
            {@"AppData\Local\NVIDIA","NVIDIA 图形驱动的数据，包括着色器缓存"},
            {@"AppData\Local\sogoupdf","搜狗 PDF 的程序组件、设置和本地数据"},
            {@"AppData\Local\OpenAI","OpenAI 应用的本地数据，如 Codex 和扩展"},
            {@"AppData\Local\Reallusion","Reallusion 工具的数据，如 AccuRIG 组件和下载资源"}
        };
        static readonly Dictionary<string,string> Formats = new Dictionary<string,string>(IgnoreCase) {
            {".exe","可执行程序"}, {".dll","程序加载的共享代码或资源"}, {".sys","通常是驱动程序或系统数据"},
            {".msi","Windows 安装包"}, {".lnk","打开目标文件或程序的快捷方式"},
            {".log","通常记录程序运行或出错的信息"}, {".tmp","通常是程序工作时使用的临时文件"},
            {".ini","通常保存程序设置"}, {".json","以 JSON 格式保存的结构化数据"},
            {".db","通常用于存储数据库记录"}, {".zip","ZIP 压缩包"}, {".7z","7-Zip 压缩包"},
            {".pdf","PDF 文档"}, {".txt","纯文本文件"}, {".png","PNG 图片"}, {".jpg","JPEG 图片"},
            {".mp4","MP4 媒体文件"}, {".psd","Photoshop 图像工程，可包含多个图层"},
            {".spine","Spine 骨骼或动画工程"}
        };
        static readonly Lazy<HashSet<string>> Profiles = new Lazy<HashSet<string>>(ReadProfilePaths);
        static HashSet<string> ReadProfilePaths() {
            var paths = new HashSet<string>(IgnoreCase);
            paths.Add(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            try {
                using (var list = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList")) {
                    if (list != null) foreach (string sid in list.GetSubKeyNames()) {
                        using (var key = list.OpenSubKey(sid)) {
                            string path = key == null ? null : key.GetValue("ProfileImagePath") as string;
                            if (!String.IsNullOrEmpty(path)) paths.Add(path.TrimEnd('\\'));
                        }
                    }
                }
            } catch (System.Security.SecurityException) {
            } catch (UnauthorizedAccessException) {
            } catch (IOException) { }
            return paths;
        }

        public static bool IsProfileContainer(Entry entry) {
            if (!entry.Folder) return false;
            string path=entry.FullPath;
            if (IgnoreCase.Equals(path,SystemRoot+"Users") || IgnoreCase.Equals(path,SystemRoot+@"Users\Default")
                || IgnoreCase.Equals(path,SystemRoot+@"Users\Public")) return true;
            return Profiles.Value.Contains(path) || (IgnoreCase.Equals(entry.Name,"AppData") && Profiles.Value.Contains(Path.GetDirectoryName(path)));
        }
        public static bool IsSystemFile(Entry entry) {
            return Files.ContainsKey(entry.FullPath) || Volumes.RootItem(entry.FullPath,"pagefile.sys") || IgnoreCase.Equals(entry.Name,"desktop.ini") ||
                (IgnoreCase.Equals(entry.Name,"NTUSER.DAT") && Profiles.Value.Contains(Path.GetDirectoryName(entry.FullPath)));
        }
        public static string Describe(Entry entry) {
            string path = entry.FullPath;
            if (entry.Link) {
                if (IgnoreCase.Equals(path,SystemRoot+@"Users\Default User")) return "旧版程序访问默认用户模板的兼容链接";
                if (IgnoreCase.Equals(path,SystemRoot+@"Users\All Users")) return "旧版程序访问共享应用数据的兼容链接";
                return "重解析点，由 Windows 或应用处理其目标";
            }
            string description;
            if ((entry.Folder ? Folders : Files).TryGetValue(path, out description)) return description;
            if(entry.Folder){
                if(Volumes.RootItem(path,"$Recycle.Bin"))return "保存从此盘移入回收站的项目";
                if(Volumes.RootItem(path,"System Volume Information"))return "Windows 用于卷管理和系统还原等功能的数据";
                if(Volumes.RootItem(path,"SteamLibrary"))return "通常是 Steam 游戏库，游戏内容位于 steamapps";
                if(Volumes.RootItem(path,"WindowsApps"))return "Microsoft Store 应用的安装文件";
            }else if(Volumes.RootItem(path,"pagefile.sys"))return "系统分页文件，用磁盘空间支持虚拟内存";
            foreach(string profile in Profiles.Value){
                if (entry.Folder && IgnoreCase.Equals(path,profile)) return entry.Name + " 用户的个人文件和应用设置";
                if (!Clean.Below(path,profile))continue;
                string relative=path.Substring(profile.Length+1);
                if (entry.Folder && ProfileItems.TryGetValue(relative,out description)) return description;
                if (!entry.Folder && IgnoreCase.Equals(relative,"NTUSER.DAT")) return "保存此用户的 Windows 注册表设置";
            }
            if (!entry.Folder) {
                if (IgnoreCase.Equals(entry.Name,"desktop.ini")) return "设置文件夹在资源管理器中的名称和图标";
                if (Formats.TryGetValue(Path.GetExtension(entry.Name),out description)) return description;
            }
            return entry.Advice != null && entry.Advice.Purpose != null ? entry.Advice.Purpose : "用途待确认，可复制 AI 提问词";
        }
        public static string Prompt(Entry entry) {
            var advice=entry.Advice ?? CleanupAdvice.For(entry);
            return String.Join(Environment.NewLine, new[] {
                "我在整理 Windows 磁盘。请用简短中文解释下面这个项目通常做什么、可能属于哪个程序，以及清理前如何确认能否删除。",
                "路径：" + entry.FullPath, "类型：" + entry.Kind, "统计大小：" + entry.SizeLabel,
                "管理器说明：" + entry.Description,
                "清理建议：" + advice.Label + "。" + advice.Detail,
                "如果仅凭路径无法确定，请说明还需要查看哪些信息。"
            });
        }
    }
}
