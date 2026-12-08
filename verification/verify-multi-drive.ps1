# Run in Windows PowerShell -STA. The real WPF controls are exercised without displaying a window.
param([Parameter(Mandatory=$true)][string]$Binary,[Parameter(Mandatory=$true)][string]$Output)
$ErrorActionPreference='Stop'
$timer=[Diagnostics.Stopwatch]::StartNew()
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$exe=(Resolve-Path -LiteralPath $Binary).Path
$env:PATH=(Split-Path $exe)+';'+$env:PATH
$asm=[Reflection.Assembly]::LoadFrom($exe)
$static=[Reflection.BindingFlags]'Static,NonPublic'
$instance=[Reflection.BindingFlags]'Instance,NonPublic'
$wtype=$asm.GetType('DiskDesk.Workspace')
$vtype=$asm.GetType('DiskDesk.Volumes')
$checks=[Collections.Generic.List[string]]::new()
function Check($name,$condition){
    if(!$condition){throw "Failed: $name"}
    $checks.Add($name)
    "PASS $name"
}
function Click($control){
    $control.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent,$control))
}
function Await([Threading.Tasks.Task]$task,$field=$null,[int]$limit=70){
    $frame=[Windows.Threading.DispatcherFrame]::new()
    $watch=[Diagnostics.Stopwatch]::StartNew()
    $poll=[Windows.Threading.DispatcherTimer]::new()
    $poll.Interval=[TimeSpan]::FromMilliseconds(20)
    $poll.Add_Tick({
        if(($null -ne $task -and $task.IsCompleted) -or
           ($null -ne $field -and !$field.GetValue($workspace)) -or $watch.Elapsed.TotalSeconds -ge $limit){
            $frame.Continue=$false
        }
    })
    $poll.Start()
    try{[Windows.Threading.Dispatcher]::PushFrame($frame)}finally{$poll.Stop()}
    if($null -ne $task){
        if(!$task.IsCompleted){throw 'Task timed out'}
        return $task.GetAwaiter().GetResult()
    }
    if($field.GetValue($workspace)){throw 'Ranking did not settle'}
}
function Render($body,[string]$name,[int]$w,[int]$h){
    $body.Measure([Windows.Size]::new($w,$h))
    $body.Arrange([Windows.Rect]::new(0,0,$w,$h))
    $body.UpdateLayout()
    $bitmap=[Windows.Media.Imaging.RenderTargetBitmap]::new($w,$h,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($body)
    $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $image=[IO.File]::Create((Join-Path $Output $name))
    try{$encoder.Save($image)}finally{$image.Dispose()}
}
$targetRoot=[IO.Path]::GetPathRoot($PSScriptRoot)
$systemRoot=[IO.Path]::GetPathRoot([Environment]::SystemDirectory)
if($targetRoot -eq $systemRoot){throw 'Run this check from a non-system drive'}
$fixture=Join-Path $PSScriptRoot ('multi-sample-'+[Guid]::NewGuid().ToString('N'))
$child=Join-Path $fixture 'Larger'
$large=Join-Path $child 'nested.bin'
$small=Join-Path $fixture 'small.bin'
$letter=$targetRoot.Substring(0,2)
try{
    if([IO.Directory]::Exists($fixture)){throw 'Fixture already exists'}
    [void][IO.Directory]::CreateDirectory($child)
    [IO.File]::WriteAllBytes($large,[byte[]]::new(32768))
    [IO.File]::WriteAllBytes($small,[byte[]]::new(1024))
    [void][IO.Directory]::CreateDirectory($Output)
    $window=$asm.GetType('DiskDesk.UiTheme').GetMethod('ReadWindow',$static).Invoke($null,@('Main.xaml'))
    [Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
    $arguments=[object[]]::new(2)
    $arguments[0]=$window
    $arguments[1]=[string[]]@('--measure-scan')
    $workspace=[Activator]::CreateInstance($wtype,$arguments)
    $select=$window.FindName('DriveSelector')
    $grid=$window.FindName('Rows')
    $binField=$wtype.GetField('bin',$instance)
    $loadingField=$wtype.GetField('loading',$instance)
    $activeRoot=$wtype.GetField('driveRoot',$instance)
    $activePath=$wtype.GetField('dir',$instance)
    $go=$wtype.GetMethod('Navigate',$instance)
    $drives=[IO.DriveInfo]::GetDrives().Name
    Check 'selector contains the Windows drive letters and begins on the system volume' (
        $select.SelectedItem -eq $systemRoot.Substring(0,2) -and (($select.Items | ForEach-Object {$_+'\'}) -join ',') -eq ($drives -join ','))

    $stale=[DiskDesk.BinListing]::new()
    $stale.Count=1
    $stale.Items.Add([DiskDesk.Candidate]@{FullPath=(Join-Path $systemRoot 'test.bin');Size=42})
    $binField.SetValue($workspace,$stale)
    $window.FindName('BinRows').ItemsSource=$stale.Items
    $window.FindName('EmptyBin').IsEnabled=$true
    $select.SelectedItem=$letter
    Check 'selecting another drive starts at its root and drops the previous cleanup preview' (
        $activePath.GetValue($workspace) -eq $targetRoot -and $null -eq $binField.GetValue($workspace) -and
        $window.FindName('BinRows').Items.Count -eq 0 -and !$window.FindName('EmptyBin').IsEnabled)
    $task=$go.Invoke($workspace,@($fixture.PSObject.BaseObject,$false,$false))
    Check 'ordinary scanning on selected data drive returns the exact fixture sizes' (
        (Await $task) -and $grid.Items.Count -eq 2 -and $grid.Items[0].FullPath -eq $child -and
        $grid.Items[0].Size -eq 32768 -and $grid.Items[1].Size -eq 1024)
    $actualDrive=[IO.DriveInfo]::new($targetRoot)
    Check 'capacity and breadcrumb both use the selected drive' (
        $window.FindName('CapacityDiskLabel').Text.Contains($letter) -and
        $window.FindName('CapacityTotal').Text -eq [DiskDesk.Format]::Bytes($actualDrive.TotalSize) -and
        $window.FindName('Trail').Children[0].Content -eq $letter)

    $body=$window.Content
    $body.Background=$window.Background
    Render $body 'data-drive-ranking.png' 1380 884
    Click ($window.FindName('ToggleMap'))
    Render $body 'data-drive-map.png' 1380 884
    $tile=$window.FindName('MapCanvas').Children | Where-Object {$_.ToolTip -like "$child *"} | Select-Object -First 1
    if(!$tile){throw 'Data drive tile was not created'}
    Click $tile
    Await $null $loadingField 10
    Check 'a data-drive map tile navigates without reverting to the system drive' (
        $activePath.GetValue($workspace) -eq $child -and $grid.Items.Count -eq 1 -and $grid.Items[0].FullPath -eq $large)
    Click ($window.FindName('ListMode'))
    Click ($window.FindName('CleanNav'))
    $analyze=$wtype.GetMethod('Analyze',$instance).Invoke($workspace,$null)
    [void](Await $analyze)
    $bin=$binField.GetValue($workspace)
    if($null -eq $bin){throw ("Selected recycle bin could not be read: "+($wtype.GetField('scanNotes',$instance).GetValue($workspace) -join ' | '))}
    Check 'cleanup reads the selected recycle bin and omits temporary files belonging to another volume' (
        $window.FindName('Temps').Items.Count -eq 0 -and
        $bin.GetType().GetField('Root',$instance).GetValue($bin) -eq $targetRoot -and
        @($bin.Items | Where-Object {!$_.FullPath.StartsWith($targetRoot,[StringComparison]::OrdinalIgnoreCase)}).Count -eq 0)

    $advice=[DiskDesk.CleanupAdvice]::For([DiskDesk.Entry]@{FullPath=($targetRoot+'System Volume Information');Folder=$true})
    Check 'secondary drive system metadata receives a keep recommendation' ($advice.Label -eq [DiskDesk.CleanupAdvice]::For(
        [DiskDesk.Entry]@{FullPath=($systemRoot+'System Volume Information');Folder=$true}).Label)
    $unused=(65..90 | ForEach-Object {([char]$_).ToString()+':\'} | Where-Object {$_ -notin $drives} | Select-Object -First 1)
    if($unused){
        Click ($window.FindName('BrowseNav'))
        $missing=$go.Invoke($workspace,@($unused.PSObject.BaseObject,$true,$false))
        Check 'an unavailable drive shows a notice and clears the previous ranking' (
            !(Await $missing) -and $grid.Items.Count -eq 0 -and $window.FindName('Notice').Visibility -eq 'Visible')
        $back=$go.Invoke($workspace,@($fixture.PSObject.BaseObject,$false,$false))
        Check 'a working drive can be selected after a disconnected drive' ((Await $back) -and $grid.Items.Count -eq 2)
    }
    $ht=$asm.GetType('DiskDesk.UiTheme')
    $ht.GetMethod('AdaptMain',$static).Invoke($null,@($window,[double]810,[double]510))
    Render $body 'data-drive-minimum.png' 810 510
    Check 'the drive selector is usable at the minimum window size' ($select.ActualWidth -ge 70 -and $select.ActualHeight -ge 28)
    [pscustomobject]@{sha256=(Get-FileHash $exe).Hash;drive=$targetRoot;drives=$drives;checks=$checks;
        seconds=[Math]::Round($timer.Elapsed.TotalSeconds,3)} |
        ConvertTo-Json -Depth 3 | Set-Content -Encoding UTF8 (Join-Path $Output 'checks.json')
}finally{
    foreach($file in @($large,$small)){if([IO.File]::Exists($file)){[IO.File]::Delete($file)}}
    foreach($dir in @($child,$fixture)){if([IO.Directory]::Exists($dir)){[IO.Directory]::Delete($dir,$false)}}
}
