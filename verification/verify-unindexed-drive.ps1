# Run in Windows PowerShell -STA with Everything available to query. The window stays hidden.
param([Parameter(Mandatory=$true)][string]$Exe,[Parameter(Mandatory=$true)][string]$ReportPath)
$ErrorActionPreference='Stop'
$clock=[Diagnostics.Stopwatch]::StartNew()
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$exe=(Resolve-Path -LiteralPath $Exe).Path
$env:PATH=(Split-Path $exe)+';'+$env:PATH
$assembly=[Reflection.Assembly]::LoadFrom($exe)
$static=[Reflection.BindingFlags]'Static,NonPublic'
$instance=[Reflection.BindingFlags]'Instance,NonPublic'
$workspaceType=$assembly.GetType('DiskDesk.Workspace')
$checks=[Collections.Generic.List[string]]::new()
function Check([string]$name,[bool]$passed){
    if(!$passed){throw "Failed: $name"}
    $checks.Add($name)
    "PASS $name"
}
function WaitForUi([Threading.Tasks.Task]$task=$null) {
    $frame=[Windows.Threading.DispatcherFrame]::new()
    $timer=[Windows.Threading.DispatcherTimer]::new()
    $wait=[Diagnostics.Stopwatch]::StartNew()
    $timer.Interval=[TimeSpan]::FromMilliseconds(20)
    $timer.Add_Tick({
        $finished=if($null -ne $task){$task.IsCompleted}else{!$loading.GetValue($workspace)}
        if($finished -or $wait.Elapsed.TotalSeconds -ge 15){$frame.Continue=$false}
    })
    $timer.Start()
    try{[Windows.Threading.Dispatcher]::PushFrame($frame)}finally{$timer.Stop()}
    if($null -ne $task){
        if(!$task.IsCompleted){throw 'Navigation timed out'}
        [void]$task.GetAwaiter().GetResult()
    }elseif($loading.GetValue($workspace)){throw 'Ranking timed out'}
}

$mounted=[IO.DriveInfo]::GetDrives().Name
$letter='Z','Y','X','W' | Where-Object { ($_+':\') -notin $mounted } | Select-Object -First 1
if(!$letter){throw 'No free letter for the test volume'}
$alias=$letter+':'
$root=$alias+'\'
$fixture=Join-Path $PSScriptRoot ('unindexed-'+[Guid]::NewGuid().ToString('N'))
$child=Join-Path $fixture 'Nested'
$second=Join-Path $child 'Second'
$empty=Join-Path $fixture 'Empty'
$sample=Join-Path $child 'sample.bin'
$deepSample=Join-Path $second 'deep.bin'
$mapped=$false
try{
    if(Test-Path -LiteralPath $fixture){throw 'Fixture path already exists'}
    foreach($path in $fixture,$child,$second,$empty){[void][IO.Directory]::CreateDirectory($path)}
    [IO.File]::WriteAllBytes($sample,[byte[]]::new(12345))
    [IO.File]::WriteAllBytes($deepSample,[byte[]]::new(512))
    & subst.exe $alias $fixture
    if($LASTEXITCODE -ne 0){throw 'Failed to mount the test drive'}
    $mapped=$true
    foreach($path in $root,($root+'Nested'),($root+'Nested\Second')){
        $index=[DiskDesk.Index]::Read($path,0,0)
        if($index.Issue -or $index.Total -ne 0){throw "Expected Everything to respond without indexing $path"}
    }
    Check 'Everything is available but the test drive and children are unindexed' (Test-Path -LiteralPath ($root+'Nested\sample.bin'))

    [Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
    $window=$assembly.GetType('DiskDesk.UiTheme').GetMethod('ReadWindow',$static).Invoke($null,@('Main.xaml'))
    $argsList=[object[]]::new(2)
    $argsList[0]=$window
    $argsList[1]=[string[]]@()
    $workspace=[Activator]::CreateInstance($workspaceType,$argsList)
    $loading=$workspaceType.GetField('loading',$instance)
    $snapshot=$workspaceType.GetField('snapshot',$instance)
    $currentPath=$workspaceType.GetField('dir',$instance)
    $navigate=$workspaceType.GetMethod('Navigate',$instance)
    $openSelected=$workspaceType.GetMethod('OpenSelected',$instance)
    $rows=$window.FindName('Rows')
    $mode=$window.FindName('RankMode')
    $window.FindName('DriveSelector').SelectedItem=$alias
    WaitForUi
    $rootScan=$snapshot.GetValue($workspace)
    Check 'Auto shows the root of the unindexed drive using the ordinary scan' (
        $mode.SelectedIndex -eq 0 -and $currentPath.GetValue($workspace) -eq $root -and
        $null -ne $rootScan -and !$rootScan.GetType().GetField('FromFileTable',$instance).GetValue($rootScan) -and
        $rows.Items.Count -eq 2 -and $rows.Items[0].Name -eq 'Nested')

    $rows.SelectedItem=$rows.Items[0]
    WaitForUi ($openSelected.Invoke($workspace,$null))
    $firstRow=$rows.Items | Where-Object Name -eq 'sample.bin'
    Check 'Auto shows the file after opening an unindexed subfolder' (
        $currentPath.GetValue($workspace) -eq ($root+'Nested') -and $rows.Items.Count -eq 2 -and
        $firstRow.FullPath -eq ($root+'Nested\sample.bin') -and $firstRow.Size -eq 12345)
    $rows.SelectedItem=$rows.Items | Where-Object Name -eq 'Second'
    WaitForUi ($openSelected.Invoke($workspace,$null))
    Check 'deeper navigation reuses the same scan snapshot' (
        [object]::ReferenceEquals($rootScan,$snapshot.GetValue($workspace)) -and
        $rows.Items.Count -eq 1 -and $rows.Items[0].FullPath -eq ($root+'Nested\Second\deep.bin') -and $rows.Items[0].Size -eq 512)
    $mode.SelectedIndex=1
    WaitForUi
    Check 'forced Everything mode reports the missing contents on a nonempty subfolder' (
        $rows.Items.Count -eq 0 -and $window.FindName('Notice').Visibility -eq 'Visible')
    $mode.SelectedIndex=0
    WaitForUi
    Check 'switching back to Auto restores the subfolder contents' ($rows.Items.Count -eq 1 -and $rows.Items[0].Name -eq 'deep.bin')
    WaitForUi ($navigate.Invoke($workspace,@(($root+'Empty'),$false,$false)))
    Check 'genuinely empty folders continue to show zero entries without an index warning' (
        $rows.Items.Count -eq 0 -and $currentPath.GetValue($workspace) -eq ($root+'Empty') -and
        $window.FindName('Notice').Visibility -eq 'Collapsed')
    [pscustomobject]@{exe_sha256=(Get-FileHash -LiteralPath $exe).Hash;drive=$root;checks=$checks;
        seconds=[Math]::Round($clock.Elapsed.TotalSeconds,3)} |
        ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 -LiteralPath $ReportPath
}finally{
    if($mapped -and (Test-Path -LiteralPath ($root+'Nested\sample.bin'))){& subst.exe $alias /D}
    foreach($path in $sample,$deepSample){if([IO.File]::Exists($path)){[IO.File]::Delete($path)}}
    foreach($path in $second,$child,$empty,$fixture){if([IO.Directory]::Exists($path)){[IO.Directory]::Delete($path,$false)}}
}
