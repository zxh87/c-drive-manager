# Run in 64-bit Windows PowerShell -STA. The layout host is invisible and never takes focus.
param(
    [Parameter(Mandatory=$true)][string]$Binary,
    [Parameter(Mandatory=$true)][string]$Output
)
$ErrorActionPreference = 'Stop'
$timer = [Diagnostics.Stopwatch]::StartNew()
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework,UIAutomationProvider,UIAutomationTypes
$binary = (Resolve-Path -LiteralPath $Binary).Path
[void][IO.Directory]::CreateDirectory($Output)
$assembly = [Reflection.Assembly]::LoadFrom($binary)
$static = [Reflection.BindingFlags]'Static,NonPublic'
$instance = [Reflection.BindingFlags]'Instance,NonPublic'
$theme = $assembly.GetType('DiskDesk.UiTheme')
$workspaceType = $assembly.GetType('DiskDesk.Workspace')
$dialogType = $assembly.GetType('DiskDesk.ActionDialog')
$dispatcher = [Windows.Threading.Dispatcher]::CurrentDispatcher
$checks = [Collections.Generic.List[string]]::new()

function Check($name, $condition) {
    if(!$condition){throw "Failed: $name"}
    $checks.Add($name)
    "PASS $name"
}
function Pump {
    $frame = [Windows.Threading.DispatcherFrame]::new()
    [void]$dispatcher.BeginInvoke([Windows.Threading.DispatcherPriority]::ApplicationIdle,[Action]{ $frame.Continue=$false })
    [Windows.Threading.Dispatcher]::PushFrame($frame)
}
function LoadWindow($name) {
    $theme.GetMethod('ReadWindow',$static).Invoke($null,@($name))
}
function Click($control) {
    $control.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent,$control))
}
function Arrange($visual,[int]$width,[int]$height) {
    if($null -ne $script:layoutHost -and [object]::ReferenceEquals($script:layoutHost.Content,$visual)){
        $script:layoutHost.Width=$width
        $script:layoutHost.Height=$height
        $script:layoutHost.UpdateLayout()
        Pump
    }
    $visual.Measure([Windows.Size]::new($width,$height))
    $visual.Arrange([Windows.Rect]::new(0,0,$width,$height))
    Pump
    foreach($table in @(Descendants $visual ([Windows.Controls.DataGrid]))){
        if($table.ActualWidth -gt 0){$table.InvalidateMeasure()}
    }
    $visual.UpdateLayout()
    Pump
}
function SaveImage($visual,$name,[int]$width,[int]$height) {
    Arrange $visual $width $height
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($width,$height,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $file = [IO.File]::Create((Join-Path $Output ($name+'.png')))
    try { $encoder.Save($file) } finally { $file.Dispose() }
}
function Descendants($element,[type]$kind) {
    for($i=0; $i -lt [Windows.Media.VisualTreeHelper]::GetChildrenCount($element); $i++){
        $child = [Windows.Media.VisualTreeHelper]::GetChild($element,$i)
        if($kind.IsInstanceOfType($child)){ $child }
        Descendants $child $kind
    }
}
function ActionEntry($path,$value) {
    $class=$assembly.GetType('DiskDesk.DialogEntry')
    $class.GetConstructors($instance)[0].Invoke(@($path,$value,$null,$null))
}

$window = LoadWindow 'Main.xaml'
$theme.GetMethod('WireChrome',$static).Invoke($null,@($window))
$window.ShowActivated=$false
$window.ShowInTaskbar=$false
$window.Opacity=0
$window.Show()
Pump
$script:layoutHost=$window
$arguments = [object[]]::new(2)
$arguments[0]=$window
$arguments[1]=[string[]]@()
$workspace = [Activator]::CreateInstance($workspaceType,$arguments)
$content = $window.Content
$rows = $workspaceType.GetField('entries',$instance).GetValue($workspace)
$samples=@(
    @('Users',164.2),@('Windows',87.6),@('Program Files',54.3),@('ProgramData',39.7),@('DevTools',26.5),
    @('hiberfil.sys',13.8),@('pagefile.sys',10.7)
)
$total=($samples | ForEach-Object {$_.GetValue(1)} | Measure-Object -Sum).Sum
foreach($sample in $samples){
    $entry=[DiskDesk.Entry]::new()
    $entry.Name=$sample[0]
    $entry.FullPath='C:\'+$entry.Name
    $entry.Folder=!$entry.Name.EndsWith('.sys')
    $entry.Size=[long]($sample[1]*1GB)
    $entry.Percent=100.0*$sample[1]/$total
    $entry.Advice=[DiskDesk.CleanupAdvice]::For($entry)
    $entry.Description=$assembly.GetType('DiskDesk.EntryHelp').GetMethod('Describe').Invoke($null,@($entry))
    $rows.Add($entry)
}
$workspaceType.GetField('totalEntries',$instance).SetValue($workspace,[uint32]$rows.Count)
$grid=$window.FindName('Rows')
$grid.SelectedIndex=0
SaveImage $content '01-ranking' 1380 884
Check 'all five ranking columns render across the viewport' (
    @(Descendants $grid ([Windows.Controls.Primitives.DataGridColumnHeader]) | Where-Object {
        $null -ne $_.Column -and $_.ActualWidth -gt 70
    }).Count -eq 5 -and ($grid.Columns | Measure-Object ActualWidth -Sum).Sum -ge $grid.ActualWidth-20
)
Check 'ranking row selection and protected root action state' ($grid.SelectedItems.Count -eq 1 -and !$window.FindName('Recycle').IsEnabled -and $window.FindName('CopyPrompt').IsEnabled)
$capacity=$window.FindName('DriveBar')
Check 'capacity indicator width follows the C: usage ratio' (
    [Math]::Abs($capacity.Template.FindName('PART_Indicator',$capacity).ActualWidth - ($capacity.ActualWidth*$capacity.Value/100)) -lt 1.1
)

$mode = $window.FindName('RankMode')
[void]$mode.ApplyTemplate()
$drop=$mode.Template.FindName('PART_Popup',$mode)
$toggle=$mode.Template.FindName('DropArrow',$mode)
Check 'themed ranking combo has popup, two-way toggle and all choices' (
    $drop -is [Windows.Controls.Primitives.Popup] -and $null -ne $toggle.GetBindingExpression([Windows.Controls.Primitives.ToggleButton]::IsCheckedProperty) -and $mode.Items.Count -eq 4
)
$popupBody=$drop.Child
SaveImage $popupBody '08-ranking-dropdown' 175 149
$popupItems=@(Descendants $popupBody ([Windows.Controls.ComboBoxItem]))
Check 'popup materializes all four themed choices' ($popupItems.Count -eq 4 -and $popupItems[0].Template.FindName('ItemFace',$popupItems[0]) -ne $null)

Click ($window.FindName('ToggleMap'))
SaveImage $content '02-space-map' 1380 884
$canvas=$window.FindName('MapCanvas')
Check 'space map draws one tile per row and clears list selection' ($canvas.Children.Count -eq 7 -and $grid.SelectedItems.Count -eq 0 -and $grid.Visibility -eq 'Collapsed')
Click ($window.FindName('ToggleMap'))
Check 'current map segment does not toggle away from the map' ($window.FindName('MapView').Visibility -eq 'Visible')
Click ($window.FindName('ListMode'))
Check 'list segment returns to the same ranked rows' ($grid.Visibility -eq 'Visible' -and $grid.Items.Count -eq 7)

$temps=[Collections.Generic.List[DiskDesk.Candidate]]::new()
$data=@(@('setup-old.tmp',812,$true),@('extract_7421\archive.tmp',436,$true),@('installer\install-output.log',106,$false),
    @('update_61F2\package.tmp',94,$true),@('render_9721.tmp',62,$false),@('trace_0824.etl',31,$false))
foreach($item in $data){
    $temps.Add([DiskDesk.Candidate]@{FullPath='C:\Users\Demo\AppData\Local\Temp\'+$item[0];Size=[long]($item[1]*1MB);Selected=$item[2]})
}
$listArgs=[object[]]::new(1)
$listArgs[0]=$temps
$workspaceType.GetMethod('BindTemps',$instance).Invoke($workspace,$listArgs)
$window.FindName('CleanTemps').IsEnabled=$true
Click ($window.FindName('CleanNav'))
SaveImage $content '03-cleanup' 1380 884
$selectionBefore=$window.FindName('CleanCount').Text
$tempGrid=$window.FindName('Temps')
$check=@(Descendants $tempGrid ([Windows.Controls.CheckBox]))[0]
[void]$check.ApplyTemplate()
$testPeer=[Windows.Automation.Peers.CheckBoxAutomationPeer]::new($check)
$provider=[Windows.Automation.Provider.IToggleProvider]$testPeer.GetPattern([Windows.Automation.Peers.PatternInterface]::Toggle)
$provider.Toggle()
Pump
Check 'temporary file checkbox updates two-way model and live totals' (!$temps[0].Selected -and $window.FindName('CleanCount').Text -ne $selectionBefore)
$provider.Toggle()
Pump
Check 'temporary file recheck restores its state and amount' ($temps[0].Selected -and $window.FindName('CleanCount').Text -eq $selectionBefore)

$bin=[DiskDesk.BinListing]::new()
foreach($item in @(@('Downloads\assets-old.zip',312),@('Desktop\design-review.pdf',244),@('Videos\preview-04.mp4',120),@('Documents\archive\notes-old.docx',76))){
    $bin.Items.Add([DiskDesk.Candidate]@{FullPath='C:\Users\Demo\'+$item[0];Size=[long]($item[1]*1MB)})
}
$bin.Count=$bin.Items.Count
$bin.Bytes=($bin.Items | Measure-Object -Property Size -Sum).Sum
$workspaceType.GetField('bin',$instance).SetValue($workspace,$bin)
$window.FindName('BinRows').ItemsSource=$bin.Items
$window.FindName('EmptyBin').IsEnabled=$true
$tabs=$window.FindName('CleanTabs')
$tabs.SelectedIndex=1
SaveImage $content '04-recycle-bin' 1380 884
Check 'recycle tab switches the operation and total' (
    $window.FindName('CleanTemps').Visibility -eq 'Collapsed' -and $window.FindName('EmptyBin').Visibility -eq 'Visible' -and
    $window.FindName('CleanRelease').Text -eq [DiskDesk.Format]::Bytes($bin.Bytes)
)
$tabs.SelectedIndex=0

$cache = LoadWindow 'CachePreview.xaml'
$cacheItems=[Collections.Generic.List[DiskDesk.CacheFile]]::new()
$roots=@((Join-Path $env:LOCALAPPDATA 'Temp'),(Join-Path $env:APPDATA 'Codex\Cache'),(Join-Path $env:APPDATA 'Code\Code Cache'),(Join-Path $env:APPDATA 'Cursor\GPUCache'))
foreach($i in 0..3){
    foreach($j in 1..($i+3)){
        $file=[DiskDesk.CacheFile]::new()
        $file.Selected=$i -lt 3
        foreach($pair in @(@('FullPath',($roots[$i]+"\file-$j.bin")),@('Root',$roots[$i]),@('Allocated',[long](190MB-($i*40MB))))){
            [void]$file.GetType().GetProperty($pair[0]).GetSetMethod($true).Invoke($file,@($pair[1].PSObject.BaseObject))
        }
        $cacheItems.Add($file)
    }
}
$cache.FindName('Heading').Visibility='Collapsed'
$cache.FindName('Scope').Text='范围包括超过 7 天的用户临时文件和已退出软件的已知可重建缓存。'
$groups=[DiskDesk.CacheGroup]::Create($cacheItems)
$tree=$cache.FindName('Files')
$tree.ItemsSource=$groups
$cache.FindName('Excluded').ItemsSource=[string[]]@('保留最近 7 天修改的临时文件。','相关软件仍在运行。')
$cache.FindName('ReadyTab').Header='可清理缓存 · 4 组'
$cache.FindName('ExcludedTab').Header='跳过原因 · 2'
$cache.FindName('Confirm').IsEnabled=$true
$cache.FindName('All').IsEnabled=$true
$cache.FindName('None').IsEnabled=$true
$cache.FindName('ExpectedRelease').Text=[DiskDesk.Format]::Bytes(($groups | Measure-Object SelectedBytes -Sum).Sum)
$cache.FindName('Summary').Text='已选 '+($groups | Measure-Object SelectedCount -Sum).Sum+' 个文件'
Arrange $cache.Content 822 604
$tree.ItemContainerGenerator.ContainerFromIndex(0).IsSelected=$true
SaveImage $cache.Content '05-cache-preview' 822 604
$groupNode=$tree.ItemContainerGenerator.ContainerFromIndex(0)
$groupNode.IsExpanded=$true
Arrange $cache.Content 822 604
$group=$groups[0]
$group.Files[0].Selected=!$group.Files[0].Selected
Pump
$mixed=@(Descendants $groupNode ([Windows.Controls.CheckBox]))[0]
[void]$mixed.ApplyTemplate()
Check 'cache tree expands and mixed group selection is displayed' (
    $groupNode.IsExpanded -and $null -ne $groupNode.ItemContainerGenerator.ContainerFromIndex(0) -and $null -eq $mixed.IsChecked -and
    $mixed.Template.FindName('Dash',$mixed).Visibility -eq 'Visible'
)

$chosenRows=[DiskDesk.DialogEntry[]]@($temps | Where-Object Selected | ForEach-Object { ActionEntry $_.FullPath $_.SizeLabel })
$confirmArgs=[object[]]::new(8)
$confirmArgs[0]='确认清理临时文件'
$confirmArgs[1]='请核对勾选的临时文件。'
$confirmArgs[2]='文件将永久删除，无法从回收站还原。'
$confirmArgs[3]='确认永久清理'
$confirmArgs[4]=$chosenRows
$confirmArgs[5]=[long]$chosenRows.Count
$confirmArgs[6]=[DiskDesk.Format]::Bytes(($temps | Where-Object Selected | Measure-Object Size -Sum).Sum)
$confirmArgs[7]=$true
$confirm=$dialogType.GetMethod('CreateConfirmation',$static).Invoke($null,$confirmArgs)
SaveImage $confirm.Content '06-confirmation' 822 604
Check 'permanent action retains its explicit confirmation and cancellable default' (
    $confirm.FindName('Entries').Items.Count -eq 3 -and !$confirm.FindName('Confirm').IsDefault -and $confirm.FindName('Back').IsCancel -and
    $confirm.FindName('Confirm').Background.Color -eq $confirm.FindResource('Danger').Color
)

$outcome=[DiskDesk.Outcome]::new()
$outcome.Done.Add($temps[0].FullPath)
$outcome.Done.Add($temps[1].FullPath)
$outcome.Skipped.Add($temps[3].FullPath+'   ·   分析后文件已修改，请重新分析')
$result=$dialogType.GetMethod('CreateResult',$static).Invoke($null,@($outcome,'已清理',$false))
SaveImage $result.Content '07-result' 822 604
Check 'result shows untouched skip details and counts' (
    $result.FindName('Entries').Items[0].Detail -eq '分析后文件已修改，请重新分析' -and $result.FindName('DoneValue').Text.StartsWith('2') -and
    $result.FindName('SkippedValue').Text.StartsWith('1') -and $result.FindName('FailedValue').Text.StartsWith('0')
)

Click ($window.FindName('BrowseNav'))
foreach($i in 1..90){
    $entry=[DiskDesk.Entry]@{Name="test-folder-$i";FullPath="C:\test-folder-$i";Folder=$true;Size=[long]1048576;Percent=0.5;Description="Folder $i"}
    $entry.Advice=[DiskDesk.CleanupAdvice]::For($entry)
    $rows.Add($entry)
}
$theme.GetMethod('AdaptMain',$static).Invoke($null,@($window,[double]810,[double]510))
SaveImage $content '09-minimum-window' 810 510
$sv=@(Descendants $grid ([Windows.Controls.ScrollViewer]))[0]
$vertical=@(Descendants $sv ([Windows.Controls.Primitives.ScrollBar])) | Where-Object {$_.Orientation -eq 'Vertical'} | Select-Object -First 1
$track=$vertical.Template.FindName('PART_Track',$vertical)
$offset=$sv.VerticalOffset
$sv.ScrollToVerticalOffset(9)
Pump
$content.UpdateLayout()
Check 'themed scrollbar track, viewport and scroll motion work at minimum size' (
    $null -ne $track.Thumb -and $sv.VerticalOffset -gt $offset -and $vertical.Value -eq $sv.VerticalOffset -and $track.Maximum -gt 0
)
$offset=$sv.VerticalOffset
$drag=[Windows.Controls.Primitives.DragDeltaEventArgs]::new(0,12)
$drag.RoutedEvent=[Windows.Controls.Primitives.Thumb]::DragDeltaEvent
$track.Thumb.RaiseEvent($drag)
Pump
Check 'scroll thumb drag advances the actual data viewport' ($sv.VerticalOffset -gt $offset)
$firstWidth=$grid.Columns[0].Width
$firstMinimum=$grid.Columns[0].MinWidth
$grid.Columns[0].MinWidth=600
$grid.Columns[0].Width=[Windows.Controls.DataGridLength]::new(600)
Arrange $content 810 510
$horizontal=@(Descendants $sv ([Windows.Controls.Primitives.ScrollBar])) | Where-Object {$_.Orientation -eq 'Horizontal'} | Select-Object -First 1
$sv.ScrollToHorizontalOffset(40)
Pump
Check 'horizontal scroll bar uses the themed track and moves wide columns' (
    $horizontal.Template.FindName('PART_Track',$horizontal).Orientation -eq 'Horizontal' -and
    $sv.HorizontalOffset -gt 0 -and $horizontal.Value -eq $sv.HorizontalOffset
)
$grid.Columns[0].Width=$firstWidth
$grid.Columns[0].MinWidth=$firstMinimum
foreach($name in 'RankMode','Refresh','StopRanking','Recycle','SafeCleanup'){
    $element=$window.FindName($name)
    if($element.Visibility -eq 'Collapsed'){continue}
    $rect=$element.TransformToAncestor($content).TransformBounds([Windows.Rect]::new(0,0,$element.ActualWidth,$element.ActualHeight))
    Check "minimum window retains $name" ($rect.Left -ge 0 -and $rect.Top -ge 0 -and $rect.Right -le 810 -and $rect.Bottom -le 510)
}
$confirm.ShowActivated=$false
$confirm.ShowInTaskbar=$false
$confirm.Opacity=0
$confirm.Show()
Pump
$script:layoutHost=$confirm
Arrange $confirm.Content 500 350
SaveImage $confirm.Content '10-minimum-dialog' 500 350
$entries=$confirm.FindName('Entries')
$firstSize=@(Descendants $entries ([Windows.Controls.TextBlock]) | Where-Object {$_.Text -eq $chosenRows[0].Value})[0]
Check 'minimum confirmation keeps list and action accessible' (
    $confirm.FindName('Entries').ActualHeight -gt 8 -and $confirm.FindName('Confirm').ActualHeight -ge 34
)
Check 'minimum confirmation preserves the first row size column' (
    $null -ne $firstSize -and $firstSize.TranslatePoint([Windows.Point]::new($firstSize.ActualWidth,0),$confirm.Content).X -le 479
)
[ordered]@{sha256=(Get-FileHash -LiteralPath $binary).Hash; seconds=[Math]::Round($timer.Elapsed.TotalSeconds,3);checks=$checks} |
    ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $Output 'checks.json')
$confirm.Close()
$window.Close()


