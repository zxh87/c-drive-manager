# Only formats a newly created, UUID-named virtual disk owned by this test.
param(
    [string]$Binary=(Join-Path $PSScriptRoot '..\portable\CDriveManager.exe'),
    [string]$ReportPath=(Join-Path $PSScriptRoot 'isolated-bin.json'),
    [switch]$ExFatScan
)
$ErrorActionPreference='Stop'
$clock=[Diagnostics.Stopwatch]::StartNew()
$run=[Guid]::NewGuid().ToString('N')
$directory=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot "volume-$run"))
[void][IO.Directory]::CreateDirectory($directory)
$image=Join-Path $directory 'bin-test.vhdx'
$commands=Join-Path $directory 'create.txt'
$report=[ordered]@{started=[DateTimeOffset]::Now.ToString('o'); image=$image}
try {
    if(Test-Path -LiteralPath $image){throw "Image already exists"}
    [IO.File]::WriteAllText($commands,("create vdisk file=""$image"" maximum=128 type=expandable"+[Environment]::NewLine),[Text.Encoding]::Default)
    $log=& diskpart.exe /s $commands
    if(!(Test-Path -LiteralPath $image)){throw ('Disposable image could not be created: ' + ($log -join ' '))}
    $mount=Mount-DiskImage -ImagePath $image -NoDriveLetter -PassThru
    $driveDisk=$mount | Get-Disk
    if(@($driveDisk).Count -ne 1 -or $driveDisk.BusType -ne 'File Backed Virtual' -or $driveDisk.Size -ne 128MB -or $driveDisk.IsSystem -or $driveDisk.IsBoot -or $driveDisk.PartitionStyle -ne 'RAW'){throw 'Unexpected virtual disk identity'}
    $driveDisk | Initialize-Disk -PartitionStyle MBR
    $partition=($mount | Get-Disk) | New-Partition -UseMaximumSize
    $label='DD'+$run.Substring(0,9)
    $fileSystem=if($ExFatScan){'exFAT'}else{'NTFS'}
    Format-Volume -Partition $partition -FileSystem $fileSystem -NewFileSystemLabel $label -Confirm:$false -Force | Out-Null
    $letter=$null
    foreach($candidate in 'ZYXWVUTSRQPONMLKJI'.ToCharArray()){
        if(!(Get-Volume -DriveLetter $candidate -ErrorAction SilentlyContinue) -and ![IO.DriveInfo]::GetDrives().Name.Contains((''+$candidate+':\'))){$letter=$candidate;break}
    }
    if(!$letter){throw 'No free test drive letter'}
    $root=(''+$letter+':\')
    $partition | Add-PartitionAccessPath -AccessPath $root
    function Assert-IsolatedDrive {
        $attached=Get-DiskImage -ImagePath $image
        $disk=$attached | Get-Disk
        $p=Get-Partition -DriveLetter $letter
        if(!$attached.Attached -or !$attached.ImagePath.Equals($image,[StringComparison]::OrdinalIgnoreCase) -or $disk.Number -ne $p.DiskNumber -or $p.PartitionNumber -ne $partition.PartitionNumber -or
           (Get-Volume -DriveLetter $letter).FileSystemLabel -ne $label -or $letter -eq 'C'){throw 'Test volume identity changed'}
    }
    Assert-IsolatedDrive
    $exe=(Resolve-Path -LiteralPath $Binary).Path
    $report['exe_sha256']=(Get-FileHash $exe).Hash
    $report['drive']=$root
    $report['filesystem']=$fileSystem
    $assembly=[Reflection.Assembly]::LoadFrom($exe)
    $file=Join-Path $root ('test-'+$run+'.bin')
    [IO.File]::WriteAllBytes($file,(New-Object byte[] 8192))
    if($ExFatScan){
        Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
        $static=[Reflection.BindingFlags]'Static,NonPublic'
        $instance=[Reflection.BindingFlags]'Instance,NonPublic'
        [Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
        $window=$assembly.GetType('DiskDesk.UiTheme').GetMethod('ReadWindow',$static).Invoke($null,@('Main.xaml'))
        $wtype=$assembly.GetType('DiskDesk.Workspace')
        $arguments=[object[]]::new(2)
        $arguments[0]=$window
        $arguments[1]=[string[]]@('--measure-ntfs')
        $workspace=[Activator]::CreateInstance($wtype,$arguments)
        $task=$wtype.GetMethod('Navigate',$instance).Invoke($workspace,@($root.PSObject.BaseObject,$true,$true))
        $frame=[Windows.Threading.DispatcherFrame]::new()
        $watch=[Diagnostics.Stopwatch]::StartNew()
        $poll=[Windows.Threading.DispatcherTimer]::new()
        $poll.Interval=[TimeSpan]::FromMilliseconds(30)
        $poll.Add_Tick({if($task.IsCompleted -or $watch.Elapsed.TotalSeconds -ge 10){$frame.Continue=$false}})
        $poll.Start()
        try{[Windows.Threading.Dispatcher]::PushFrame($frame)}finally{$poll.Stop()}
        if(!$task.IsCompleted -or !$task.GetAwaiter().GetResult()){throw 'exFAT ranking failed'}
        $snapshot=$wtype.GetField('snapshot',$instance).GetValue($workspace)
        $fromFileTable=$snapshot.GetType().GetField('FromFileTable',$instance).GetValue($snapshot)
        $listed=@($window.FindName('Rows').Items | Where-Object FullPath -eq $file)
        if($fromFileTable -or $listed.Count -ne 1 -or $listed[0].Size -ne 8192 -or
            $window.FindName('Notice').Visibility -ne 'Visible'){throw 'exFAT did not fall back to the correct ordinary ranking'}
        $report['ordinary_fallback']=$true
        $report['passed']=$true
        return
    }
    $recycle=$assembly.GetType('DiskDesk.RecycleShell').GetMethod('Send')
    [void]$recycle.Invoke($null,@($file.PSObject.BaseObject))
    $before=[DiskDesk.Bin]::List($root)
    $report['drive']=$root; $report['before_count']=$before.Count; $report['before_bytes']=$before.Bytes
    if($before.Count -ne 1 -or $before.Bytes -ne 8192 -or $before.Items.Count -ne 1 -or $before.Items[0].FullPath -ne $file){throw 'Unexpected bin content; refusing to empty'}
    Assert-IsolatedDrive
    $empty=[DiskDesk.Bin].GetMethod('EmptyChecked',[Reflection.BindingFlags]'Static,NonPublic')
    $identity=$before.GetType().GetField('VolumeId',[Reflection.BindingFlags]'Instance,NonPublic')
    $originalId=$identity.GetValue($before)
    $identity.SetValue($before,'replaced-volume')
    $refused=$false
    try{[void]$empty.Invoke($null,@($before))}
    catch{if($_.Exception.GetBaseException() -isnot [IO.IOException]){throw};$refused=$true}
    if(!$refused -or [DiskDesk.Bin]::List($root).Count -ne 1){throw 'Changed volume identity was not rejected'}
    $report['refuses_changed_identity']=$true
    Assert-IsolatedDrive
    $identity.SetValue($before,$originalId)
    [void]$empty.Invoke($null,@($before))
    $after=[DiskDesk.Bin]::List($root)
    $report['after_count']=$after.Count; $report['after_bytes']=$after.Bytes
    if($after.Count -ne 0 -or $after.Bytes -ne 0){throw 'Test bin did not empty'}
    $report['passed']=$true
} finally {
    if(Test-Path -LiteralPath $image){
        $state=Get-DiskImage -ImagePath $image
        if($state.Attached){Dismount-DiskImage -ImagePath $image | Out-Null}
        if((Get-DiskImage -ImagePath $image).Attached){throw 'Test image is still mounted'}
        [IO.File]::Delete($image)
    }
    if([IO.File]::Exists($commands)){[IO.File]::Delete($commands)}
    [IO.Directory]::Delete($directory,$false)
    $report['seconds']=[Math]::Round($clock.Elapsed.TotalSeconds,3)
    $report | ConvertTo-Json | Set-Content -Encoding UTF8 -LiteralPath $ReportPath
    $report | ConvertTo-Json
}

