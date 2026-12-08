param(
    [switch]$CheckWorker,
    [string]$Binary=(Join-Path $PSScriptRoot '..\portable\CDriveManager.exe'),
    [string]$DriveRoot=([IO.Path]::GetPathRoot([Environment]::SystemDirectory)),
    [string]$FixtureBase,
    [string]$Report=(Join-Path $PSScriptRoot 'ntfs-checks.json')
)
$ErrorActionPreference='Stop'
$clock=[Diagnostics.Stopwatch]::StartNew()
$exe=(Resolve-Path -LiteralPath $Binary).Path
$assembly=[Reflection.Assembly]::LoadFrom($exe)
$scanType=$assembly.GetType('DiskDesk.NtfsScan')
$workerType=$assembly.GetType('DiskDesk.NtfsWorker')
$viewType=$assembly.GetType('DiskDesk.OrdinaryScan')
$static=[Reflection.BindingFlags]'Static,NonPublic'
$instance=[Reflection.BindingFlags]'Instance,NonPublic'
$token=[Threading.CancellationToken]::None
$checks=New-Object 'System.Collections.Generic.List[string]'
function Check($name,$ok) {
    if (!$ok) {throw "Failed: $name"}
    $checks.Add($name)
    "PASS $name"
}
function Field($item,$name) {
    return ,($item.GetType().GetField($name,$instance).GetValue($item))
}
function View($tables) {
    return $viewType.GetMethod('FromNtfs',$static).Invoke($null,@($DriveRoot,$tables.PSObject.BaseObject,$token))
}
function Rows($view,[string]$path) {
    return $viewType.GetMethod('List',$instance).Invoke($view,@($path.PSObject.BaseObject,$token))
}
function WithWorker([int]$expectedParent,[scriptblock]$checkWorker) {
    $nonce=[Guid]::NewGuid().ToString('N')
    $pipe=[IO.Pipes.NamedPipeServerStream]::new("CDriveManager.Ntfs.$nonce",'InOut',1,'Byte','Asynchronous')
    $child=$null
    try {
        $wait=$pipe.WaitForConnectionAsync()
        $child=Start-Process -FilePath $exe -ArgumentList @('--ntfs-worker',$nonce,$expectedParent,$DriveRoot.Substring(0,1)) -PassThru -WindowStyle Hidden
        if(!$wait.Wait(6000)){throw 'NTFS worker did not connect'}
        & $checkWorker $child $pipe
    } finally {
        $pipe.Dispose()
        if($null -ne $child){
            [void]$child.WaitForExit(3000)
            $child.Dispose()
        }
    }
}
$id='DiskDesk-Ntfs-'+[Guid]::NewGuid().ToString('N')
if($DriveRoot -cnotmatch '^[A-Z]:\\$'){throw 'Specify a single drive root'}
if(!$FixtureBase){$FixtureBase=[DiskDesk.Clean]::TempRoot()}
$base=(Resolve-Path -LiteralPath $FixtureBase).Path
[void][DiskDesk.Clean].GetMethod('CheckChain',$static).Invoke($null,@($base.PSObject.BaseObject))
$root=Join-Path $base $id
if (![DiskDesk.Clean]::Below($root,$DriveRoot) -or (Test-Path -LiteralPath $root)) {throw 'Unsafe fixture root'}
$small=Join-Path $root 'Small'
$large=Join-Path $root 'Large'
$blocked=Join-Path $root 'Blocked'
$deep=Join-Path $large ('a'*85)
$deepest=Join-Path $deep ('b'*85)
$target=Join-Path $root 'Target'
$junction=Join-Path $large 'Junction'
$folders=@($root,$small,$large,$blocked,$deep,$deepest,$target)
$samples=@{
    (Join-Path $small 'small.bin')=123
    (Join-Path $small 'master.bin')=321
    (Join-Path $deepest ('c'*85+'.bin'))=45678
    (Join-Path $blocked 'blocked.bin')=97
    (Join-Path $target 'target.bin')=54321
}
$alias=Join-Path $large 'hardlink.bin'
$originalAcl=$null
try {
    foreach($dir in $folders) {[void][IO.Directory]::CreateDirectory($dir)}
    foreach($sample in $samples.GetEnumerator()) {[IO.File]::WriteAllBytes($sample.Key,[byte[]]::new($sample.Value))}
    New-Item -ItemType HardLink -Path $alias -Target (Join-Path $small 'master.bin') | Out-Null
    New-Item -ItemType Junction -Path $junction -Target $target | Out-Null
    [void](Get-Item -LiteralPath $junction)
    $originalAcl=Get-Acl -LiteralPath $blocked
    $restricted=Get-Acl -LiteralPath $blocked
    $sid=[Security.Principal.WindowsIdentity]::GetCurrent().User
    $rule=[Security.AccessControl.FileSystemAccessRule]::new($sid,'ListDirectory','Deny')
    $restricted.AddAccessRule($rule)
    Set-Acl -LiteralPath $blocked -AclObject $restricted
    $t=[Diagnostics.Stopwatch]::StartNew()
    $scan=$scanType.GetMethod('Read',$static).Invoke($null,@($DriveRoot,$token,$null))
    $scanSeconds=$t.Elapsed.TotalSeconds
    $mftView=View $scan
    $rows=@(Rows $mftView $root)
    Check 'MFT ranks known sizes through a long path and counts each hard-link name' (($rows.Name -join ',') -eq 'Target,Large,Small,Blocked' -and
        ($rows.Size -join ',') -eq '54321,45999,444,97' -and @($samples.Keys | Where-Object Length -gt 260).Count -eq 1)
    $children=@(Rows $mftView $large)
    $link=$children | Where-Object Name -eq 'Junction'
    Check 'junction is listed without including target twice' ($link.Link -and $null -eq $link.Size)
    $plain=$viewType.GetMethod('Build',$static).Invoke($null,@($root.PSObject.BaseObject,$token,$null))
    $plainRows=@(Rows $plain $root)
    $notRead=$plainRows | Where-Object Name -eq 'Blocked'
    Check 'ordinary scanner reports unreadable directory as unknown' ($notRead.Partial -and $null -eq $notRead.Size)
    Check 'readable ordinary totals agree with MFT' (($plainRows.Size -join ',') -eq '54321,45999,444,')

    $serialize=[IO.MemoryStream]::new()
    try {
        $writer=[IO.BinaryWriter]::new($serialize)
        $workerType.GetMethod('WriteTotals',$static).Invoke($null,@($writer,$scan.PSObject.BaseObject,$token))
        $writer.Flush();$serialize.Position=0
        $reader=[IO.BinaryReader]::new($serialize)
        $roundtrip=$workerType.GetMethod('ReadTotals',$static).Invoke($null,@($reader,$token))
        Check 'worker protocol preserves folder sizes' ((@(Rows (View $roundtrip) $root).Size -join ',') -eq ($rows.Size -join ','))
    } finally {$serialize.Dispose()}
    if($CheckWorker){
        WithWorker $PID {
            param($child,$pipe)
            $reader=[IO.BinaryReader]::new([IO.BufferedStream]::new($pipe,65536))
            while(($header=$reader.ReadByte()) -eq 1){[void]$reader.ReadString()}
            if($header -eq 2){throw $reader.ReadString()}
            if($header -ne 3){throw "Invalid worker header $header"}
            $roundtrip=$workerType.GetMethod('ReadTotals',$static).Invoke($null,@($reader,$token))
            Check 'separate elevated worker yields correct live folder totals' ((@(Rows (View $roundtrip) $root).Size -join ',') -eq ($rows.Size -join ','))
            Check 'worker exits after returning the snapshot' ($child.WaitForExit(3000) -and $child.ExitCode -eq 0)
        }
        WithWorker $PID {
            param($child,$pipe)
            $reader=[IO.BinaryReader]::new([IO.BufferedStream]::new($pipe,65536))
            $header=$reader.ReadByte()
            if($header -eq 2){throw $reader.ReadString()}
            if($header -notin 1,3){throw "Invalid worker header $header"}
            $reader.Dispose()
            Check 'closing the pipe during the scan or response stops the worker' ($child.WaitForExit(3000) -and $child.ExitCode -eq 1)
        }
        WithWorker 0 {
            param($child,$pipe)
            Check 'worker refuses a pipe with the wrong requesting PID' ($child.WaitForExit(3000) -and $child.ExitCode -eq 2)
        }
    }
    $cancel=[Threading.CancellationTokenSource]::new()
    $cancel.Cancel()
    try { [void]$scanType.GetMethod('Read',$static).Invoke($null,@($DriveRoot,$cancel.Token,$null)); throw 'Scan should cancel' }
    catch {Check 'cancelled scan stops before reading the volume' ($_.Exception.GetBaseException() -is [OperationCanceledException])}
    finally {$cancel.Dispose()}
    [PSCustomObject]@{exe_sha256=(Get-FileHash $exe).Hash;drive=$DriveRoot;checks=$checks;seconds=[math]::Round($clock.Elapsed.TotalSeconds,3)
        ;core_seconds=[math]::Round($scanSeconds,3);files=(Field $scan 'Files');directories=(Field $scan 'Folders').Count
        ;incomplete=(Field $scan 'Incomplete')} | ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 -LiteralPath $Report
} finally {
    if($null -ne $originalAcl) {Set-Acl -LiteralPath $blocked -AclObject $originalAcl}
    if(Test-Path -LiteralPath $junction){[IO.Directory]::Delete($junction,$false)}
    foreach($path in @($samples.Keys)+@($alias)) {[IO.File]::Delete($path)}
    [array]::Reverse($folders)
    foreach($path in $folders) {if([IO.Directory]::Exists($path)){[IO.Directory]::Delete($path,$false)}}
}
