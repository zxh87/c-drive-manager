# Run with 64-bit Windows PowerShell -STA.
param([string]$Exe=(Join-Path $PSScriptRoot '..\portable\CDriveManager.exe'),
      [string]$ReportPath=(Join-Path $PSScriptRoot 'file-checks.json'))
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$clock = [Diagnostics.Stopwatch]::StartNew()
$binary = (Resolve-Path -LiteralPath $Exe).Path
$portable = Split-Path $binary
$env:PATH = "$portable;$env:PATH"
[void][Reflection.Assembly]::LoadFrom($binary)
$token = 'CDriveTest-' + [Guid]::NewGuid().ToString('N')
$temp = Join-Path ([DiskDesk.Clean]::TempRoot()) $token
$personal = Join-Path ([DiskDesk.Clean]::Personal | Select-Object -First 1) $token
$checks = [ordered]@{}
$report = [ordered]@{started=[DateTimeOffset]::Now.ToString('o'); exe_sha256=(Get-FileHash $binary).Hash; test_id=$token; temp_path=$temp; personal_path=$personal; checks=$checks}
function Check($label, $ok) {
    $checks[$label] = [bool]$ok
    if (!$ok) { throw "Check failed: $label" }
    "PASS $label"
}
function WriteSample($root,$name,$size) {
    $path = Join-Path $root $name
    $bytes = New-Object byte[] $size
    [Random]::new($size).NextBytes($bytes)
    $stream = [IO.File]::Open($path,'CreateNew','Write','None')
    try { $stream.Write($bytes,0,$size) } finally { $stream.Dispose() }
    return $path
}
function FindRecycledSample($folder, $sampleName, $parent) {
    foreach ($item in $folder.Items()) {
        if ($item.ExtendedProperty('System.Recycle.DeletedFrom') -eq $parent -and
            ($item.Name -eq $sampleName -or $item.ExtendedProperty('System.FileName') -eq $sampleName -or
             $item.Name -eq [IO.Path]::GetFileNameWithoutExtension($sampleName))) { return $item }
    }
}
$made = New-Object 'System.Collections.Generic.List[string]'
try {
    foreach ($root in @($temp,$personal)) {
        if ([IO.Directory]::Exists($root) -or [IO.Path]::GetFileName($root) -ne $token) { throw "Invalid fixture root" }
        [void][IO.Directory]::CreateDirectory($root)
    }
    $small = Join-Path $personal 'subfolder'
    [void][IO.Directory]::CreateDirectory($small)
    $sampleName = 'restore-test.bin'
    $toRecycle = WriteSample $personal $sampleName 8192
    $made.Add($toRecycle)
    $expected = (Get-FileHash $toRecycle).Hash
    $report['original_sha256'] = $expected
    $made.Add((WriteSample $small 'nested.bin' 4096))
    foreach ($n in 1..204) { $made.Add((WriteSample $personal ('size-{0:D3}.dat' -f $n) $n)) }

    $cancel = [Threading.CancellationToken]::None
    $old = WriteSample $temp 'old.tmp' 123
    $locked = WriteSample $temp 'locked.tmp' 456
    $changed = WriteSample $temp 'changed.tmp' 340
    $fresh = WriteSample $temp 'recent.tmp' 87
    foreach($path in @($old,$locked,$changed,$fresh)) { $made.Add($path) }
    foreach($path in @($old,$locked,$changed)) { [IO.File]::SetLastWriteTimeUtc($path,[DateTime]::UtcNow.AddDays(-9)) }
    $preview = [DiskDesk.Clean]::AnalyzeTemp($temp,$cancel)
    Check 'temp_preview_count_and_size' ($preview.Items.Count -eq 4 -and ($preview.Items | Measure-Object Size -Sum).Sum -eq 1006)
    Check 'temp_age_selection' (@($preview.Items | Where-Object Selected).Count -eq 3 -and !($preview.Items | Where-Object FullPath -eq $fresh).Selected)
    Check 'preview_is_read_only' (!(($old,$locked,$changed,$fresh) | Where-Object { !(Test-Path -LiteralPath $_) }))
    $recentHash=(Get-FileHash $fresh).Hash
    [IO.File]::AppendAllText($changed,'updated')
    $lock=[IO.File]::Open($locked,'Open','ReadWrite','None')
    try {
        foreach($item in $preview.Items | Where-Object Selected) {
            if($item.FullPath -eq $old) { [DiskDesk.Clean]::DeleteTemp($item); continue }
            $caught=$false
            try { [DiskDesk.Clean]::DeleteTemp($item) } catch { $caught=$true }
            Check ('skipped_' + [IO.Path]::GetFileName($item.FullPath)) ($caught -and [IO.File]::Exists($item.FullPath))
        }
    } finally { $lock.Dispose() }
    Check 'old_deleted_recent_intact' (![IO.File]::Exists($old) -and (Get-FileHash $fresh).Hash -eq $recentHash)

    $slot = Join-Path $temp 'identity.tmp'
    $incoming = Join-Path $temp 'incoming.tmp'
    $saved = Join-Path $temp 'original.tmp'
    foreach($path in @($slot,$incoming,$saved)){ $made.Add($path) }
    [IO.File]::WriteAllText($slot,'AAAAAAAA')
    [IO.File]::WriteAllText($incoming,'BBBBBBBB')
    $stamp=[DateTime]::UtcNow.Date.AddDays(-9)
    foreach($path in @($slot,$incoming)){
        [IO.File]::SetCreationTimeUtc($path,$stamp)
        [IO.File]::SetLastWriteTimeUtc($path,$stamp)
    }
    $receipt=[DiskDesk.Clean]::AnalyzeTemp($temp,$cancel).Items | Where-Object FullPath -eq $slot
    if(!$receipt -or !$receipt.Selected){throw 'Expected a selected identity-test receipt'}
    $originalHash=(Get-FileHash -LiteralPath $slot).Hash
    $replacementHash=(Get-FileHash -LiteralPath $incoming).Hash
    [IO.File]::Move($slot,$saved)
    [IO.File]::Move($incoming,$slot)
    Check 'replacement_matches_preview_size_creation_and_mtime' (
        $originalHash -ne $replacementHash -and (Get-Item -LiteralPath $slot).Length -eq $receipt.Size -and
        [IO.File]::GetLastWriteTimeUtc($slot) -eq $receipt.Modified -and [IO.File]::GetCreationTimeUtc($slot) -eq $stamp)
    $refused=$false
    try{[DiskDesk.Clean]::DeleteTemp($receipt)}
    catch{if($_.Exception.GetBaseException() -isnot [IO.IOException]){throw};$refused=$true}
    Check 'same_metadata_replacement_preserved_by_identity_check' (
        $refused -and [IO.File]::Exists($slot) -and (Get-FileHash -LiteralPath $slot).Hash -eq $replacementHash -and
        (Get-FileHash -LiteralPath $saved).Hash -eq $originalHash)

    $deadline=[DateTime]::UtcNow.AddSeconds(40)
    do {
        $first=[DiskDesk.Index]::Read($personal,0,0)
        if($first.Total -eq 206 -and $first.Rows.Count -eq 200 -and $first.Rows[1].Size -eq 4096) { break }
        Start-Sleep -Milliseconds 300
    } while([DateTime]::UtcNow -lt $deadline)
    $folderCount=@($first.Rows | Where-Object Folder).Count
    $next=[DiskDesk.Index]::Read($personal,($first.Rows.Count-$folderCount),$folderCount)
    $rows=@($first.Rows)+@($next.Rows)
    Check 'mixed_ranking_and_paging' ($first.Total -eq 206 -and $rows.Count -eq 206 -and
        @($rows | Select-Object -ExpandProperty Name -Unique).Count -eq 206 -and
        $rows[0].Size -eq 8192 -and $rows[1].Folder -and $rows[1].Size -eq 4096)
    Check 'size_order_all_pages' ((@($rows.Size) -join ',') -eq (@($rows.Size | Sort-Object -Descending) -join ','))
    [DiskDesk.Clean]::Recycle($toRecycle)
    Check 'personal_file_removed_from_original_path' (![IO.File]::Exists($toRecycle))
    $bin=[DiskDesk.Bin]::List('C:\')
    $found=@($bin.Items | Where-Object FullPath -eq $toRecycle)
    Check 'manager_recycle_details_match' ($found.Count -eq 1 -and $found[0].Size -eq 8192)
    $shell=New-Object -ComObject Shell.Application
    $folder=$shell.NameSpace(10)
    $recycled=FindRecycledSample $folder $sampleName $personal
    Check 'unique_test_item_in_windows_bin' ($null -ne $recycled -and (Get-FileHash -LiteralPath $recycled.Path).Hash -eq $expected)
    $recycled.InvokeVerb('undelete')
    $deadline=[DateTime]::UtcNow.AddSeconds(12)
    while(![IO.File]::Exists($toRecycle) -and [DateTime]::UtcNow -lt $deadline) {Start-Sleep -Milliseconds 100}
    $report['restored_sha256']=(Get-FileHash -LiteralPath $toRecycle).Hash
    Check 'restored_at_original_path_and_hash' ($report['restored_sha256'] -eq $expected)
    Check 'removed_from_bin_after_restore' ($null -eq (FindRecycledSample $folder $sampleName $personal))
} catch {
    $report['error']=$_.Exception.ToString()
    throw
} finally {
    foreach($path in $made) {
        $resolved=[IO.Path]::GetFullPath($path)
        if(([DiskDesk.Clean]::Below($resolved,$temp) -or [DiskDesk.Clean]::Below($resolved,$personal)) -and [IO.File]::Exists($resolved)) { [IO.File]::Delete($resolved) }
    }
    foreach($root in @((Join-Path $personal 'subfolder'),$personal,$temp)) {
        if([IO.Directory]::Exists($root) -and @([IO.Directory]::EnumerateFileSystemEntries($root)).Count -eq 0) { [IO.Directory]::Delete($root,$false) }
    }
    $report['seconds']=[Math]::Round($clock.Elapsed.TotalSeconds,3)
    $report | ConvertTo-Json -Depth 5 | Set-Content -Encoding UTF8 -LiteralPath $ReportPath
}

