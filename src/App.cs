using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DiskDesk {
    public static class Program {
        [STAThread] public static int Main(string[] args) {
            if(args.Length>0 && args[0]=="--ntfs-worker")return NtfsWorker.Run(args);
            var app = new Application();
            try {
                var window=UiTheme.ReadWindow("Main.xaml");
                UiTheme.InitializeMain(window);
                if(args.Contains("--bench-hidden")){
                    window.ShowActivated=false;
                    window.ShowInTaskbar=false;
                    window.Opacity=0;
                }
                var ui=new Workspace(window,args);
                app.Run(window);
                GC.KeepAlive(ui);
                return Environment.ExitCode;
            } catch(Exception e) {
                if(args.Contains("--bench-hidden")){
                    Console.WriteLine("ERROR "+e.GetBaseException().Message);
                    return 1;
                }
                MessageBox.Show(e.GetBaseException().Message,"磁盘管理器",MessageBoxButton.OK,MessageBoxImage.Error); return 1;
            }
        }
    }

    sealed class Workspace {
        readonly Window window;
        readonly bool measure, measureScan, measureNtfs;
        enum RankMode { Auto, Everything, Ordinary, Ntfs }
        RankMode mode;
        OrdinaryScan snapshot;
        List<Entry> ordinaryRows;
        long ordinaryTotal;
        CancellationTokenSource ranking;
        readonly DataGrid grid;
        readonly SpaceMap spaceMap;
        bool mapVisible;
        uint totalEntries;
        readonly ObservableCollection<Entry> entries=new ObservableCollection<Entry>();
        readonly Dictionary<string,long?> sizes=new Dictionary<string,long?>(StringComparer.Ordinal);
        string driveRoot=Volumes.SystemRoot, dir=Volumes.SystemRoot, browseStatus="", cleanStatus="";
        Volume volume;
        bool syncingDrive, cleanAnalyzed;
        int generation;
        uint fileOffset, folderOffset;
        bool loading, cleaning, cleanupVisible;
        CancellationTokenSource scan;
        List<Candidate> temps=new List<Candidate>();
        BinListing bin;
        List<string> scanNotes=new List<string>();
        T Get<T>(string name) where T:FrameworkElement { return (T)window.FindName(name); }
        Button B(string name){return Get<Button>(name);}
        void Act(string name,RoutedEventHandler handler){B(name).Click+=handler;}
        void Show(string name,bool visible){Get<FrameworkElement>(name).Visibility=visible?Visibility.Visible:Visibility.Collapsed;}
        void Status(){
            string text=cleanupVisible?cleanStatus:browseStatus;
            var selected=grid.SelectedItem as Entry;
            if(!cleanupVisible && !loading && !cleaning && grid.SelectedItems.Count==1 && selected!=null)
                text=selected.Advice.Label+" · "+selected.Advice.Detail;
            Get<TextBlock>("Status").Text=text;
            var marker=Get<System.Windows.Shapes.Ellipse>("StatusMarker");
            marker.Visibility=string.IsNullOrEmpty(text)?Visibility.Collapsed:Visibility.Visible;
            bool attention=cleanupVisible?scanNotes.Count>0: Get<Border>("Notice").Visibility==Visibility.Visible;
            marker.Fill=(Brush)window.FindResource(loading || cleaning || scan!=null?"Steel":(attention?"Warn":"Good"));
            var statusCount=Get<TextBlock>("StatusCount");
            if(cleanupVisible){
                bool recycle=Get<TabControl>("CleanTabs").SelectedIndex==1;
                statusCount.Text=scan!=null?"":(recycle?(bin==null?"":bin.Count+" 个回收站项目"):
                    (temps.Count==0?"":temps.Count+" 个临时文件"));
            }
            else statusCount.Text=loading || totalEntries==0?"":entries.Count+" 项";
        }
        void Capacity(){
            long? total=volume==null?null:volume.Total;
            long? used=volume==null?null:total-volume.Free;
            long? available=volume==null?null:volume.Available;
            Get<TextBlock>("CapacityDiskLabel").Text=volume==null?"磁盘 ("+Volumes.Letter(driveRoot)+")":volume.DisplayName;
            Get<TextBlock>("CapacityUsed").Text=used.HasValue?Format.Bytes(used):"—";
            Get<TextBlock>("CapacityTotal").Text=total.HasValue?Format.Bytes(total):"—";
            Get<TextBlock>("CapacityFree").Text=available.HasValue?Format.Bytes(available):"—";
            Get<TextBlock>("SidebarFree").Text=available.HasValue?Format.Bytes(available)+" 可用":(volume==null?"正在读取容量…":"容量不可用");
            Show("UsageBadge",total>0 && used.HasValue);
            Get<ProgressBar>("SidebarDriveBar").Value=Get<ProgressBar>("DriveBar").Value=total>0 && used.HasValue?
                Math.Min(100,Math.Max(0,100.0*used.Value/total.Value)):0;
        }
        void RefreshDriveChoices(){
            var selector=Get<ComboBox>("DriveSelector");
            var letters=Volumes.Roots().Concat(new[]{driveRoot}).Distinct().OrderBy(root=>root).Select(Volumes.Letter).ToArray();
            syncingDrive=true;
            try{
                if(!selector.Items.Cast<string>().SequenceEqual(letters))selector.ItemsSource=letters;
                selector.SelectedItem=Volumes.Letter(driveRoot);
            }finally{syncingDrive=false;}
        }
        public Workspace(Window window,string[] args) {
            this.window=window;
            measure=args.Contains("--measure");measureScan=args.Contains("--measure-scan");measureNtfs=args.Contains("--measure-ntfs");
            grid=Get<DataGrid>("Rows"); grid.ItemsSource=entries;
            spaceMap=new SpaceMap(Get<Canvas>("MapCanvas"),Get<TextBlock>("MapSummary"),Get<TextBlock>("MapEmpty"),async row=>{
                if(row!=null && row.Folder && !row.Link){await Navigate(row.FullPath);return;}
                SetMap(false);
                if(row!=null){grid.SelectedItem=row;grid.ScrollIntoView(row);}
            });
            Act("ListMode",delegate{SetMap(false);});
            Act("ToggleMap",delegate{SetMap(true);});
            var modes=Get<ComboBox>("RankMode");
            mode=measureNtfs?RankMode.Ntfs:(measureScan?RankMode.Ordinary:RankMode.Auto);
            modes.SelectedIndex=(int)mode;
            modes.SelectionChanged+=async delegate{
                mode=(RankMode)modes.SelectedIndex;
                await Navigate(dir,true,mode==RankMode.Ntfs);
            };
            var drives=Get<ComboBox>("DriveSelector");
            RefreshDriveChoices();
            drives.DropDownOpened+=delegate{RefreshDriveChoices();};
            drives.SelectionChanged+=async delegate{
                var letter=drives.SelectedItem as string;
                if(!syncingDrive && letter!=null && letter!=Volumes.Letter(driveRoot))
                    await Navigate(letter+@"\",true,mode==RankMode.Ntfs);
            };
            Act("StopRanking",delegate{if(ranking!=null)ranking.Cancel();});
            Act("SafeCleanup",async delegate{await PreviewCaches(null);});
            grid.AddHandler(Button.ClickEvent,new RoutedEventHandler(async (s,e)=>{
                var button=e.OriginalSource as Button;
                if(button==null || !Object.Equals(button.Tag,"RankAction"))return;
                e.Handled=true;
                var row=button.DataContext as Entry;
                if(row==null || cleaning)return;
                if(scan!=null){Info("请等待常规分析完成，或先取消分析。");return;}
                var action=RankActions.Resolve(row);
                if(action==RankAction.Preview)await PreviewCaches(row);
                else if(action!=RankAction.None)ShowManaged(row,action);
            }));
            Act("BrowseNav",delegate{Switch(false);}); Act("CleanNav",delegate{Switch(true);});
            Act("Refresh",async delegate{await Navigate(dir,true,mode==RankMode.Ntfs);}); Act("More",async delegate{await Load(true);});
            Act("Explorer",delegate{try {
                Entry row=grid.SelectedItem as Entry;
                Process.Start("explorer.exe",row==null?"\""+dir+"\"":"/select,\""+row.FullPath+"\"");
            } catch(Exception e){Info(e.Message);}});
            grid.MouseDoubleClick+=async (s,e)=>{ if(!IsButtonSource(e.OriginalSource) && ItemsControl.ContainerFromElement(grid,e.OriginalSource as DependencyObject) is DataGridRow) await OpenSelected(); };
            grid.PreviewKeyDown+=async (s,e)=>{if(e.Key==Key.Enter && !IsButtonSource(e.OriginalSource)){e.Handled=true;await OpenSelected();} };
            grid.SelectionChanged+=delegate{Selection();};
            Act("CopyPrompt",async delegate {
                var row=grid.SelectedItem as Entry;
                if(row==null || grid.SelectedItems.Count!=1)return;
                string prompt=EntryHelp.Prompt(row);
                try {
                    await PromptClipboard.Copy(new System.Windows.Interop.WindowInteropHelper(window).Handle,prompt);
                    if(!window.IsVisible || row!=grid.SelectedItem)return;
                    Get<TextBlock>("Status").Text="已复制「"+row.Name+"」的提问词，可粘贴到 AI 对话中。";
                } catch (Win32Exception) {
                    if(!window.IsVisible)return;
                    ActionDialog.ShowText(window,"剪贴板被占用 · 可手动复制提问词",prompt,320,true);
                }
            });
            Act("Recycle",async delegate{await RecycleSelected();});
            Act("Analyze",async delegate{await Analyze();}); Act("CancelScan",delegate{if(scan!=null)scan.Cancel();});
            Act("CleanTemps",async delegate{await RemoveTemps();}); Act("EmptyBin",async delegate{await EmptyBin();});
            Act("ScanIssues",delegate{ActionDialog.ShowNotes(window,"分析提示","未计入清理的项目",scanNotes);});
            var cleanTabs=Get<TabControl>("CleanTabs");
            cleanTabs.SelectionChanged+=(sender,e)=>{
                if(e.Source!=cleanTabs)return;
                bool recycle=cleanTabs.SelectedIndex==1;
                Show("CleanTemps",!recycle);Show("EmptyBin",recycle);
                UpdateCleanSelection();Status();
            };
            window.Closing+=(s,e)=>{if(cleaning){e.Cancel=true;return;} if(scan!=null)scan.Cancel();if(ranking!=null)ranking.Cancel();};
            volume=Volumes.Read(driveRoot);
            Switch(false); Capacity(); Crumbs();
            window.Loaded+=async delegate {
                var ok=await Navigate(driveRoot);
                if(measure || measureScan || measureNtfs) await Measure(ok);
            };
        }
        async Task Measure(bool ok) {
            try {
                if(!ok)throw new IOException(browseStatus+" "+Get<TextBlock>("NoticeText").Text);
                await Rendered();
                var startup=(DateTime.UtcNow-Process.GetCurrentProcess().StartTime.ToUniversalTime()).TotalMilliseconds;
                if(measureScan || measureNtfs){
                    if(snapshot==null || snapshot.FromFileTable!=measureNtfs)throw new IOException(browseStatus);
                    Console.WriteLine("{0} ms={1:F2} files={2} directories={3} unreadable={4} reparse={5} rows={6}",
                        measureNtfs?"NTFS_HOME":"SCAN_HOME",startup,snapshot.FileCount,snapshot.DirectoryCount,
                        snapshot.SkippedDirectories+snapshot.IncompleteRecords,snapshot.SkippedLinks,entries.Count);
                }else if(ordinaryRows!=null)throw new IOException("Everything 索引不可用");
                var target=entries.First(e=>e.FullPath.Equals(Path.Combine(driveRoot,"Users"),StringComparison.OrdinalIgnoreCase));
                var timer=Stopwatch.StartNew();
                if(!await Navigate(target.FullPath))throw new IOException(browseStatus);
                await Rendered();
                Console.WriteLine("MEASURE {0:F2} {1:F2}",startup,timer.Elapsed.TotalMilliseconds);
            } catch(Exception e){Console.WriteLine("ERROR "+e.Message);Environment.ExitCode=2;}
            window.Close();
        }
        async Task Rendered() {
            var t=new TaskCompletionSource<bool>(); EventHandler next=null;
            next=(s,e)=>{CompositionTarget.Rendering-=next;window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle,new Action(()=>t.SetResult(true)));};
            CompositionTarget.Rendering+=next; grid.InvalidateVisual(); await t.Task;
            if(entries.Count==0 || grid.ItemContainerGenerator.ContainerFromIndex(0)==null)throw new IOException("首行未呈现");
        }
        void Switch(bool clean) {
            cleanupVisible=clean;
            Show("BrowseView",!clean); Show("CleanView",clean);
            Get<TextBlock>("Heading").Text=clean?"常规清理":"空间排行";
            Get<TextBlock>("PageDescription").Text=clean?"查看当前磁盘的临时文件与回收站。":"按大小查看当前磁盘，了解文件用途和清理建议。";
            B("CleanNav").Tag=clean?"selected":null;
            B("BrowseNav").Tag=clean?null:"selected";
            if(clean)UpdateCleanSelection();
            B("EmptyBin").Content="清空 "+Volumes.Letter(driveRoot)+" 回收站…";
            Status();
        }
        async Task OpenSelected(){
            var row=grid.SelectedItem as Entry;
            if(row!=null && row.Folder && !row.Link) await Navigate(row.FullPath);
        }
        void SetMap(bool visible){
            if(mapVisible==visible)return;
            mapVisible=visible;
            Show("MapView",visible);Show("Rows",!visible);
            B("ToggleMap").Tag=visible?"selected":null;
            B("ListMode").Tag=visible?null:"selected";
            if(visible){grid.UnselectAll();spaceMap.Show(entries,totalEntries,loading);}
            Selection();
        }
        void Crumbs(){
            var bar=Get<StackPanel>("Trail"); bar.Children.Clear();
            var stack=new Stack<string>();
            for(string p=dir;p!=null;p=Path.GetDirectoryName(p))stack.Push(p);
            foreach(var path in stack){
                string dest=path;
                bool root=dest.Equals(driveRoot,StringComparison.OrdinalIgnoreCase);
                if(!root)bar.Children.Add(new System.Windows.Shapes.Path{
                    Style=(Style)window.FindResource("Glyph"),Data=(Geometry)window.FindResource("ChevronGlyph")});
                var b=new Button{Content=root?Volumes.Letter(driveRoot):Path.GetFileName(dest),ToolTip=dest,
                    Style=(Style)window.FindResource(root?"IconButton":"QuietButton"),Padding=new Thickness(6,3,6,3),MinHeight=28};
                if(root)b.Tag=window.FindResource("FolderGlyph");
                b.Click+=async delegate{await Navigate(dest);}; bar.Children.Add(b);
            }
            if(dir.Equals(driveRoot,StringComparison.OrdinalIgnoreCase)){
                bar.Children.Add(new System.Windows.Shapes.Path{
                    Style=(Style)window.FindResource("Glyph"),Data=(Geometry)window.FindResource("ChevronGlyph")});
                bar.Children.Add(new TextBlock{Text="根目录",Foreground=(Brush)window.FindResource("Muted"),
                    VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(5,0,0,0)});
            }
            Get<ScrollViewer>("TrailScroll").ScrollToRightEnd();
        }
        async Task<bool> Navigate(string path,bool refresh=false,bool elevate=false){
            string root=Volumes.RootOf(path);
            if(root==null)return false;
            if(root!=driveRoot){
                if(cleaning || scan!=null){RefreshDriveChoices();return false;}
                driveRoot=root;
                volume=null;
                refresh=true;
                RefreshDriveChoices();
                ResetClean();
            }
            if(ranking!=null)ranking.Cancel();
            if(refresh){snapshot=null;sizes.Clear();}
            ordinaryRows=null;
            dir=path; generation++; entries.Clear(); fileOffset=folderOffset=0; loading=false;
            totalEntries=0;
            Crumbs(); Capacity(); Show("Notice",false); Show("More",false);Show("StopRanking",false);
            return await Load(false,elevate);
        }
        static Page TryIndex(string path,uint files,uint folders){
            try{
                var page=Index.Read(path,files,folders);
                if(page.Issue==null && page.Total==0 && Directory.EnumerateFileSystemEntries(path).Any())
                    page.Issue="Everything 索引未包含此目录的内容。";
                return page;
            }
            catch(Exception e){
                if(!(e is DllNotFoundException || e is BadImageFormatException || e is EntryPointNotFoundException || e is IOException))throw;
                return new Page{Issue=e is IOException?e.Message:"Everything SDK 无法加载，请确认便携版中有可用的 Everything64.dll。"};
            }
        }
        void Notice(string message){Get<TextBlock>("NoticeText").Text=message;Show("Notice",true);}
        async Task<bool> Load(bool append,bool elevate=false){
            if(loading)return false;
            int request=generation; string path=dir, root=driveRoot; uint files=fileOffset, folders=folderOffset;
            var source=new CancellationTokenSource();ranking=source;
            var token=source.Token;
            loading=true; B("More").IsEnabled=false;
            if(mapVisible)spaceMap.Show(entries,totalEntries,true);
            browseStatus=mode==RankMode.Ordinary?"正在读取目录…":"正在读取排行…";Status();
            try{
                if(!append){
                    var detected=await Task.Run(()=>Volumes.Read(root),token);
                    if(request!=generation)return false;
                    if(volume!=null && volume.Id!=detected.Id){
                        snapshot=null;
                        sizes.Clear();
                        if(scan==null)ResetClean();
                    }
                    volume=detected;
                    Capacity();
                    if(!detected.Ready){
                        Notice(detected.Error);B("Refresh").Content="重试";browseStatus=Volumes.Letter(root)+" 未就绪";return false;
                    }
                }
                Page page=null;
                string indexIssue=null;
                if((mode==RankMode.Auto || mode==RankMode.Everything) && ordinaryRows==null)
                    page=await Task.Run(()=>TryIndex(path,files,folders));
                if(request!=generation)return false;
                if(page!=null && page.Issue!=null){
                    if(mode==RankMode.Everything){
                        Notice(page.Issue);B("Refresh").Content="重新检测";browseStatus="等待 Everything 索引";return false;
                    }
                    indexIssue=page.Issue;
                    Notice("正在选择可用的扫描方式。"+indexIssue);
                    if(append){entries.Clear();fileOffset=folderOffset=0;append=false;}
                    page=null;
                }
                if(page==null){
                    if(ordinaryRows==null){
                        var current=snapshot;
                        bool build=current==null || !current.Contains(path);
                        RankMode selectedMode=mode;
                        bool fastVolume=volume.FastNtfs;
                        bool volumeAccess=fastVolume && selectedMode!=RankMode.Ordinary && NtfsWorker.CanReadVolume;
                        bool fast=build && fastVolume && (volumeAccess || elevate);
                        Show("StopRanking",true);
                        browseStatus=fast?(volumeAccess?"正在读取 NTFS 文件表…":"等待授权 NTFS 快速扫描…"):
                            (build?"普通扫描中　正在统计文件夹大小…":"正在读取本层目录…");Status();
                        IProgress<string> progress=new Progress<string>(text=>{
                            if(request==generation && loading && !token.IsCancellationRequested){browseStatus=text;Status();}
                        });
                        string fallback=null;
                        var listed=await Task.Run(()=>{
                            if(fast){
                                try{
                                    var totals=volumeAccess?NtfsScan.Read(root,token,progress.Report):NtfsWorker.Read(root,token,progress.Report);
                                    current=OrdinaryScan.FromNtfs(root,totals,token);
                                }catch(Exception e){
                                    if(!(e is IOException || e is InvalidDataException || e is System.ComponentModel.Win32Exception ||
                                        e is UnauthorizedAccessException || e is OverflowException))throw;
                                    token.ThrowIfCancellationRequested();fallback=e.GetBaseException().Message;
                                }
                            }
                            if(current==null || !current.Contains(path)){
                                if(selectedMode==RankMode.Ntfs && !fast)
                                    fallback=fastVolume?"选择 NTFS 快速扫描时可请求管理员授权。":"该盘不支持 NTFS 快速扫描。";
                                progress.Report("普通扫描中　正在统计文件夹大小…");
                                current=OrdinaryScan.Build(path,token,progress.Report);
                            }
                            return current.List(path,token);
                        },token);
                        token.ThrowIfCancellationRequested();
                        if(request!=generation)return false;
                        if(fallback!=null)Notice("已改用普通扫描。"+fallback);
                        else if(current.FromFileTable)Show("Notice",false);
                        else if(indexIssue!=null)Notice("已自动使用普通扫描。"+indexIssue);
                        snapshot=current;ordinaryRows=listed;ordinaryTotal=listed.Sum(row=>row.Size??0);
                    }
                    page=new Page{Total=(uint)ordinaryRows.Count,Rows=ordinaryRows.Skip(entries.Count).Take((int)Index.Limit).ToList()};
                    foreach(var row in page.Rows){row.Advice=CleanupAdvice.For(row);row.Description=EntryHelp.Describe(row);}
                }
                B("Refresh").Content="刷新";
                long? total; sizes.TryGetValue(path,out total);
                if(ordinaryRows!=null)total=ordinaryTotal;
                else if(!append && page.Total==page.Rows.Count)total=page.Rows.Sum(e=>e.Size??0);
                var seen=new HashSet<string>(entries.Select(e=>e.FullPath),StringComparer.Ordinal);
                foreach(var e in page.Rows){
                    if(!seen.Add(e.FullPath))continue;
                    e.Percent=total>0 && e.Size.HasValue?Math.Min(100,100.0*e.Size.Value/total.Value):-1;
                    if(e.Folder && ordinaryRows==null)sizes[e.FullPath]=e.Size; entries.Add(e);
                }
                folderOffset+=(uint)page.Rows.Count(row=>row.Folder);
                fileOffset+=(uint)page.Rows.Count(row=>!row.Folder);
                Show("More",fileOffset+folderOffset<page.Total && page.Rows.Count>0);
                totalEntries=page.Total;
                browseStatus=(ordinaryRows==null?"Everything 索引":(snapshot.FromFileTable?"NTFS 快速扫描":"普通扫描"))+
                    " · 已显示 "+entries.Count+" / "+page.Total+" 项";
                if(ordinaryRows!=null && snapshot.IncompleteRecords>0)
                    browseStatus+=" · "+snapshot.IncompleteRecords+" 条文件表记录未读取，大小仅供参考。";
                if(ordinaryRows!=null && (snapshot.SkippedDirectories>0 || snapshot.SkippedLinks>0))
                    browseStatus+=" · 跳过 "+snapshot.SkippedDirectories+" 个读取不完整的目录、"+snapshot.SkippedLinks+" 个链接或重解析点。占比按已统计大小计算。";
                return true;
            }catch(OperationCanceledException){if(request==generation){browseStatus="已取消扫描";B("Refresh").Content="重新扫描";}return false;}
            catch(Exception e){if(request==generation){Notice(e.GetBaseException().Message);browseStatus="无法读取目录排行";B("Refresh").Content="重试";}return false;}
            finally{
                if(ranking==source)ranking=null;source.Dispose();
                if(request==generation){
                    loading=false;Show("StopRanking",false);B("More").IsEnabled=true;
                    if(mapVisible)spaceMap.Show(entries,totalEntries,false);
                    Selection();Status();
                }
            }
        }
        static bool IsButtonSource(object source){
            for(var item=source as Visual;item!=null;item=VisualTreeHelper.GetParent(item) as Visual)
                if(item is Button)return true;
            return false;
        }
        async Task PreviewCaches(Entry row){
            if(cleaning || scan!=null)return;
            try{
                if(row!=null && !Volumes.OnDrive(row.FullPath,driveRoot))return;
                var roots=row==null?CleanupAdvice.DirectRoots(true).Where(path=>Volumes.OnDrive(path,driveRoot)).ToArray():new[]{row.FullPath};
                var chosen=CachePreviewDialog.Choose(window,roots,row==null,driveRoot);
                if(chosen!=null && chosen.Length>0)
                    await RunOperation(()=>CacheCleanup.Commit(chosen),"已清理",true);
            }catch(Exception e){Info(e.GetBaseException().Message);}
        }
        void ShowManaged(Entry row,RankAction action){
            string message=row.Advice.Detail;
            try{
                var target=RankActions.Target(action,row.FullPath);
                if(target!=null){Process.Start(target);Get<TextBlock>("Status").Text="已请求打开清理入口。"+message;return;}
                if(action!=RankAction.Instructions)message="此电脑未找到对应入口。"+message;
            }catch(Exception e){message="无法打开清理入口："+e.Message+Environment.NewLine+message;}
            ActionDialog.ShowText(window,"清理方法 · "+row.Name,row.FullPath+Environment.NewLine+Environment.NewLine+message,275);
        }
        void Selection(){
            B("SafeCleanup").IsEnabled=!cleaning && scan==null;
            Get<ComboBox>("DriveSelector").IsEnabled=!cleaning && scan==null;
            B("CopyPrompt").IsEnabled=grid.SelectedItems.Count==1;
            Get<TextBlock>("SelectedRows").Text=mapVisible?"":(grid.SelectedItems.Count==0?"未选中项目":"已选 "+grid.SelectedItems.Count+" 项");
            Status();
            B("Recycle").IsEnabled=!cleaning && scan==null && volume!=null && volume.LocalStorage && grid.SelectedItems.Count>0 &&
                grid.SelectedItems.Cast<Entry>().All(x=>!x.Link && Volumes.OnDrive(x.FullPath,driveRoot) && Clean.PersonalPath(x.FullPath));
        }
        void Info(string s){ActionDialog.ShowMessage(window,s);}
        static string Summary(IEnumerable<long?> items){
            var values=items.ToArray();int unknown=values.Count(v=>!v.HasValue);
            return values.Length+" 项，共 "+Format.Bytes(values.Sum(v=>v??0))+(unknown==0?"":"（另有 "+unknown+" 项大小未知）");
        }
        void Report(Outcome outcome,string verb,bool cache){
            UiTheme.ShowModal(window,ActionDialog.CreateResult(outcome,verb,cache));
        }
        async Task RecycleSelected(){
            var selected=grid.SelectedItems.Cast<Entry>().ToArray();
            if(cleaning || scan!=null || selected.Length==0 ||
                selected.Any(x=>x.Link || !Volumes.OnDrive(x.FullPath,driveRoot) || !Clean.PersonalPath(x.FullPath)))return;
            var dialog=ActionDialog.CreateConfirmation("确认移入回收站",Summary(selected.Select(x=>x.Size)),
                "移入后可在 Windows 回收站还原。","移入回收站",
                selected.Select(x=>new DialogEntry(x.FullPath,x.SizeLabel)),selected.Length,null,false);
            if(UiTheme.ShowModal(window,dialog)!=true)return;
            await RunOperation(()=>{var o=new Outcome();foreach(var x in selected)o.Run(x.FullPath,()=>Clean.Recycle(x.FullPath));return o;},"已移入回收站");
        }
        void Busy(bool busy){
            cleaning=busy; foreach(string name in new[]{"BrowseView","CleanView","BrowseNav","CleanNav"})Get<FrameworkElement>(name).IsEnabled=!busy;
            Selection();
            if(busy){browseStatus=cleanStatus="正在处理，请稍候…";Status();}
        }
        async Task RunOperation(Func<Outcome> work,string verb,bool cache=false){
            if(cleaning)return;Busy(true);
            try{var outcome=await Clean.Sta(work);snapshot=null;sizes.Clear();Report(outcome,verb,cache);await Navigate(dir,true);}
            catch(Exception e){Info(e.GetBaseException().Message);}
            finally{Busy(false);Selection();}
            if(cleanupVisible)await Analyze();
            else ResetClean();
        }
        void ResetClean(){
            cleanAnalyzed=false;bin=null;cleanStatus="";
            scanNotes=new List<string>();
            BindTemps(null);
            B("CleanTemps").IsEnabled=B("EmptyBin").IsEnabled=false;
            B("EmptyBin").Content="清空 "+Volumes.Letter(driveRoot)+" 回收站…";
            Show("ScanIssues",false);
            Get<DataGrid>("BinRows").ItemsSource=null;
            Get<TabItem>("BinTab").ToolTip=null;
            Get<TextBlock>("CleanHint").Text="分析 "+Volumes.Letter(driveRoot)+" 的用户临时文件和回收站。";
        }
        void BindTemps(List<Candidate> items){
            foreach(var item in temps)item.PropertyChanged-=TempSelectionChanged;
            temps=items??new List<Candidate>();
            foreach(var item in temps)item.PropertyChanged+=TempSelectionChanged;
            Get<DataGrid>("Temps").ItemsSource=items;
            Get<TabItem>("TempTab").ToolTip=items==null?null:Summary(items.Select(item=>item.Size));
            UpdateCleanSelection();
        }
        void TempSelectionChanged(object sender,PropertyChangedEventArgs e){
            if(e.PropertyName=="Selected")UpdateCleanSelection();
        }
        void UpdateCleanSelection(){
            bool recycle=Get<TabControl>("CleanTabs").SelectedIndex==1;
            long count=0, size=0;
            if(recycle){
                if(bin!=null){count=bin.Count;size=bin.Bytes;}
            }else{
                foreach(var item in temps){
                    if(!item.Selected)continue;
                    count++;size+=item.Size??0;
                }
            }
            Get<TextBlock>("CleanCount").Text=recycle?"共 "+count+" 项":"已选 "+count+" 项";
            Get<TextBlock>("CleanRelease").Text=Format.Bytes(size);
            Show("CleanReleaseCard",count>0);
            if(scan==null && cleanAnalyzed){
                string drive=Volumes.Letter(driveRoot);
                Get<TextBlock>("CleanHint").Text=recycle?
                    (bin==null?drive+" 的回收站不可用。":"显示当前用户在 "+drive+" 回收站中的项目。"):
                    (Volumes.OnDrive(Path.GetTempPath(),driveRoot)?"默认勾选最后修改超过 7 天的临时文件，可调整后预览。":drive+" 没有当前用户的临时目录。");
            }
        }
        async Task Analyze(){
            if(scan!=null || cleaning)return;
            string root=driveRoot;
            ResetClean();
            var source=new CancellationTokenSource(); scan=source; Selection();
            B("Analyze").IsEnabled=false;Show("CancelScan",true);
            Get<TextBlock>("CleanHint").Text="正在分析…";cleanStatus="读取临时文件和回收站明细";Status();
            List<Candidate> found=null;
            try{
                if(Volumes.OnDrive(Path.GetTempPath(),root)){
                    try{var result=await Task.Run(()=>Clean.AnalyzeTemp(Clean.TempRoot(),source.Token));found=result.Items;scanNotes.AddRange(result.Skipped);}
                    catch(Exception e){if(e is OperationCanceledException)throw;scanNotes.Add("临时目录 · "+e.Message);}
                }
                source.Token.ThrowIfCancellationRequested();
                BinListing foundBin=null;
                try{foundBin=await Clean.Sta(()=>Bin.List(root));}catch(Exception e){scanNotes.Add("回收站 · "+e.GetBaseException().Message);}
                source.Token.ThrowIfCancellationRequested();
                bin=foundBin;
                BindTemps(found);
                if(bin!=null){
                    Get<DataGrid>("BinRows").ItemsSource=bin.Items;
                    Get<TabItem>("BinTab").ToolTip=bin.Count+" 项，共 "+Format.Bytes(bin.Bytes);
                }
                cleanAnalyzed=true;
                B("CleanTemps").IsEnabled=temps.Count>0;B("EmptyBin").IsEnabled=bin!=null && bin.Count>0;
                cleanStatus="分析完成"+(scanNotes.Count>0?"   ·   "+scanNotes.Count+" 条提示":"");Show("ScanIssues",scanNotes.Count>0);
            }catch(OperationCanceledException){cleanStatus="已取消分析";Get<TextBlock>("CleanHint").Text="可以重新分析。";}
            finally{source.Dispose();scan=null;Selection();B("Analyze").IsEnabled=true;Show("CancelScan",false);UpdateCleanSelection();Status();}
        }
        async Task RemoveTemps(){
            var chosen=temps.Where(x=>x.Selected && Volumes.OnDrive(x.FullPath,driveRoot)).ToArray();
            if(chosen.Length==0){Info("请先勾选当前磁盘上的临时文件。");return;}
            var sizes=chosen.Select(x=>x.Size);
            var dialog=ActionDialog.CreateConfirmation("确认清理临时文件","请核对勾选的临时文件。",
                "文件将永久删除，无法从回收站还原。"+Summary(sizes)+"。","确认永久清理",
                chosen.Select(x=>new DialogEntry(x.FullPath,x.SizeLabel)),chosen.Length,Format.Bytes(sizes.Sum(size=>size??0)),true);
            if(UiTheme.ShowModal(window,dialog)!=true)return;
            await RunOperation(()=>{var o=new Outcome();foreach(var x in chosen)o.Run(x.FullPath,()=>Clean.DeleteTemp(x));return o;},"已清理");
        }
        async Task EmptyBin(){
            if(cleaning || scan!=null || bin==null || bin.Count==0 || bin.Root!=driveRoot)return;
            var preview=bin;
            string title=Volumes.Letter(preview.Root)+" 回收站";
            var dialog=ActionDialog.CreateConfirmation("确认清空 "+title,"核对当前用户在 "+title+" 中的项目。",
                "将永久清空该盘回收站，分析时共 "+preview.Count+" 项，"+Format.Bytes(preview.Bytes)+"。",
                "永久清空 "+title,preview.Items.Select(x=>new DialogEntry(x.FullPath,x.SizeLabel)),
                preview.Count,Format.Bytes(preview.Bytes),true);
            if(UiTheme.ShowModal(window,dialog)!=true)return;
            await RunOperation(()=>{var o=new Outcome();o.Run(title,()=>Bin.EmptyChecked(preview));return o;},"已清空");
        }
    }
}
