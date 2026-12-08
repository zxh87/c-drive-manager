# Run in 64-bit Windows PowerShell -STA. This measures WPF visuals in memory.
param(
    [Parameter(Mandatory=$true)][string]$Binary,
    [Parameter(Mandatory=$true)][string]$Output
)
$ErrorActionPreference='Stop'
$clock=[Diagnostics.Stopwatch]::StartNew()
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$binary=(Resolve-Path -LiteralPath $Binary).Path
$assembly=[Reflection.Assembly]::LoadFrom($binary)
$reader=$assembly.GetType('DiskDesk.UiTheme').GetMethod('ReadWindow',[Reflection.BindingFlags]'Static,NonPublic')
$window=$reader.Invoke($null,@('Main.xaml'))
$style=$window.FindResource([Windows.Controls.ProgressBar])
$dispatcher=[Windows.Threading.Dispatcher]::CurrentDispatcher
$checks=[Collections.Generic.List[object]]::new()

function Pump {
    $frame=[Windows.Threading.DispatcherFrame]::new()
    [void]$dispatcher.BeginInvoke([Windows.Threading.DispatcherPriority]::ApplicationIdle,[Action]{$frame.Continue=$false})
    [Windows.Threading.Dispatcher]::PushFrame($frame)
}

function Check-Bar([string]$name,[double]$width,[double]$height,[double]$value,[Windows.Style]$meterStyle,$sample) {
    $bar=[Windows.Controls.ProgressBar]::new()
    $bar.Style=$meterStyle
    $bar.Height=$height
    $bar.Value=$value
    [void]$bar.ApplyTemplate()
    $bar.Measure([Windows.Size]::new($width,$height))
    $bar.Arrange([Windows.Rect]::new(0,0,$width,$height))
    Pump
    $bar.UpdateLayout()
    Pump
    $track=$bar.Template.FindName('TrackPill',$bar)
    $fill=$bar.Template.FindName('PART_Indicator',$bar)
    $expectedWidth=$track.ActualWidth*$value/100
    $expectedFillRadius=[Math]::Min($fill.ActualWidth,$height)/2
    if($track.ActualHeight -ne $height -or $track.CornerRadius.TopLeft -ne $height/2 -or
       [Math]::Abs($fill.ActualWidth-$expectedWidth) -gt 0.5 -or
       [Math]::Abs($fill.CornerRadius.TopLeft-$expectedFillRadius) -gt 0.001 -or
       ($value -eq 0 -and $fill.ActualWidth -ne 0)){
        throw ('Progress shape failed: {0}, {1}% ({2}x{3}, fill {4}, radii {5}/{6})' -f $name,$value,$track.ActualWidth,$height,$fill.ActualWidth,$track.CornerRadius.TopLeft,$fill.CornerRadius.TopLeft)
    }
    $brush=$fill.Background
    if($brush -isnot [Windows.Media.LinearGradientBrush] -or $brush.GradientStops.Count -ne 2 -or
       [string]$brush.GradientStops[0].Color -ne $sample.Start -or [string]$brush.GradientStops[1].Color -ne $sample.End -or
       $brush.StartPoint.X -ne 0 -or $brush.EndPoint.X -ne 1 -or [string]$track.Background.Color -ne '#FFE1E9F4'){
        throw "Progress colors failed: $name, $value%"
    }
    $checks.Add([ordered]@{bar=$name;percent=$value;height=$height;fill_width=$fill.ActualWidth;track_radius=$track.CornerRadius.TopLeft;fill_radius=$fill.CornerRadius.TopLeft;start_color=$sample.Start;end_color=$sample.End})
    "PASS $name $value%"
}

$capacity=$window.FindName('DriveBar')
$sidebar=$window.FindName('SidebarDriveBar')
$badge=$window.FindName('UsageBadge')
$badgeText=$window.FindName('UsagePercent')
$rankCell=$window.FindName('Rows').Columns[4].CellTemplate.LoadContent()
$rankHeight=($rankCell.Children | Where-Object {$_ -is [Windows.Controls.ProgressBar]}).Height
$body=$window.Content
$body.Measure([Windows.Size]::new(1380,884))
$body.Arrange([Windows.Rect]::new(0,0,1380,884))
$samples=@(
    @{Value=0; Start='#FF2C69DC'; End='#FF3C90ED'; Label='0%'; Tint='#FFE5F4FB'; Text='#FF1C678D'}
    @{Value=35; Start='#FF2C69DC'; End='#FF3096E4'; Label='35%'; Tint='#FFE5F4FB'; Text='#FF1C678D'}
    @{Value=73.6; Start='#FF2C69DC'; End='#FF11A6CE'; Label='73.6%'; Tint='#FFE5F4FB'; Text='#FF1C678D'}
    @{Value=79.99; Start='#FF2C69DC'; End='#FF0CA9CA'; Label='79.9%'; Tint='#FFE5F4FB'; Text='#FF1C678D'}
    @{Value=80; Start='#FFE4690D'; End='#FFF7AE22'; Label='80%'; Tint='#FFFFF2E2'; Text='#FFA75014'}
    @{Value=86; Start='#FFE4690D'; End='#FFF7AE22'; Label='86%'; Tint='#FFFFF2E2'; Text='#FFA75014'}
    @{Value=89.99; Start='#FFE4690D'; End='#FFF7AE22'; Label='89.9%'; Tint='#FFFFF2E2'; Text='#FFA75014'}
    @{Value=90; Start='#FFB92751'; End='#FFF25364'; Label='90%'; Tint='#FFFCE9EF'; Text='#FFA4294A'}
    @{Value=94; Start='#FFB92751'; End='#FFF25364'; Label='94%'; Tint='#FFFCE9EF'; Text='#FFA4294A'}
    @{Value=100; Start='#FFB92751'; End='#FFF25364'; Label='100%'; Tint='#FFFCE9EF'; Text='#FFA4294A'}
)
foreach($sample in $samples) {
    Check-Bar 'capacity' 1054 $capacity.Height $sample.Value $capacity.Style $sample
    Check-Bar 'sidebar' 162 $sidebar.Height $sample.Value $sidebar.Style $sample
    $capacity.Value=$sample.Value
    Pump
    if($badgeText.Text -ne $sample.Label -or [string]$badge.Background.Color -ne $sample.Tint -or
       [string]$badgeText.Foreground.Color -ne $sample.Text){
        throw "Capacity badge failed: $($sample.Value)%"
    }
}
"PASS usage badge matches all ten capacity values and their color bands"
$directory=@{Start='#FF3D74CB'; End='#FF13A9BD'}
foreach($value in 0,2.7,7.7,41.8,80,90,100) {
    Check-Bar 'directory share' 57 $rankHeight $value $style $directory
}
[void][IO.Directory]::CreateDirectory($Output)
[ordered]@{sha256=(Get-FileHash -LiteralPath $binary).Hash;seconds=[Math]::Round($clock.Elapsed.TotalSeconds,3);cases=$checks;badge_cases=$samples.Count} |
    ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $Output 'progress-checks.json')
