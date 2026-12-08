# Run in Windows PowerShell -STA. This exercises WPF controls without showing a window.
param([ValidateSet('NTFS','Ordinary')][string]$Expected,[switch]$CheckSpaceNavigation,[switch]$CheckModes)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$binary=(Resolve-Path (Join-Path $PSScriptRoot '..\portable\CDriveManager.exe')).Path
$fixture=Join-Path $PSScriptRoot ('ModeFixture-'+[Guid]::NewGuid().ToString('N'))
$copy=Join-Path $fixture 'CDriveManager.exe'
$clock=[Diagnostics.Stopwatch]::StartNew()
function ClickControl($button) {
    $button.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Primitives.ButtonBase]::ClickEvent,$button))
}
function WaitForRanking($workspace,$loadingField,[int]$timeout) {
    $waitFrame=[Windows.Threading.DispatcherFrame]::new()
    $watch=[Diagnostics.Stopwatch]::StartNew()
    $waitTimer=[Windows.Threading.DispatcherTimer]::new()
    $waitTimer.Interval=[TimeSpan]::FromMilliseconds(30)
    $waitTimer.Add_Tick({if(!$loadingField.GetValue($workspace) -or $watch.Elapsed.TotalSeconds -ge $timeout){$waitFrame.Continue=$false}})
    $waitTimer.Start()
    try{[Windows.Threading.Dispatcher]::PushFrame($waitFrame)}finally{$waitTimer.Stop()}
    if($loadingField.GetValue($workspace)){throw 'Ranking update timed out'}
}
try {
    [void][IO.Directory]::CreateDirectory($fixture)
    [IO.File]::Copy($binary,$copy)
    # Loading bytes into this background process keeps the fixture removable after the check.
    $asm=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes($copy))
    $resource=$asm.GetManifestResourceStream('Main.xaml')
    try{$window=[Windows.Markup.XamlReader]::Load($resource)}finally{$resource.Dispose()}
    $dispatcher=[Windows.Threading.Dispatcher]::CurrentDispatcher
    [Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new($dispatcher))
    $argsList=New-Object object[] 2
    $argsList[0]=$window
    $argsList[1]=[string[]]@()
    $workspaceType=$asm.GetType('DiskDesk.Workspace')
    $workspace=[Activator]::CreateInstance($workspaceType,$argsList)
    $method=$workspaceType.GetMethod('Navigate',[Reflection.BindingFlags]'Instance,NonPublic')
    $task=$method.Invoke($workspace,@('C:\',$false,$false))
    $frame=[Windows.Threading.DispatcherFrame]::new()
    $timer=[Windows.Threading.DispatcherTimer]::new()
    $timer.Interval=[TimeSpan]::FromMilliseconds(100)
    $timer.Add_Tick({if($task.IsCompleted -or $clock.Elapsed.TotalSeconds -ge 150){$frame.Continue=$false}})
    $timer.Start()
    try{[Windows.Threading.Dispatcher]::PushFrame($frame)}finally{$timer.Stop()}
    if(!$task.IsCompleted){throw 'Automatic fallback timed out'}
    if(!$task.GetAwaiter().GetResult()){throw 'Automatic fallback did not rank the C drive'}
    $status=$window.FindName('Status').Text
    $snapshotField=$workspaceType.GetField('snapshot',[Reflection.BindingFlags]'Instance,NonPublic')
    $loading=$workspaceType.GetField('loading',[Reflection.BindingFlags]'Instance,NonPublic')
    $snapshot=$snapshotField.GetValue($workspace)
    if($null -eq $snapshot){throw 'Fallback produced no directory snapshot'}
    $usedNtfs=$snapshot.GetType().GetField('FromFileTable',[Reflection.BindingFlags]'Instance,NonPublic').GetValue($snapshot)
    $actual=if($usedNtfs){'NTFS'}else{'Ordinary'}
    if($Expected -ne $actual -or $window.FindName('Rows').Items.Count -lt 1){throw "Expected $Expected, got $actual"}
    $result=[PSCustomObject]@{exe_sha256=(Get-FileHash $binary).Hash;source=$actual;rows=$window.FindName('Rows').Items.Count
        ;seconds=[Math]::Round($clock.Elapsed.TotalSeconds,3);status=$status}
    $result | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $PSScriptRoot ("fallback-"+$Expected+".json"))
    "PASS Auto selected $actual and displayed $($result.rows) C: rows ($($result.seconds)s)"
    if($CheckSpaceNavigation){
        $body=$window.Content
        $body.Background=$window.Background
        $width=[int]$window.Width
        $height=[int]$window.Height
        ClickControl ($window.FindName('ToggleMap'))
        $body.Measure([Windows.Size]::new($width,$height))
        $body.Arrange([Windows.Rect]::new(0,0,$width,$height))
        $body.UpdateLayout()
        $canvas=$window.FindName('MapCanvas')
        $users=$canvas.Children | Where-Object ToolTip -Like 'C:\Users *' | Select-Object -First 1
        if($null -eq $users){throw 'Rendered Users tile is missing'}
        $bitmap=[Windows.Media.Imaging.RenderTargetBitmap]::new($width,$height,96,96,[Windows.Media.PixelFormats]::Pbgra32)
        $bitmap.Render($body)
        $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
        $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
        $image=[IO.File]::Create((Join-Path $PSScriptRoot 'space-map-render.png'))
        try{$encoder.Save($image)}finally{$image.Dispose()}
        $dir=$workspaceType.GetField('dir',[Reflection.BindingFlags]'Instance,NonPublic')
        ClickControl $users
        WaitForRanking $workspace $loading 3
        if($dir.GetValue($workspace) -ne 'C:\Users' -or
            $window.FindName('Rows').Items.Count -eq 0 -or $window.FindName('MapView').Visibility -ne 'Visible'){
            throw 'The Users tile did not navigate to its directory'
        }
        ClickControl ($window.FindName('ListMode'))
        if($window.FindName('Rows').Visibility -ne 'Visible'){throw 'List view did not return'}
        [PSCustomObject]@{exe_sha256=$result.exe_sha256;path=$dir.GetValue($workspace);from=$actual;window_visible=$window.IsVisible
            ;checks=@('WPF space map rendered','Users tile navigates to Users','List toggle restores rows')} |
            ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $PSScriptRoot 'space-map-navigation.json')
        'PASS Native WPF map rendered, Users tile opened the matching directory and list toggle restored the rows'
    }
    if($CheckModes){
        if(!$usedNtfs){throw 'Mode sequence needs an already elevated test process'}
        $sequence=[Collections.Generic.List[string]]::new()
        $mode=$window.FindName('RankMode')
        $grid=$window.FindName('Rows')
        $statusText=$window.FindName('Status')
        $fromFileTable=$snapshot.GetType().GetField('FromFileTable',[Reflection.BindingFlags]'Instance,NonPublic')
        [void]$method.Invoke($workspace,@('C:\',$false,$false))
        WaitForRanking $workspace $loading 8
        $mode.SelectedIndex=2
        $cancel=$window.FindName('StopRanking')
        if($cancel.Visibility -ne 'Visible'){throw 'Scan cancel control was not visible'}
        ClickControl $cancel
        WaitForRanking $workspace $loading 8
        if($grid.Items.Count -ne 0 -or $cancel.Visibility -ne 'Collapsed' -or $null -ne $snapshotField.GetValue($workspace)){
            throw 'Cancellation left an incomplete ranking'
        }
        $sequence.Add('Cancel stops the active ordinary scan without publishing partial rows')

        $mode.SelectedIndex=0
        WaitForRanking $workspace $loading 8
        [void]$method.Invoke($workspace,@('C:\Users\Public',$false,$false))
        WaitForRanking $workspace $loading 8
        $mode.SelectedIndex=1
        WaitForRanking $workspace $loading 8
        if($grid.Items.Count -ne 0 -or !$statusText.Text.Contains('Everything') -or $window.FindName('Notice').Visibility -ne 'Visible'){
            throw 'Forced Everything mode did not report the missing SDK'
        }
        $sequence.Add('Manual Everything selection shows the unavailable-index message')
        $mode.SelectedIndex=2
        WaitForRanking $workspace $loading 8
        if($grid.Items.Count -eq 0 -or $fromFileTable.GetValue($snapshotField.GetValue($workspace))){
            throw 'Forced ordinary scan did not publish the directory rows'
        }
        $sequence.Add('Manual ordinary scan selection ranks the directory')
        foreach($choice in 3,0){
            $mode.SelectedIndex=$choice
            WaitForRanking $workspace $loading 8
            if($grid.Items.Count -eq 0 -or !$fromFileTable.GetValue($snapshotField.GetValue($workspace)) -or !$statusText.Text.StartsWith('NTFS')){
                throw "Choice $choice did not select the NTFS scanner"
            }
        }
        $sequence.Add('Manual NTFS selection works and Auto restores the permitted fallback')
        [PSCustomObject]@{exe_sha256=$result.exe_sha256;window_visible=$window.IsVisible;checks=$sequence;seconds=$clock.Elapsed.TotalSeconds} |
            ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $PSScriptRoot 'mode-selection-checks.json')
        foreach($check in $sequence){"PASS $check"}
    }
} finally {
    if([IO.File]::Exists($copy)){[IO.File]::Delete($copy)}
    if([IO.Directory]::Exists($fixture)){[IO.Directory]::Delete($fixture,$false)}
}
