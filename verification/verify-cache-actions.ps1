param([switch]$CheckAppData,
      [string]$Exe=(Join-Path $PSScriptRoot '..\portable\CDriveManager.exe'),
      [string]$ReportPath=(Join-Path $PSScriptRoot 'cache-action-checks.json'))
$ErrorActionPreference='Stop'
$binary=(Resolve-Path -LiteralPath $Exe).Path
$assembly=[Reflection.Assembly]::LoadFrom($binary)
$engine=$assembly.GetType('DiskDesk.CacheCleanup')
$policy=$assembly.GetType('DiskDesk.CleanupAdvice')
$actions=$assembly.GetType('DiskDesk.RankActions')
$rows=New-Object 'System.Collections.Generic.List[string]'
function Assert($name,$ok) { if(!$ok){throw "Failed: $name"}; $rows.Add($name) }
function Route($path,$folder=$true,$link=$false) {
    $entry=[Activator]::CreateInstance($assembly.GetType('DiskDesk.Entry'))
    $entry.FullPath=$path;$entry.Name=[IO.Path]::GetFileName($path);$entry.Folder=$folder;$entry.Link=$link
    $entry.Advice=$policy.GetMethod('For').Invoke($null,@($entry))
    return $actions.GetMethod('Resolve').Invoke($null,@($entry))
}
function Scan([string[]]$roots) {
    $argsList=New-Object 'object[]' 2
    $argsList[0]=$roots;$argsList[1]=[Threading.CancellationToken]::None
    return $engine.GetMethod('Scan').Invoke($null,$argsList)
}
function ApplySelection([DiskDesk.CacheFile[]]$items) {
    $arg=New-Object 'object[]' 1
    $arg[0]=$items
    return $engine.GetMethod('Commit').Invoke($null,$arg)
}
$timer=[Diagnostics.Stopwatch]::StartNew()
$temp=[DiskDesk.Clean]::TempRoot()
$roots=@($policy.GetMethod('DirectRoots',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,@($true)))
$rowRoots=@($policy.GetMethod('DirectRoots',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,@($false)))
Assert 'aggregate uses explicit roots without duplicates' ($roots -contains $temp -and @($roots | Select-Object -Unique).Count -eq $roots.Count)
$chromePath=Join-Path $env:LOCALAPPDATA 'Google\Chrome\User Data\Profile 2\Cache'
$edgePath=Join-Path $env:LOCALAPPDATA 'Microsoft\Edge'
$chrome=Route $chromePath;$edge=Route $edgePath
Assert 'Chrome targets matching profile settings' ($chrome.ToString() -eq 'Chrome' -and $actions.GetMethod('Target').Invoke($null,@($chrome.PSObject.BaseObject,$chromePath.PSObject.BaseObject)).Arguments -ceq '--profile-directory="Profile 2" chrome://settings/clearBrowserData')
Assert 'Edge targets Edge cache settings' ($edge.ToString() -eq 'Edge' -and $actions.GetMethod('Target').Invoke($null,@($edge.PSObject.BaseObject,$edgePath.PSObject.BaseObject)).Arguments -ceq 'edge://settings/clearBrowserData')
$dx=Join-Path $env:LOCALAPPDATA 'D3DSCache'
Assert 'Windows opens Storage settings' ($actions.GetMethod('Target').Invoke($null,@((Route $dx).PSObject.BaseObject,$dx.PSObject.BaseObject)).FileName -eq 'ms-settings:storagesense')
foreach($rel in 'pip','npm-cache','JianyingPro'){
    $path=Join-Path $env:LOCALAPPDATA $rel; $action=Route $path
    Assert ("instructions without launching a command: "+$rel) ($action.ToString() -eq 'Instructions' -and $null -eq $actions.GetMethod('Target').Invoke($null,@($action.PSObject.BaseObject,$path.PSObject.BaseObject)))
}
Assert 'no action on keep or junction' ((Route (Join-Path $env:APPDATA 'Codex')).ToString() -eq 'None' -and (Route $temp $true $true).ToString() -eq 'None')
Assert 'aggregate excludes managed and account paths' ($roots -notcontains $chromePath -and $roots -notcontains (Join-Path $env:APPDATA 'Codex\Local Storage'))
Assert 'only approved renderer cache roots join one-click' ($roots -contains (Join-Path $env:LOCALAPPDATA 'Doubao\User Data\Default\Cache') -and
    $roots -contains (Join-Path $env:APPDATA 'TDAppDesktop\Code Cache') -and $roots -notcontains (Join-Path $env:APPDATA 'TDAppDesktop\users'))
