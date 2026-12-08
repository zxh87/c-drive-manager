using System;
using System.Collections.Generic;
using System.IO;

namespace DiskDesk {
    public sealed class CleanupAdvice {
        internal sealed class CacheRule {
            internal string Software, Type;
            internal string[] Processes;
            internal bool IncludeInOneClick;
        }
        public string Label { get; private set; }
        public string Detail { get; private set; }
        public string Purpose { get; private set; }
        CleanupAdvice(string label, string purpose, string detail) {
            Label = label; Purpose = purpose; Detail = detail;
        }
        static CleanupAdvice Direct(string purpose, string detail) { return new CleanupAdvice("可直接清",purpose,detail); }
        static CleanupAdvice Managed(string purpose, string detail) { return new CleanupAdvice("软件内清",purpose,detail); }
        static CleanupAdvice Keep(string purpose, string detail) { return new CleanupAdvice("建议保留",purpose,detail); }
        static readonly CleanupAdvice Unknown = new CleanupAdvice("需确认",null,"先核对用途或备份；可复制 AI 提问词。");
        static readonly CleanupAdvice AppRoot = Keep("应用的本机数据","保留整目录；展开后按子项判断。");
        static readonly CleanupAdvice AccountData = Keep("账号、设置或持久化数据","可能影响登录状态、设置或工作数据，请保留。");
        static readonly CleanupAdvice AppInstall = Keep("应用的安装目录","移除软件请使用 Windows「已安装的应用」。");
        static readonly CleanupAdvice SystemData = Keep(null,"由 Windows 或已安装的软件管理，请保留。");
        static readonly CleanupAdvice Browser = Managed("浏览器的用户资料和缓存","在浏览器清除浏览数据时只选「缓存的图片和文件」，保留账号和密码。");
        static readonly CleanupAdvice Pip = Managed("Python 包的下载和构建缓存","先用 pip cache dir 核对位置，再用 pip cache purge 清缓存。");
        static readonly CleanupAdvice Npm = Managed("npm 的包下载缓存","先用 npm config get cache 核对位置，再用 npm cache clean --force 清包缓存。");
        static readonly CleanupAdvice RenderCache = Direct("可重建的显示或网页缓存","完全退出对应软件后，只清此目录内的缓存内容；下次使用会重建。");
        static readonly CleanupAdvice UnityDownloadCache = Direct("Unity Package Manager 的共享下载缓存","关闭 Unity 和 Unity Hub 后可单独预览。使用相关项目时可能需要联网重新下载包。");
        static readonly CleanupAdvice UnityCacheRoot = Keep("Unity Package Manager 使用的全局缓存","进入 packages 或 npm 查看可清理项。");
        static readonly CleanupAdvice AppTemp = Direct("当前用户的临时文件","用「常规清理」预览并选过期文件，跳过占用项，保留目录本身。");
        static readonly CleanupAdvice Drafts = Keep("剪映草稿、工程或创作素材","可能含未导出的作品；请在剪映中核对并备份。");
        static readonly CleanupAdvice WorkFiles = Keep("编辑器的用户数据","含设置、未保存的备份或工作区数据，请保留。");
        static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        static readonly string Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        static readonly string Low = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),@"AppData\LocalLow");
        static readonly string[] BrowserUsers = {
            Path.Combine(Local,@"Google\Chrome\User Data"), Path.Combine(Local,@"Microsoft\Edge\User Data"),
            Path.Combine(Local,@"Tencent\QQBrowser\User Data")
        };
        static readonly Dictionary<string,CacheRule> CacheRules = new Dictionary<string,CacheRule>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string,CleanupAdvice> Rules = BuildRules();

        static void Add(Dictionary<string,CleanupAdvice> rules, string parent, CleanupAdvice advice, params string[] paths) {
            foreach (var path in paths) rules.Add(Path.Combine(parent,path),advice);
        }
        static void AddCache(Dictionary<string,CleanupAdvice> rules,string root,string software,string type,
            CleanupAdvice advice,bool oneClick,params string[] processes) {
            rules.Add(root,advice);
            CacheRules.Add(root,new CacheRule{Software=software,Type=type,Processes=processes,IncludeInOneClick=oneClick});
        }
        static void AddRendererCaches(Dictionary<string,CleanupAdvice> rules,string root,string software,params string[] processes) {
            AddCache(rules,Path.Combine(root,"Cache"),software,"网页资源缓存",RenderCache,true,processes);
            AddCache(rules,Path.Combine(root,"Code Cache"),software,"代码缓存",RenderCache,true,processes);
            AddCache(rules,Path.Combine(root,"GPUCache"),software,"图形缓存",RenderCache,true,processes);
        }
        static Dictionary<string,CleanupAdvice> BuildRules() {
            var rules = new Dictionary<string,CleanupAdvice>(StringComparer.OrdinalIgnoreCase);
            Add(rules,Local,AppRoot,"Microsoft","Unity","NVIDIA","OpenAI","Doubao","Reallusion","sogoupdf");
            Add(rules,Local,Managed("Google 应用数据，含 Chrome 用户资料","用 Chrome 清浏览缓存；保留 Google 整目录及用户资料。"),"Google");
            Add(rules,Local,Browser,@"Google\Chrome",@"Microsoft\Edge");
            Add(rules,Local,Managed("QQ 浏览器的用户资料与缓存","在 QQ 浏览器设置中查找清除浏览数据，仅选择缓存。"),
                @"Tencent\QQBrowser",@"Tencent\QQBrowser\User Data");
            Add(rules,Local,Managed("腾讯应用的本机数据","在对应的腾讯应用里清缓存；保留整个腾讯目录。"),"Tencent");
            Add(rules,Local,Managed("剪映的缓存、素材和草稿","在剪映设置中清理缓存；保留草稿和素材。"),"JianyingPro",@"JianyingPro\User Data",@"JianyingPro\User Data\Cache");
            Add(rules,Local,Drafts,@"JianyingPro\User Data\Projects",@"JianyingPro\User Data\Presets",@"JianyingPro\User Data\Cloud files",@"JianyingPro\User Data\EMaterial");
            Add(rules,Local,Pip,"pip",@"pip\cache");
            Add(rules,Local,Npm,"npm-cache",@"npm-cache\_cacache");
            Add(rules,Local,AppInstall,"Programs",@"Doubao\Application");
            Add(rules,Local,AccountData,@"Microsoft\Credentials",@"Microsoft\Vault",@"Microsoft\OneAuth",@"Microsoft\TokenBroker",@"Doubao\User Data",@"Google\Chrome\User Data",@"Microsoft\Edge\User Data",@"Unity\licenses");
            Add(rules,Local,UnityCacheRoot,@"Unity\cache");
            AddCache(rules,Path.Combine(Local,@"Unity\cache\packages"),"Unity","共享包缓存",UnityDownloadCache,false,"Unity","Unity Hub","UnityPackageManager");
            AddCache(rules,Path.Combine(Local,@"Unity\cache\npm"),"Unity","包下载缓存",UnityDownloadCache,false,"Unity","Unity Hub","UnityPackageManager");
            string doubao=Path.Combine(Local,@"Doubao\User Data\Default");
            AddRendererCaches(rules,doubao,"豆包","Doubao");
            Add(rules,Path.Combine(Local,@"Doubao\User Data"),AccountData,"Default","sandbox_runtime","sdk_storage");
            Add(rules,doubao,AccountData,"Local Storage","IndexedDB","Network","Service Worker","sandbox_envs_dir");
            Add(rules,Local,Managed("DirectX 着色器缓存","到 Windows「存储 → 临时文件」选择 DirectX 着色器缓存。"),"D3DSCache",@"NVIDIA\DXCache");
            Add(rules,Low,Managed("DirectX 着色器缓存","到 Windows「存储 → 临时文件」选择 DirectX 着色器缓存。"),@"NVIDIA\DXCache");
            Add(rules,Low,AppRoot,"NVIDIA","Microsoft","Unity");
            Add(rules,Low,Keep("输入法的用户数据","可能含个人词库和输入习惯，保留此目录。"),"SogouPY","SogouPY.users","2345Pinyin");
            Add(rules,Roaming,AppRoot,"Codex","Code","Cursor","Trae CN","Affinity","krita","UnityHubWebGLHost","TDAppDesktop","hellofont","OpenAI");
            Add(rules,Roaming,Managed("QQ 的账号、消息及缓存","使用 QQ 自带的存储管理；清理前区分缓存、聊天记录和接收文件。"),"QQ");
            Add(rules,Roaming,Keep("金山软件的账号、文档及离线数据","保留整目录；先在 WPS 中确认文档已保存、云文件已同步。"),"kingsoft",@"kingsoft\WPS Cloud Files",@"kingsoft\personalofflinecache");
            Add(rules,Roaming,AppRoot,"2345Pic");
            Add(rules,Roaming,Managed("百度网盘的账号及本地数据","通过网盘客户端管理缓存，先确认传输任务和本地文件。"),"baidunetdisk");
            Add(rules,Roaming,Browser,"360se6");
            Add(rules,Roaming,Keep("npm 全局安装的工具","用 npm 管理全局软件包；这里可能包含正在使用的命令。"),"npm");
            foreach (string app in new[]{"Codex","Code","Cursor","QQ","Trae CN","TDAppDesktop"}) {
                string parent=Path.Combine(Roaming,app);
                string software=app=="Code"?"Visual Studio Code":app;
                AddRendererCaches(rules,parent,software,app=="Trae CN"?new[]{"Trae CN","Trae"}:
                    (app=="TDAppDesktop"?new[]{"TDAppDesktop","Tencent Docs"}:new[]{app}));
                Add(rules,parent,AccountData,"Local Storage","Session Storage","Network","IndexedDB","Service Worker");
            }
            Add(rules,Path.Combine(Roaming,"TDAppDesktop"),AccountData,"users","WebApp");
            Add(rules,Path.Combine(Roaming,"Codex"),AccountData,"web");
            foreach (string app in new[]{"Code","Cursor","Trae CN"}) {
                Add(rules,Path.Combine(Roaming,app),WorkFiles,"User","Backups",@"User\workspaceStorage",@"User\globalStorage");
            }
            return rules;
        }
        static CleanupAdvice BrowserItem(Entry entry, string root) {
            if (!Clean.Below(entry.FullPath,root)) return null;
            string relative=entry.FullPath.Substring(root.Length+1);
            int split=relative.IndexOf('\\');
            string profile=split<0 ? relative : relative.Substring(0,split);
            int number;
            if (!profile.Equals("Default",StringComparison.OrdinalIgnoreCase) &&
                !(profile.StartsWith("Profile ",StringComparison.OrdinalIgnoreCase) && Int32.TryParse(profile.Substring(8),out number) && number>0)) return null;
            if (split<0) return entry.Folder ? AccountData : null;
            string child=relative.Substring(split+1);
            int next=child.IndexOf('\\');
            string component=next<0 ? child : child.Substring(0,next);
            if ((entry.Folder || next>=0) && (component.Equals("Cache",StringComparison.OrdinalIgnoreCase) ||
                component.Equals("Code Cache",StringComparison.OrdinalIgnoreCase) || component.Equals("GPUCache",StringComparison.OrdinalIgnoreCase))) return BrowserCache;
            return AccountData;
        }
        public static CleanupAdvice For(Entry entry) {
            string path = entry.FullPath;
            if (entry.Link) return Keep(null,"链接或重解析点，请保留并核对实际目标。");
            CleanupAdvice known;
            if (entry.Folder && Rules.TryGetValue(path,out known)) return known;
            foreach (string root in BrowserUsers) {
                var browserAdvice=BrowserItem(entry,root);
                if (browserAdvice!=null) return browserAdvice;
            }
            if (entry.Folder && String.Equals(path,Local + @"\Temp",StringComparison.OrdinalIgnoreCase)
                && String.Equals(path,TempDirectory,StringComparison.OrdinalIgnoreCase)) return AppTemp;
            if (entry.Folder && Volumes.RootItem(path,"$Recycle.Bin"))
                return Managed(null,"在回收站核对内容后再清空；保留系统目录。");
            if (entry.Folder && Volumes.RootItem(path,"SteamLibrary"))
                return Managed(null,"在 Steam 的「存储」中移动或卸载游戏。");
            if (entry.Folder && path.Equals(Volumes.SystemRoot+@"Windows\Temp",StringComparison.OrdinalIgnoreCase))
                return Managed(null,"使用 Windows「存储 → 临时文件」核对并清理。");
            if (entry.Folder && (path.Equals(Local,StringComparison.OrdinalIgnoreCase) || path.Equals(Roaming,StringComparison.OrdinalIgnoreCase)
                || path.Equals(Low,StringComparison.OrdinalIgnoreCase))) return AppRoot;
            if (EntryHelp.IsProfileContainer(entry)) return ProfileData;
            foreach (var root in SystemRoots) {
                if (path.Equals(root,StringComparison.OrdinalIgnoreCase) || Clean.Below(path,root)) return SystemData;
            }
            string drive=Volumes.RootOf(path);
            if(drive!=null)foreach(var name in VolumeSystemFolders){
                string root=Path.Combine(drive,name);
                if(path.Equals(root,StringComparison.OrdinalIgnoreCase) || Clean.Below(path,root))return SystemData;
            }
            if (!entry.Folder && EntryHelp.IsSystemFile(entry)) return SystemData;
            return Unknown;
        }
        static readonly CleanupAdvice ProfileData = Keep(null,"含用户文件或设置，保留目录；展开后查看各子项。");
        static readonly CleanupAdvice BrowserCache = Managed("浏览器缓存","在浏览器清除浏览数据时，只勾选「缓存的图片和文件」。");
        static readonly string[] SystemRoots = { Volumes.SystemRoot+"Windows", Volumes.SystemRoot+"Boot", Volumes.SystemRoot+"Recovery",
            Volumes.SystemRoot+"Program Files", Volumes.SystemRoot+"Program Files (x86)", Volumes.SystemRoot+"ProgramData" };
        static readonly string[] VolumeSystemFolders = { "$Recycle.Bin", "System Volume Information", "WindowsApps", "WpSystem" };
        static readonly string TempDirectory = Path.GetTempPath().TrimEnd('\\');
        internal static IEnumerable<string> DirectRoots(bool oneClick=false) {
            string temp=Path.Combine(Local,"Temp");
            if (temp.Equals(TempDirectory,StringComparison.OrdinalIgnoreCase)) yield return temp;
            foreach(var rule in CacheRules)if(!oneClick || rule.Value.IncludeInOneClick)yield return rule.Key;
        }
        internal static CacheRule CacheAt(string path) {
            CacheRule rule;
            CacheRules.TryGetValue(path,out rule);
            return rule;
        }
        internal static bool IsTemp(string root){return root.Equals(TempDirectory,StringComparison.OrdinalIgnoreCase);}
        internal static bool InAppData(string path) {
            return Clean.Below(path,Local) || Clean.Below(path,Roaming) || Clean.Below(path,Low);
        }
    }
}
