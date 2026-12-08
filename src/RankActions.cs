using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using Microsoft.Win32;

namespace DiskDesk {
    internal enum RankAction { None, Preview, Chrome, Edge, Storage, Instructions }
    internal static class RankActions {
        static readonly string Local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        static bool At(string path,string relative) {
            string target=Path.Combine(Local,relative);
            return path.Equals(target,StringComparison.OrdinalIgnoreCase) || Clean.Below(path,target);
        }
        public static RankAction Resolve(Entry row) {
            if(row.Link || !CleanupAdvice.InAppData(row.FullPath))return RankAction.None;
            if(row.Advice.Label=="可直接清")return RankAction.Preview;
            if(row.Advice.Label!="软件内清")return RankAction.None;
            if(row.FullPath.Equals(Path.Combine(Local,"Google"),StringComparison.OrdinalIgnoreCase) ||
                At(row.FullPath,@"Google\Chrome"))return RankAction.Chrome;
            if(At(row.FullPath,@"Microsoft\Edge"))return RankAction.Edge;
            if(At(row.FullPath,"D3DSCache") || row.FullPath.EndsWith(@"\NVIDIA\DXCache",StringComparison.OrdinalIgnoreCase))return RankAction.Storage;
            return RankAction.Instructions;
        }
        public static string Label(RankAction action) {
            switch(action){
                case RankAction.Preview:return "预览清理…";
                case RankAction.Chrome:case RankAction.Edge:return "打开清理页";
                case RankAction.Storage:return "打开存储设置";
                case RankAction.Instructions:return "查看清理方法";
                default:return null;
            }
        }
        static string RegisteredBrowser(string name) {
            foreach(var hive in new[]{Registry.CurrentUser,Registry.LocalMachine}) {
                using(var key=hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\"+name)){
                    var value=key==null?null:key.GetValue(null) as string;
                    if(String.IsNullOrWhiteSpace(value))continue;
                    string path=Environment.ExpandEnvironmentVariables(value.Trim('"'));
                    if(Path.IsPathRooted(path) && Path.GetFileName(path).Equals(name,StringComparison.OrdinalIgnoreCase) && File.Exists(path))return path;
                }
            }
            return null;
        }
        public static ProcessStartInfo Target(RankAction action,string selectedPath) {
            if(action==RankAction.Storage)return new ProcessStartInfo("ms-settings:storagesense"){UseShellExecute=true};
            if(action!=RankAction.Chrome && action!=RankAction.Edge)return null;
            bool chrome=action==RankAction.Chrome;
            string relative=chrome?@"Google\Chrome\Application\chrome.exe":@"Microsoft\Edge\Application\msedge.exe";
            string exe=new[]{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),Local}
                .Where(x=>!String.IsNullOrEmpty(x)).Select(x=>Path.Combine(x,relative)).FirstOrDefault(File.Exists);
            if(exe==null)exe=RegisteredBrowser(chrome?"chrome.exe":"msedge.exe");
            if(exe==null)return null;
            string args=chrome?"chrome://settings/clearBrowserData":"edge://settings/clearBrowserData";
            string profileRoot=Path.Combine(Local,chrome?@"Google\Chrome\User Data":@"Microsoft\Edge\User Data");
            if(Clean.Below(selectedPath,profileRoot)){
                string profile=selectedPath.Substring(profileRoot.Length+1).Split('\\')[0];
                if(profile=="Default" || System.Text.RegularExpressions.Regex.IsMatch(profile,@"^Profile [0-9]+$"))
                    args="--profile-directory=\""+profile+"\" "+args;
            }
            return new ProcessStartInfo(exe,args){UseShellExecute=false};
        }
    }
}