$unity=Join-Path $env:LOCALAPPDATA 'Unity\cache\packages'
Assert 'Unity redownload caches require a dedicated preview' ($roots -notcontains $unity -and $rowRoots -contains $unity -and (Route $unity).ToString() -eq 'Preview')
$qq=Join-Path $env:LOCALAPPDATA 'Tencent\QQBrowser\User Data\Default'
Assert 'QQ Browser cache uses software instructions; credentials stay protected' (
   (Route (Join-Path $qq 'Cache')).ToString() -eq 'Instructions' -and (Route (Join-Path $qq 'Login Data') $false).ToString() -eq 'None')
Assert 'green temp and renderer-cache rows offer preview' ((Route $temp).ToString() -eq 'Preview' -and (Route (Join-Path $env:APPDATA 'Code\GPUCache')).ToString() -eq 'Preview')

$id='CDriveAction-'+[Guid]::NewGuid().ToString('N');$fixture=Join-Path $temp $id
if(Test-Path -LiteralPath $fixture){throw 'Fixture collision'}
[void][IO.Directory]::CreateDirectory($fixture)
$names=@('selected.bin','unselected.bin','changed.bin','recent.bin','locked.bin','protected.bin','late.bin','hard.bin','link.bin')
function Sample($name){if($names -notcontains $name){throw 'Unexpected test file'};return Join-Path $fixture $name}
try {
    $data=New-Object byte[] 131072
    foreach($name in $names | Where-Object {$_ -notin 'late.bin','link.bin'}){
        $path=Sample $name
        [IO.File]::WriteAllBytes($path,$data)
        if($name -ne 'recent.bin'){[IO.File]::SetLastWriteTimeUtc($path,[datetime]::UtcNow.AddDays(-9))}
    }
    [IO.File]::SetAttributes((Sample 'protected.bin'),[IO.FileAttributes]::ReadOnly)
    New-Item -ItemType HardLink -Path (Sample 'link.bin') -Target (Sample 'hard.bin') | Out-Null
    $lock=[IO.File]::Open((Sample 'locked.bin'),'Open','Read','None')
    try {
        $preview=Scan ([string[]]@($temp))
        $mine=@($preview.Files | Where-Object {$_.FullPath.StartsWith($fixture+'\',[StringComparison]::OrdinalIgnoreCase)})
        Assert 'preview only eligible fixture files' ($mine.Count -eq 3 -and @($mine | Where-Object { [IO.Path]::GetFileName($_.FullPath) -notin 'selected.bin','unselected.bin','changed.bin' }).Count -eq 0)
        Assert 'allocated bytes measured per candidate' (($mine | Measure-Object Allocated -Sum).Sum -eq 3*131072)
        Assert 'preview does not modify files' (@(Get-ChildItem -LiteralPath $fixture -File).Count -eq 8)
        $denied=Scan ([string[]]@($fixture))
        Assert 'unlisted root cannot be scanned as green' ($denied.Files.Count -eq 0 -and $denied.Skipped.Count -eq 1)
        [IO.File]::WriteAllText((Sample 'late.bin'),'arrived after preview')
        [IO.File]::AppendAllText((Sample 'changed.bin'),'updated after preview')
        $chosen=[DiskDesk.CacheFile[]]@($mine | Where-Object { [IO.Path]::GetFileName($_.FullPath) -in 'selected.bin','changed.bin' })
        if($chosen.Count -ne 2){throw 'Unexpected commit targets'}
        $result=ApplySelection $chosen
        Assert 'only selected unchanged sample removed' ($result.Done.Count -eq 1 -and $result.Skipped.Count -eq 1 -and $result.Failed.Count -eq 0 -and ![IO.File]::Exists((Sample 'selected.bin')))
        Assert 'completed allocation matches actual successful selection' ($result.ProcessedAllocation -eq 131072)
        Assert 'new, modified, unselected and excluded samples retained' (@($names | Where-Object {$_ -ne 'selected.bin' -and ![IO.File]::Exists((Sample $_))}).Count -eq 0)
    } finally {$lock.Dispose()}
} finally {
    foreach($name in $names){
        $path=Sample $name
        if([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($path)) -ne $fixture){throw 'Unexpected fixture location'}
        if([IO.File]::Exists($path)){if($name -eq 'protected.bin'){[IO.File]::SetAttributes($path,[IO.FileAttributes]::Normal)};[IO.File]::Delete($path)}
    }
    [IO.Directory]::Delete($fixture,$false)
}
if($CheckAppData) {
    $cache=Join-Path $env:APPDATA 'TDAppDesktop\Cache'
    $chain=[DiskDesk.Clean].GetMethod('CheckChain',[Reflection.BindingFlags]'Static,NonPublic')
    [void]$chain.Invoke($null,@($cache.PSObject.BaseObject))
    $probe=Join-Path $cache ('DiskDesk-Cache-'+[Guid]::NewGuid().ToString('N'))
    if(Test-Path -LiteralPath $probe){throw 'AppData fixture collision'}
    try {
        [void][IO.Directory]::CreateDirectory($probe)
        $first=Join-Path $probe 'selected.bin';$other=Join-Path $probe 'unselected.bin';$busy=Join-Path $probe 'locked.bin'
        foreach($file in $first,$other,$busy){[IO.File]::WriteAllBytes($file,[byte[]]::new(8192))}
        $lock=[IO.File]::Open($busy,'Open','Read','None')
        try {
            $preview=Scan ([string[]]@($cache))
            $files=[DiskDesk.CacheFile[]]@($preview.Files | Where-Object { [DiskDesk.Clean]::Below($_.FullPath,$probe) })
            Assert 'AppData renderer preview includes test files but excludes the locked sample' (
                $files.Length -eq 2 -and $files.FullPath -contains $first -and $files.FullPath -contains $other)
            $groups=[DiskDesk.CacheGroup]::Create($files)
            Assert 'AppData renderer group tracks half selection and selected disk allocation' (
                $groups.Length -eq 1 -and $groups[0].Software -eq 'TDAppDesktop' -and $groups[0].SelectedCount -eq 2)
            $groups[0].SelectAll($false)
            ($files | Where-Object FullPath -eq $first).Selected=$true
            Assert 'group selection state follows the actual selected fixture' ($null -eq $groups[0].Checked -and $groups[0].SelectedCount -eq 1 -and
                $groups[0].SelectedBytes -gt 0 -and $groups[0].SelectedBytes -lt $groups[0].TotalBytes)
            $chosen=[DiskDesk.CacheFile[]]@($files | Where-Object Selected)
            if($chosen.Length -ne 1 -or $chosen[0].FullPath -ne $first){throw 'Unexpected AppData commit target'}
            $result=ApplySelection $chosen
            Assert 'AppData confirmed action removes only the selected sample' ($result.Done.Count -eq 1 -and
                ![IO.File]::Exists($first) -and [IO.File]::Exists($other) -and [IO.File]::Exists($busy))
        } finally {$lock.Dispose()}
    } finally {
        foreach($name in 'selected.bin','unselected.bin','locked.bin'){
            [IO.File]::Delete((Join-Path $probe $name))
        }
        if([IO.Directory]::Exists($probe)){[IO.Directory]::Delete($probe,$false)}
    }
}
[PSCustomObject]@{sha256=(Get-FileHash $binary).Hash;checks=$rows;seconds=[Math]::Round($timer.Elapsed.TotalSeconds,2)} |
    ConvertTo-Json -Depth 3 | Set-Content -Encoding utf8 -LiteralPath $ReportPath
"Verified $($rows.Count) checks"

