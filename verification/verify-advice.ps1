param([string]$Binary=(Join-Path $PSScriptRoot '..\portable\CDriveManager.exe'),
      [string]$ReportPath=(Join-Path $PSScriptRoot 'advice-checks.json'))
$ErrorActionPreference='Stop'
$exe=(Resolve-Path -LiteralPath $Binary).Path
$assembly=[Reflection.Assembly]::LoadFrom($exe)
$help=$assembly.GetType('DiskDesk.EntryHelp')
$adviceType=$assembly.GetType('DiskDesk.CleanupAdvice')
$appData=Join-Path $env:USERPROFILE 'AppData'
$cases=@(
    @('Local\pip','软件内清'), @('Local\pip\cache','软件内清'), @('Local\npm-cache','软件内清'),
    @('Local\OpenAI','建议保留'), @('Local\JianyingPro','软件内清'), @('Local\JianyingPro\User Data\Projects','建议保留'),
    @('Local\Google','软件内清'), @('Local\Google\Chrome\User Data\Default\Cache','软件内清'),
    @('Local\Google\Chrome\User Data\Profile 2\Cache\Cache_Data\data_0','软件内清','file'),
    @('Local\Google\Chrome\User Data\Profile 2\Login Data','建议保留','file'),
    @('Local\Google\Chrome\User Data\Default\Bookmarks','建议保留','file'),
    @('Roaming\Codex','建议保留'), @('Roaming\Codex\Cache','可直接清'), @('Roaming\Codex\Code Cache','可直接清'),
    @('Roaming\Codex\Local Storage','建议保留'), @('Roaming\Code\User\workspaceStorage','建议保留'),
    @('Roaming\Code\Backups','建议保留'), @('LocalLow\SogouPY','建议保留'), @('Roaming\kingsoft','建议保留'),
    @('Roaming\QQ','软件内清'), @('Roaming\npm','建议保留'), @('Local\Temp','可直接清'),
    @('Local\Temp\fresh.tmp','需确认','file'), @('Local\Project\Cache','需确认'),
    @('Roaming\Code\CacheBackup','需确认'), @('Roaming\Codex\GPUCache','建议保留','link'),
    @('Roaming\Codex\Cache','需确认','file'), @('Local\NVIDIA\DXCache','软件内清'),
    @('C:\Windows\System32','建议保留'), @('C:\Users\Default','建议保留'), @('C:\pagefile.sys','建议保留','file'),
    @('C:\Example\pip\cache','需确认'), @('C:\Example\mystery.tmp','需确认','file'),
    @('Local\Unity\cache','建议保留'), @('Local\Unity\cache\packages','可直接清'),
    @('Local\Unity\cache\npm','可直接清'), @('Local\Unity\licenses','建议保留'),
    @('Local\Doubao\User Data\Default\Cache','可直接清'), @('Local\Doubao\User Data\Default\IndexedDB','建议保留'),
    @('Roaming\TDAppDesktop\GPUCache','可直接清'), @('Roaming\TDAppDesktop\users','建议保留'),
    @('Roaming\Codex\web','建议保留'),
    @('Local\Tencent\QQBrowser\User Data\Default\Cache','软件内清'),
    @('Local\Tencent\QQBrowser\User Data\Default\Login Data','建议保留','file')
)
$results=foreach($case in $cases) {
    $e=[Activator]::CreateInstance($assembly.GetType('DiskDesk.Entry'))
    $path=$case[0]
    if(![IO.Path]::IsPathRooted($path)){$path=Join-Path $appData $path}
    $e.FullPath=$path; $e.Name=[IO.Path]::GetFileName($path)
    $e.Link=$case[2] -eq 'link'; $e.Folder=$case[2] -ne 'file'
    $e.Advice=$adviceType.GetMethod('For').Invoke($null,@($e))
    $e.Description=$help.GetMethod('Describe').Invoke($null,@($e))
    $prompt=$help.GetMethod('Prompt').Invoke($null,@($e))
    if($e.Advice.Label -ne $case[1] -or !$e.Advice.Detail -or !$prompt.Contains($e.Advice.Detail) -or !$prompt.Contains($case[1])){
        throw "Advice mismatch: $path [$($e.Advice.Label)]"
    }
    [PSCustomObject]@{path=$path;kind=$e.Kind;label=$e.Advice.Label}
}
[PSCustomObject]@{sha256=(Get-FileHash $exe).Hash;results=$results} | ConvertTo-Json -Depth 4 | Set-Content -Encoding utf8 -LiteralPath $ReportPath
"Passed $($results.Count) cleanup advice and prompt checks"
