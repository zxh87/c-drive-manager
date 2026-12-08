# Run under Windows PowerShell -STA so the WPF Framework assemblies are available.
$ErrorActionPreference='Stop'
$clock=[Diagnostics.Stopwatch]::StartNew()
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$exe=(Resolve-Path (Join-Path $PSScriptRoot '..\portable\CDriveManager.exe')).Path
$asm=[Reflection.Assembly]::LoadFrom($exe)
$mapType=$asm.GetType('DiskDesk.SpaceMap')
$static=[Reflection.BindingFlags]'Static,NonPublic'
$instance=[Reflection.BindingFlags]'Instance,NonPublic'
$checks=New-Object 'System.Collections.Generic.List[string]'
function Check($name,$ok){
    if(!$ok){throw "Failed: $name"}
    $checks.Add($name)
    "PASS $name"
}
function Box($tile){return $tile.GetType().GetField('Bounds',$instance).GetValue($tile)}
$rows=[DiskDesk.Entry[]]@(1..52 | ForEach-Object {
    $row=[DiskDesk.Entry]::new()
    $row.Name="Folder-$_";$row.FullPath="C:\Folder-$_";$row.Folder=$true;$row.Size=[long]($_*64)
    $row
})
$metric=[DiskDesk.Entry]::new()
$metric.Name='Unknown'
$fullRows=[DiskDesk.Entry[]]@($rows+@($metric))
$make=$mapType.GetMethod('Tiles',$static)
$params=New-Object object[] 1
$params[0]=$fullRows
$tiles=$make.Invoke($null,$params)
Check 'top 40 entries plus remaining bucket include all the known bytes' (
    $tiles.Count -eq 41 -and (($tiles | ForEach-Object { $_.GetType().GetField('Bytes',$instance).GetValue($_) } | Measure-Object -Sum).Sum -eq
    ($rows | Measure-Object Size -Sum).Sum))
$layout=$mapType.GetMethod('Layout',$static)
foreach($size in @(@(728,412),@(204,349))){
    $layout.Invoke($null,@($tiles.PSObject.BaseObject,[double]$size[0],[double]$size[1]))
    $rects=@($tiles | ForEach-Object { Box $_ })
    $knownBytes=($rows | Measure-Object Size -Sum).Sum
    $area=0.0;$overlap=$false
    for($i=0;$i -lt $rects.Count;$i++){
        $r=$rects[$i];$area+=$r.Width*$r.Height
        $bytes=$tiles[$i].GetType().GetField('Bytes',$instance).GetValue($tiles[$i])
        $expected=[double]$bytes/$knownBytes*$size[0]*$size[1]
        if([Math]::Abs($expected-($r.Width*$r.Height)) -gt 0.01){throw 'Tile area does not match its size'}
        if($r.IsEmpty -or $r.X -lt 0 -or $r.Y -lt 0 -or $r.Right -gt ($size[0]+0.0001) -or $r.Bottom -gt ($size[1]+0.0001)){throw 'Tile outside map'}
        for($j=$i+1;$j -lt $rects.Count;$j++){
            $intersection=[Windows.Rect]::Intersect($r,$rects[$j])
            if(!$intersection.IsEmpty -and $intersection.Width*$intersection.Height -gt 0.0001){$overlap=$true}
        }
    }
    Check ("area proportions stay within the map at "+$size[0]+"x"+$size[1]) (
        !$overlap -and [Math]::Abs($area-($size[0]*$size[1])) -lt 0.01)
}
$xaml= $asm.GetManifestResourceStream('Main.xaml')
try{$window=[Windows.Markup.XamlReader]::Load($xaml)}finally{$xaml.Dispose()}
$mode=$window.FindName('RankMode')
Check 'compiled native window contains all four ranking modes' ($mode.Items.Count -eq 4)
$mapCanvas=$window.FindName('MapCanvas')
$summary=$window.FindName('MapSummary')
$empty=$window.FindName('MapEmpty')
$script:activated=$null
[Action[DiskDesk.Entry]]$select={param($row) $script:activated=$row}
$map=[Activator]::CreateInstance($mapType,@($mapCanvas,$summary,$empty,$select))
$mapCanvas.Measure([Windows.Size]::new(728,412))
$mapCanvas.Arrange([Windows.Rect]::new(0,0,728,412))
$mapType.GetMethod('Show',$instance).Invoke($map,@($fullRows,[uint32]155,$false))
$tileButton=$mapCanvas.Children | Where-Object ToolTip -Like 'C:\Folder-52 *' | Select-Object -First 1
if($null -eq $tileButton){throw 'Largest tile is missing'}
$tileButton.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent,$tileButton))
Check 'native WPF tile activates its matching directory' ($script:activated.FullPath -eq 'C:\Folder-52' -and $summary.Text.Contains('53 / 155'))
$mapType.GetMethod('Show',$instance).Invoke($map,@([DiskDesk.Entry[]]@(),[uint32]0,$true))
Check 'previous tiles clear when a directory is loading' ($mapCanvas.Children.Count -eq 0 -and $empty.Visibility -eq 'Visible')
[PSCustomObject]@{exe_sha256=(Get-FileHash $exe).Hash;checks=$checks;seconds=[Math]::Round($clock.Elapsed.TotalSeconds,3)} |
    ConvertTo-Json -Depth 3 | Set-Content -Encoding UTF8 (Join-Path $PSScriptRoot 'space-map-checks.json')
