using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace DiskDesk {
    internal static class CachePreviewDialog {
        public static CacheFile[] Choose(Window owner,string[] roots,bool all,string driveRoot) {
            var dialog=UiTheme.ReadWindow("CachePreview.xaml");
            UiTheme.WireChrome(dialog);
            var heading=(TextBlock)dialog.FindName("Heading");
            var scope=(TextBlock)dialog.FindName("Scope");
            scope.Text=all?Volumes.Letter(driveRoot)+" 盘的过期用户临时文件，以及已退出软件的可重建缓存。":roots[0];
            var summary=(TextBlock)dialog.FindName("Summary");
            var expectedRelease=(TextBlock)dialog.FindName("ExpectedRelease");
            var files=(TreeView)dialog.FindName("Files");
            if(!all) {
                ((TextBlock)dialog.FindName("NameColumn")).Text="完整文件路径";
                ((TextBlock)dialog.FindName("CountColumn")).Visibility=Visibility.Collapsed;
                ((TextBlock)dialog.FindName("WarningText")).Text="勾选的文件将永久删除。请逐项核对文件路径。";
            }
            var confirm=(Button)dialog.FindName("Confirm");
            var selectAll=(Button)dialog.FindName("All");var selectNone=(Button)dialog.FindName("None");
            var preview=new CachePreview();
            CacheGroup[] groups=new CacheGroup[0];
            CacheFile[] chosen=null;
            var cancel=new CancellationTokenSource();var token=cancel.Token;
            Action update=()=>{
                int count=groups.Sum(g=>g.SelectedCount);
                long bytes=groups.Sum(g=>g.SelectedBytes);
                summary.Text="已选 "+count+" 个文件";
                expectedRelease.Text=Format.Bytes(bytes);
                confirm.IsEnabled=count>0;
            };
            files.AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler((s,e)=>{
                var checkbox=e.OriginalSource as CheckBox;
                var group=checkbox==null?null:checkbox.DataContext as CacheGroup;
                if(group!=null)group.SelectAll(group.Checked!=true);
            }));
            Action<bool> setAll=value=>{foreach(var group in groups)group.SelectAll(value);};
            selectAll.Click+=delegate{setAll(true);};selectNone.Click+=delegate{setAll(false);};
            confirm.Click+=delegate{chosen=preview.Files.Where(x=>x.Selected).ToArray();if(chosen.Length>0)dialog.DialogResult=true;};
            dialog.Closed+=delegate{cancel.Cancel();};
            dialog.Loaded+=async delegate{
                try {
                    preview=await Task.Run(()=>CacheCleanup.Scan(roots,token),token);
                    if(token.IsCancellationRequested)return;
                    groups=CacheGroup.Create(preview.Files);
                    heading.Text="没有可清理文件";
                    heading.Visibility=preview.Files.Count==0?Visibility.Visible:Visibility.Collapsed;
                    if(preview.Recent>0)preview.Skipped.Insert(0,"保留最近 7 天修改的临时文件："+preview.Recent+" 项");
                    ((TabItem)dialog.FindName("ReadyTab")).Header=all?"可清理缓存 · "+groups.Length+" 组":"可清理文件 · "+preview.Files.Count;
                    ((TabItem)dialog.FindName("ExcludedTab")).Header="跳过原因 · "+preview.Skipped.Count;
                    ((ListBox)dialog.FindName("Excluded")).ItemsSource=preview.Skipped;
                    foreach(var group in groups)group.PropertyChanged+=(s,e)=>{if(e.PropertyName=="Checked")update();};
                    if(all)files.ItemsSource=groups;
                    else files.ItemsSource=groups.SelectMany(group=>group.Files);
                    selectAll.IsEnabled=selectNone.IsEnabled=preview.Files.Count>0;
                    update();
                }catch(OperationCanceledException){}catch(Exception e){if(!token.IsCancellationRequested)heading.Text="分析失败："+e.GetBaseException().Message;}
            };
            try{UiTheme.ShowModal(owner,dialog);return chosen;}finally{cancel.Dispose();}
        }
    }
}
