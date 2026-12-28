#Requires -Version 7.0
# Run after build-ui-fixture.ps1 on an interactive Windows desktop.
param([string]$ArtifactsDir = "$PSScriptRoot/../artifacts")
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$ArtifactsDir = [IO.Path]::GetFullPath((Join-Path $ArtifactsDir ("full-" + [guid]::NewGuid().ToString('N'))))
Write-Host "Evidence: $ArtifactsDir"
$dest = Join-Path $ArtifactsDir 'App'
$exe = Join-Path $dest 'Kunai.exe'
$name = 'Skarledd.KunaiFullTest'
$taskName = 'KunaiFullTest BrowserBridge Cleanup ' + [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$keys = 'Google\Chrome', 'Microsoft\Edge' | ForEach-Object {
    "HKCU:\Software\$_\NativeMessagingHosts\dev.kunaifulltest.bridge"
}
function Test-Registration {
    ($keys | Where-Object { Test-Path -LiteralPath $_ }) -or (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue)
}
if ((Get-AppxPackage $name) -or (Test-Registration) -or (Test-Path "$env:LOCALAPPDATA\KunaiFullTest\BrowserBridge")) {
    throw 'Isolated fixture already in use.'
}
[IO.Compression.ZipFile]::ExtractToDirectory("$repo/artifacts/KunaiFullTest.msix", $dest)
$manifest = Join-Path $dest 'AppxManifest.xml'
$identity = ([xml](Get-Content $manifest -Raw)).Package.Identity
if ($identity.Name -ne $name) { throw 'Refusing to register a non-test package.' }
. "$PSScriptRoot/ui-automation.ps1"

function Set-Field($id, $value) {
    (Get-Control $id).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($value)
}

function Stop-TestWindow {
    $app = Get-TestProcess
    if (!$app.CloseMainWindow() -or !$app.WaitForExit(10000)) { throw 'Test window did not close.' }
}

function Get-BackgroundBrightness([Drawing.Bitmap]$image) {
    # Avoid navigation, toolbar, scrollbars and the empty-state text in the centre.
    $samples = foreach ($x in 45, 55, 70, 80, 90) {
        foreach ($y in 35, 45, 55, 65, 75) {
            $image.GetPixel([int]($image.Width * $x / 100), [int]($image.Height * $y / 100)).GetBrightness()
        }
    }
    return ($samples | Sort-Object)[12]
}

function Assert-WindowTheme($language, $theme) {
    # UI Automation can expose the toolbar before WinUI finishes painting the window.
    $file = "$language-$theme.png"
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    $matchesInARow = 0
    $brightness = 'window not in foreground'
    do {
        Start-Sleep -Milliseconds 250
        if ([TransferDesktop]::GetForegroundWindow() -ne $p.MainWindowHandle) {
            [TransferDesktop]::SetForegroundWindow($p.MainWindowHandle) | Out-Null
            $matchesInARow = 0
            continue
        }

        Save-Screenshot $file
        $image = [Drawing.Bitmap]::new((Join-Path $ArtifactsDir $file))
        try {
            $brightness = Get-BackgroundBrightness $image
        } finally {
            $image.Dispose()
        }
        if (($brightness -gt 0.5) -eq ($theme -eq 'Light')) {
            if (++$matchesInARow -ge 2) { return }
        } else {
            $matchesInARow = 0
        }
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Unstable or incorrect $language $theme background (median: $brightness). See $file."
}

function Test-Layout($language, $theme) {
    $settings = Get-Content "$state/settings.json" -Raw | ConvertFrom-Json
    $settings.AppLanguage = $language
    $settings.AppTheme = $theme
    $settings | ConvertTo-Json -Depth 12 | Set-Content "$state/settings.json"
    Start-TestWindow
    $english = $language -eq 'en-US'
    $label = if ($english) { 'Multi-select' } else { '多选' }
    $multi = Get-Control $label -ByName
    while ($multi -and $multi.Current.ControlType.ProgrammaticName -ne 'ControlType.Button') {
        $multi = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($multi)
    }
    $rect = $multi.Current.BoundingRectangle
    $menu = (Get-Control QueueMenu).Current.BoundingRectangle
    if ($rect.Height -le 0 -or $menu.Height -ne $rect.Height -or ($menu.X -gt $rect.X -and $menu.Y -ne $rect.Y)) {
        throw "Misaligned toolbar in $language $theme"
    }
    Assert-WindowTheme $language $theme
    $section = if ($english) { 'Settings' } else { '设置' }
    Open-Section $section
    Expand-Panel MoreSettings
    $sourceLabel = if ($english) { 'View source' } else { '查看源代码' }
    $source = (Get-Control $sourceLabel -ByName).Current.BoundingRectangle
    $check = (Get-Control CheckNow).Current.BoundingRectangle
    if ($check.Width -le 0 -or $check.Right -gt $source.Left) { throw 'Update button overlaps source link.' }
    Save-Screenshot "more-$language-$theme.png"
    (Get-Control MoreSettings).GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
    Write-Host "PASS $language $theme layout"
}

function Test-Bridge {
    Expand-Panel DownloadAutomation
    Press-Control BridgeTest
    Wait-Until 'BrowserBridge ping' {
        (Get-Control BridgeStatus).Current.Name -eq 'Kunai responded to the connection test.'
    } | Out-Null
    foreach ($key in $keys) {
        if ((Get-Item $key).GetValue('') -ne "$bridge\dev.kunaifulltest.bridge.json") { throw 'Wrong registration.' }
    }
    if (!(Get-ScheduledTask -TaskName $taskName)) { throw 'Cleanup task missing.' }
    Save-Screenshot bridge.png
}

function Test-ProxyTransfer {
    Open-Section Downloading
    $hash = (Get-FileHash "$ArtifactsDir/source.bin").Hash
    Press-Control NewMissionButton
    Set-Field NewUrisBox 'http://origin.invalid/mirror.bin'
    Expand-Panel DownloadOptionsExpander
    Set-Field TaskMirrors 'http://backup.invalid/mirror.bin'
    Set-Field TaskSpeedLimit '1024'
    Set-Field TaskExpectedSha256 $hash
    Expand-Panel NewHeadersExpander
    Set-Field NewHeaders 'X-Kunai-Test: fixture'
    Press-Control PrimaryButton
    Wait-Until 'mirror file' { Test-Path "$folder/mirror.bin" } | Out-Null
    $rows = Import-Csv "$ArtifactsDir/proxy.csv" -Header Url,Header,Time
    $origin = @($rows | Where-Object Url -eq 'http://origin.invalid/mirror.bin')
    $mirror = @($rows | Where-Object Url -eq 'http://backup.invalid/mirror.bin')
    if ($origin.Header -notcontains 'valid' -or !$mirror.Count -or ($mirror | Where-Object Header -ne 'absent')) {
        throw 'Proxy did not see the expected origin and isolated mirror headers.'
    }
    $elapsed = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds() - [long]$mirror[-1].Time
    if ($elapsed -lt 3200 -or (Get-FileHash "$folder/mirror.bin").Hash -ne $hash) {
        throw "4 MiB transfer at 1 MiB/s failed timing or SHA-256 check ($elapsed ms)."
    }
    Write-Host "PASS proxy, headers, mirror, limit ($elapsed ms) and SHA-256"

    Press-Control NewMissionButton
    Set-Field NewUrisBox 'http://origin.invalid/bad.bin'
    Expand-Panel DownloadOptionsExpander
    Set-Field TaskExpectedSha256 ('0' * 64)
    Press-Control PrimaryButton
    Wait-Until 'checksum rejection' {
        Read-Missions active | Where-Object { $_.FileName -eq 'bad.bin' -and $_.State -eq 'Failed' }
    } | Out-Null
    if (Test-Path "$folder/bad.bin") { throw 'Corrupted output was published.' }
    Press-Control QueueMenu
    Get-Control ImportQueue | Out-Null
    Press-Control ExportQueue
    Get-Control PrimaryButton | Out-Null
    Save-Screenshot queue-export.png
    Press-Control CloseButton
    Write-Host 'PASS checksum rejection and queue export preview cancellation'
}

try {
    Add-AppxPackage -Register $manifest
    $pkg = Get-AppxPackage $name
    if ($pkg.InstallLocation -ne $dest) { throw 'Unexpected installed package.' }
    $pfn = $pkg.PackageFamilyName
    $state = "$env:LOCALAPPDATA\Packages\$pfn\LocalState"
    $bridge = "$state\BrowserBridge"
    $hostFile = "$bridge\Kunai.BrowserHost.exe"
    $folder = Join-Path $ArtifactsDir Downloads
    New-Item -ItemType Directory -Path $state, $folder -Force | Out-Null
    $server = Start-Process node -WindowStyle Hidden -WorkingDirectory $ArtifactsDir -PassThru -ArgumentList "`"$PSScriptRoot/ui-proxy.mjs`""
    $port = Wait-Until 'local proxy' { Get-Content "$ArtifactsDir/port" -ErrorAction SilentlyContinue }
    @{
        AppLanguage = 'zh-CN'
        AppTheme = 'Light'
        DownloadPath = $folder
        AutoPasteClipboard = $false
        NotifyOnDownloadCompleted = $false
        ProxyMode = 'Custom'
        ProxyAddress = "http://127.0.0.1:$port"
    } | ConvertTo-Json | Set-Content "$state/settings.json"

    foreach ($language in 'zh-CN', 'en-US') {
        foreach ($theme in 'Light', 'Dark') {
            Test-Layout $language $theme
            if (Test-Registration) { throw 'BrowserBridge installed without consent.' }
            if ($language -eq 'zh-CN' -or $theme -eq 'Light') { Stop-TestWindow }
        }
    }
    Expand-Panel DownloadAutomation
    Press-Control BridgeInstall
    Wait-Until 'install' { Test-Path "$bridge/cleanup.txt" } | Out-Null
    Test-Bridge
    $channel = Get-Content "$bridge/channel.txt" -Raw
    Toggle-Option SmartLimit
    Wait-Until 'persisted smart limit' { (Get-Content "$state/settings.json" -Raw | ConvertFrom-Json).SmartLimit } | Out-Null
    Stop-TestWindow

    # Replace only the isolated host with an older assembly to exercise the startup update.
    $source = (Get-Content "$repo/browser/NativeHost.cs" -Raw) -replace 'AssemblyVersion\("[\d.]+"\)', 'AssemblyVersion("0.0.1.0")'
    Set-Content "$ArtifactsDir\PreviousHost.cs" $source
    & "$env:SystemRoot\Microsoft.NET\Framework\v4.0.30319\csc.exe" /nologo "/out:$hostFile" "$ArtifactsDir\PreviousHost.cs"
    if ($LASTEXITCODE -or [Reflection.AssemblyName]::GetAssemblyName($hostFile).Version -ne [version]'0.0.1.0') {
        throw 'Failed to prepare older host.'
    }
    Start-TestWindow
    Wait-Until 'automatic host upgrade' {
        [Reflection.AssemblyName]::GetAssemblyName($hostFile).Version -eq [version]$identity.Version
    } | Out-Null
    if ((Get-Content "$bridge/channel.txt" -Raw) -ne $channel) { throw 'Host update lost the channel.' }
    Open-Section Settings
    Test-Bridge
    if ((Get-Control SmartLimit).GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -ne 'On') {
        throw 'Smart limit not restored.'
    }
    Toggle-Option SmartLimit
    Press-Control BridgeRemove
    Wait-Until 'manual uninstall' { !(Test-Path $hostFile) -and !(Test-Registration) } | Out-Null
    Press-Control BridgeInstall
    Wait-Until 'reinstall' { Test-Path "$bridge/cleanup.txt" } | Out-Null
    Test-Bridge
    Write-Host 'PASS host install, ping, upgrade, restart, uninstall and reinstall'
    Test-ProxyTransfer
    Stop-TestWindow
} finally {
    if ($server -and !$server.HasExited) { $server.Kill() }
    if ($pkg -and $pkg.InstallLocation -eq $dest) {
        $live = Get-TestProcess
        if ($live) {
            try { Save-Screenshot failure.png } catch { Write-Warning $_ }
            $live.Kill()
            $live.WaitForExit()
        }
        Copy-Item "$state/Logs/*.log" $ArtifactsDir -ErrorAction SilentlyContinue
        Remove-AppxPackage -Package $pkg.PackageFullName
    }
}
Wait-Until 'uninstall cleanup' { !(Test-Registration) -and !(Test-Path $bridge) } | Out-Null
Write-Host 'PASS package uninstall removed the host, registrations and cleanup task'
