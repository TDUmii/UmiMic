param([switch]$AlsoCheckStandalone,[switch]$LeaveOpen,[switch]$Stage,[switch]$PackagesOnly)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$version = ([xml](Get-Content -Raw -LiteralPath (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
$release = if ($Stage) { Join-Path $root "build\stage-$version" } else { Join-Path $root 'release' }
$checks = @()
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
function Get-MicElement([System.Windows.Automation.AutomationElement]$RootElement, [string]$Identifier, [switch]$ByName) {
    $attribute = if ($ByName) { [System.Windows.Automation.AutomationElement]::NameProperty }
                 else { [System.Windows.Automation.AutomationElement]::AutomationIdProperty }
    $criterion = [System.Windows.Automation.PropertyCondition]::new($attribute,$Identifier)
    $element = $RootElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$criterion)
    if (!$element) { throw "Missing control: $Identifier" }
    return $element
}
function Invoke-MicButton([System.Windows.Automation.AutomationElement]$Element) {
    $action = $Element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
    $action.Invoke()
    Start-Sleep -Milliseconds 230
}
function Select-MicPage([System.Windows.Automation.AutomationElement]$RootElement, [string]$Name) {
    $tab = Get-MicElement $RootElement $Name
    $tab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 230
}
function Wait-MicWindow([Diagnostics.Process]$Process) {
    $watch = [diagnostics.stopwatch]::StartNew()
    do {
        $Process.Refresh()
        if($Process.HasExited) { throw "App exited early with $($Process.ExitCode)" }
        if($Process.MainWindowHandle -ne 0) {
            $rootElement=[System.Windows.Automation.AutomationElement]::FromHandle($Process.MainWindowHandle)
            if ($rootElement.Current.Name -eq 'Umi Mic') { return $rootElement }
        }
        Start-Sleep -Milliseconds 50
    } while($watch.Elapsed.TotalSeconds -lt 15)
    throw 'Window not found'
}
foreach ($label in 'lite','standalone') {
    $path = Join-Path $release "$label\UmiMic.exe"
    $file = Get-Item -LiteralPath $path
    $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
    $checks += "$hash  $label/UmiMic.exe"
    if ($file.VersionInfo.ProductVersion -ne $version) { throw "Incorrect binary version: $label" }
    $zip = Get-Item -LiteralPath (Join-Path $release "UmiMic-$version-$label-win-x64.zip")
    $zipHash = (Get-FileHash -LiteralPath $zip.FullName -Algorithm SHA256).Hash
    $checks += "$zipHash  $($zip.Name)"
    $archive = [IO.Compression.ZipFile]::OpenRead($zip.FullName)
    try {
        $entry = $archive.GetEntry('UmiMic.exe')
        if (!$entry -or $entry.Length -ne $file.Length -or $archive.Entries.Count -ne 8) { throw "Archive incomplete: $label" }
        foreach ($asset in $archive.Entries) {
            if ($asset.FullName -notmatch '^(UmiMic\.exe|HUONG-DAN\.txt|licenses/(Dotnet-third-party|Dotnet|NAudio|RNNoise|Silero-VAD|WindowsDesktop)\.txt)$') { throw "Unexpected package file" }
            if ($asset.Name -eq 'UmiMic.exe') { continue }
            $source = Join-Path $root $asset.FullName
            $stream = $asset.Open()
            try {
                if ((Get-FileHash -InputStream $stream).Hash -ne (Get-FileHash -LiteralPath $source).Hash) { throw "Outdated package file: $($asset.Name)" }
            } finally { $stream.Dispose() }
        }
        if (!($archive.Entries | Where-Object Name -eq 'Silero-VAD.txt')) { throw "Missing Silero license: $label" }
        $stream = $entry.Open()
        try {
            $inner = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash
            if ($hash -ne $inner) { throw "Bundled binary mismatch: $label" }
        } finally { $stream.Dispose() }
    } finally { $archive.Dispose() }
    Write-Host "OK  $label archive, executable SHA-256 and licenses"
}
$checks | Set-Content -LiteralPath (Join-Path $release 'SHA256SUMS.txt') -Encoding ascii
if ($PackagesOnly) { return }
if (Get-Process UmiMic -ErrorAction SilentlyContinue) { throw 'Umi Mic already open. Existing process was left untouched.' }
$targets = if ($AlsoCheckStandalone) { @('standalone','lite') } else { @('lite') }
foreach ($label in $targets) {
    $exe = Join-Path $release "$label\UmiMic.exe"
    $shortcut = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'Umi Mic.lnk'
    $start = $exe
    if (!$Stage -and $label -eq 'lite' -and (Test-Path -LiteralPath $shortcut)) {
        $link = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
        if ($link.TargetPath -ne $exe) { throw 'Unexpected Desktop shortcut target' }
        $start = $shortcut
    }
    $normal = $LeaveOpen -and $label -eq 'lite'
    $style = if ($normal) { 'Normal' } else { 'Hidden' }
    $owned = Start-Process -FilePath $start -WindowStyle $style -PassThru
    if(!$owned) { throw 'Unable to start Umi Mic' }
    try {
        $win = Wait-MicWindow $owned
        Start-Sleep -Milliseconds 400
        if ((Get-MicElement $win 'StatusText').Current.Name -ne 'Đang tắt') { throw 'Expected microphone off at startup' }
        $gain = Get-MicElement $win 'Gain'
        $range = $gain.GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern)
        if ($range.Current.Minimum -ne 100 -or $range.Current.Maximum -ne 1000) { throw 'Gain range mismatch' }
        $value = $range.Current.Value
        $mics = Get-MicElement $win 'Mics'
        $selected = $mics.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
        if ($selected.Count -ne 1) { throw 'No microphone selected' }
        $power = Get-MicElement $win 'PowerButton'
        if (!$power.Current.IsEnabled -or $power.Current.Name -ne 'Bật tăng mic') { throw 'Power button unavailable' }
        $modes = @('NaturalTone','WarmTone','DeepTone') | ForEach-Object { Get-MicElement $win $_ }
        $selectedModes = @($modes | Where-Object { $_.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected })
        if ($selectedModes.Count -ne 1) { throw 'Expected a single selected voice style' }
        if ($selectedModes[0].Current.AutomationId -ne 'NaturalTone') {
            $amount = (Get-MicElement $win 'ToneAmount').GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern)
            if ($amount.Current.Minimum -ne 0 -or $amount.Current.Maximum -ne 100) { throw 'Voice effect range mismatch' }
        }
        Write-Host "OK  Natural, Warm and Deep controls, current style $($selectedModes[0].Current.Name)"
        $route = (Get-MicElement $win 'RouteName').Current.Name
        Write-Host "OK  $label startup, $value%, mic=$($selected[0].Current.Name), routed to $route, input remains off"
        Select-MicPage $win 'SpeakerTab'
        $speakerRange = (Get-MicElement $win 'SpeakerGain').GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern)
        if ($speakerRange.Current.Minimum -ne 100 -or $speakerRange.Current.Maximum -ne 400) { throw 'Speaker range mismatch' }
        if ((Get-MicElement $win 'SpeakerPower').Current.Name -ne 'Bật tăng loa' -or (Get-MicElement $win 'StereoButton').Current.IsEnabled) { throw 'Unexpected speaker start' }
        foreach ($control in 'Outputs','Neutral','Dialogue','Bass','Leveling','Pan','AutoRoute','MixerButton') { $null = Get-MicElement $win $control }
        Select-MicPage $win 'UpdateTab'
        if ((Get-MicElement $win 'EditionLabel').Current.Name -ne $label -or (Get-MicElement $win 'VersionLabel').Current.Name -ne "Phiên bản $version") { throw 'Update edition or version mismatch' }
        if (!(Get-MicElement $win 'CheckUpdate').Current.IsEnabled -or (Get-MicElement $win 'Headline').Current.Name -ne 'Sẵn sàng kiểm tra') { throw 'Unexpected update state' }
        Select-MicPage $win 'MicTab'
        Write-Host "OK  $label stereo controls, idle start, manual updater and version $version"
        if ($label -eq 'lite') {
            Invoke-MicButton (Get-MicElement $win 'HelpButton')
            Invoke-MicButton (Get-MicElement $win 'Giấy phép' -ByName)
            $legal = Get-MicElement $win 'LegalText'
            $notices = $legal.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
            if ($notices -notmatch 'Xiph.Org' -or $notices -notmatch 'Mark Heath' -or $notices -notmatch 'Silero Team') { throw 'Missing third party notices' }
            Invoke-MicButton (Get-MicElement $win 'Quay lại' -ByName)
            Invoke-MicButton (Get-MicElement $win 'GuideBack')
            Write-Host 'OK  Embedded notices and guide navigation'
            Invoke-MicButton (Get-MicElement $win 'Thu nhỏ' -ByName)
            $owned.Refresh()
            if ($owned.HasExited -or $owned.MainWindowHandle -ne 0) { throw 'Minimization to tray failed' }
            $again = Start-Process -FilePath $exe -WindowStyle Hidden -PassThru
            if (!$again.WaitForExit(10000) -or $again.ExitCode -ne 0) { throw 'Duplicate instance failed' }
            $win = Wait-MicWindow $owned
            if ((Get-MicElement $win 'StatusText').Current.Name -ne 'Đang tắt') { throw 'Unexpected live state after restore' }
            Write-Host "OK  Tray minimize, single-instance restore. Original PID=$($owned.Id)"
        }
    }
    finally {
        $owned.Refresh()
        if (!$normal -and !$owned.HasExited -and $owned.MainWindowHandle -ne 0) {
            $null = $owned.CloseMainWindow()
            if (!$owned.WaitForExit(6000) -or $owned.ExitCode -ne 0) { throw 'App did not close gracefully' }
            Write-Host 'OK  Clean shutdown'
        }
    }
}
