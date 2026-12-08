param([string]$OutputDirectory = 'portable')

$ErrorActionPreference = 'Stop'
$timer = [Diagnostics.Stopwatch]::StartNew()
Set-Location -LiteralPath $PSScriptRoot
$framework = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$output = if ([IO.Path]::IsPathRooted($OutputDirectory)) { $OutputDirectory } else { Join-Path $PSScriptRoot $OutputDirectory }
New-Item -Path $output -ItemType Directory -Force | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead((Resolve-Path 'vendor\Everything-SDK.zip'))
try {
    $dll = Join-Path $output 'Everything64.dll'
    $entry = $archive.GetEntry('dll/Everything64.dll')
    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$dll,$true)
    if ((Get-FileHash -LiteralPath $dll).Hash -ne '81b5be18126acd2c2b913f8f4a821e476b18393cdd3debd03387c50afd8db88f') {
        throw 'Everything SDK checksum mismatch'
    }
    $reader = [IO.StreamReader]::new($archive.GetEntry('include/Everything.h').Open())
    try { $license = ($reader.ReadToEnd() -split '#ifndef',2)[0].Replace('//','').Trim() }
    finally { $reader.Dispose() }
    [IO.File]::WriteAllText((Join-Path $output 'Everything-SDK-LICENSE.txt'),$license)
} finally { $archive.Dispose() }
$refs = @('WindowsBase','PresentationCore','PresentationFramework') | ForEach-Object { "/r:$framework\WPF\$_.dll" }
$source = @(Get-ChildItem -LiteralPath src -Filter '*.cs' | ForEach-Object FullName)
$resources = @('Main.xaml','CachePreview.xaml','ActionDialog.xaml','Theme.xaml') | ForEach-Object { "/resource:src\$_,$_" }
$exe = Join-Path $output 'CDriveManager.exe'
& "$framework\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /r:System.Xaml.dll /r:Microsoft.CSharp.dll @refs @resources /win32manifest:src\app.manifest "/out:$exe" @source
if ($LASTEXITCODE -ne 0) { throw "Compiler exited $LASTEXITCODE" }
Copy-Item -LiteralPath src\App.config -Destination (Join-Path $output 'CDriveManager.exe.config') -Force
Copy-Item -LiteralPath vendor\folder-size\LICENSE -Destination (Join-Path $output 'folder-size-MIT.txt') -Force
"Build OK  $($timer.ElapsedMilliseconds) ms"

