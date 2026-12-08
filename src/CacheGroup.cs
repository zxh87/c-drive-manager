using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;

namespace DiskDesk {
    public sealed class CacheGroup : INotifyPropertyChanged {
        public string Root { get; private set; }
        public string Software { get; private set; }
        public string CacheType { get; private set; }
        public CacheFile[] Files { get; private set; }
        public long TotalBytes { get; private set; }
        public string SizeLabel { get { return Format.Bytes(TotalBytes); } }
        public int SelectedCount { get; private set; }
        public long SelectedBytes { get; private set; }
        public string CountLabel { get { return SelectedCount+" / "+Files.Length; } }
        public bool? Checked {
            get {
                if(SelectedCount==0)return false;
                if(SelectedCount==Files.Length)return true;
                return null;
            }
        }
        bool updatingGroup;
        public event PropertyChangedEventHandler PropertyChanged;

        CacheGroup(IGrouping<string,CacheFile> group) {
            Root=group.Key;
            if(CleanupAdvice.IsTemp(Root)) {
                Software="共享临时目录";
                CacheType="超过 7 天的临时文件";
            } else {
                var rule=CleanupAdvice.CacheAt(Root);
                Software=rule==null?Path.GetFileName(Path.GetDirectoryName(Root)):rule.Software;
                CacheType=rule==null?Path.GetFileName(Root):rule.Type;
            }
            Files=group.OrderByDescending(f=>f.Allocated).ThenBy(f=>f.FullPath,StringComparer.OrdinalIgnoreCase).ToArray();
            TotalBytes=Files.Sum(f=>f.Allocated);
            foreach(var file in Files) {
                if(file.Selected){SelectedCount++;SelectedBytes+=file.Allocated;}
                file.PropertyChanged+=FileChanged;
            }
        }
        public static CacheGroup[] Create(IEnumerable<CacheFile> files) {
            return files.GroupBy(f=>f.Root,StringComparer.OrdinalIgnoreCase)
                .Select(g=>new CacheGroup(g)).OrderByDescending(g=>g.TotalBytes)
                .ThenBy(g=>g.Root,StringComparer.OrdinalIgnoreCase).ToArray();
        }
        public void SelectAll(bool selected) {
            if(Checked==selected)return;
            updatingGroup=true;
            try {foreach(var file in Files)file.Selected=selected;}
            finally {updatingGroup=false;NotifySelection();}
        }
        void FileChanged(object sender,PropertyChangedEventArgs e) {
            var file=(CacheFile)sender;
            int change=file.Selected?1:-1;
            SelectedCount+=change;
            SelectedBytes+=change*file.Allocated;
            if(!updatingGroup)NotifySelection();
        }
        void NotifySelection() {
            var changed=PropertyChanged;
            if(changed==null)return;
            changed(this,new PropertyChangedEventArgs("CountLabel"));
            changed(this,new PropertyChangedEventArgs("Checked"));
        }
    }
}
