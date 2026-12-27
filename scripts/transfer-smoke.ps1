#Requires -Version 7.0
# Requires a Debug x64 package, Node.js and an interactive desktop.
param([string]$ArtifactsDir = "$PSScriptRoot/../artifacts")
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$ArtifactsDir = [IO.Path]::GetFullPath((Join-Path $ArtifactsDir ("transfer-" + [Guid]::NewGuid().ToString('N'))))
Write-Host "Evidence: $ArtifactsDir"
$name = 'Skarledd.KunaiTransferTest'
if (Get-AppxPackage -Name $name) { throw 'Transfer test package already in use.' }
$pkg = Get-ChildItem "$repo/Kunai/AppPackages" -Recurse -Filter '*_x64_Debug.msix' |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (!$pkg) { throw 'Build the Debug x64 package first.' }
$dest = Join-Path $ArtifactsDir 'App'
$exe = Join-Path $dest 'Kunai.exe'
[IO.Compression.ZipFile]::ExtractToDirectory($pkg.FullName, $dest)
$manifest = Join-Path $dest 'AppxManifest.xml'
$content = (Get-Content $manifest -Raw).Replace('Skarledd.Kunai', $name)
foreach ($id in '8B7F1A2C-3D4E-4F5A-9B6C-7D8E9F0A1B2C', 'e68b736a-41bf-4de0-8ae3-d3f24e694ab4') {
    $content = $content.Replace($id, [Guid]::NewGuid().ToString())
}
Set-Content $manifest $content -Encoding utf8

. "$PSScriptRoot/ui-automation.ps1"

function Move-QueuedRow {
    # Let the temporary status bar collapse before measuring row positions.
    Start-Sleep -Seconds 5
    $from = (Get-Control 'whole.bin' -ByName).Current.BoundingRectangle
    $to = (Get-Control 'later.bin' -ByName).Current.BoundingRectangle
    if ($from.Width -le 0 -or $to.Width -le 0 -or [TransferDesktop]::GetForegroundWindow() -ne $p.MainWindowHandle) {
        throw 'The queue must be visible in the foreground.'
    }
    $x = [int]$from.X + 24
    $y = [int]$from.Y + 10
    [TransferDesktop]::SetCursorPos($x, $y) | Out-Null
    Start-Sleep -Milliseconds 150
    [TransferDesktop]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
    [TransferDesktop]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 450
    [TransferDesktop]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
    try {
        for ($i = 1; $i -le 30; $i++) {
            $position = [int]($y + ($to.Y + 6 - $y) * $i / 30)
            [TransferDesktop]::SetCursorPos($x + 20, $position) | Out-Null
            [TransferDesktop]::mouse_event(1, 1, 0, 0, [UIntPtr]::Zero)
            Start-Sleep -Milliseconds 50
        }
        Save-Screenshot drag.png
    } finally {
        [TransferDesktop]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
    }
    Wait-Until 'persisted drag order' {
        ((Read-Missions active).FileName -join ',') -eq 'resume.bin,changed.bin,whole.bin,later.bin'
    } | Out-Null
}

function Test-Settings([switch]$Enable) {
    Open-Section Settings
    Expand-Panel DownloadAutomation
    if ($Enable) {
        Toggle-Option SmartLimit
        Wait-Until 'save smart limit' { (Get-Content "$state/settings.json" -Raw | ConvertFrom-Json).SmartLimit } | Out-Null
    }
    $toggle = Get-Control SmartLimit
    if ($toggle.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -ne 'On') {
        throw 'Smart limit toggle was not restored.'
    }
    Save-Screenshot settings.png
    Open-Section Downloading
}

function Find-Container($label, $type) {
    $item = Get-Control $label -ByName
    while ($item -and $item.Current.ControlType.ProgrammaticName -ne "ControlType.$type") {
        $item = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($item)
    }
    if (!$item) { throw "Missing $type for $label" }
    return $item
}

function Start-Row($file) {
    $row = Find-Container $file ListItem
    $row.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 300
    Invoke-Control (Find-Container 'Start' Button)
}

function Assert-Completed($file) {
    $record = Wait-Until "$file checksum" {
        Read-Missions completed | Where-Object { $_.FileName -eq $file -and $_.Sha256 }
    }
    if ($record.State -ne 'Completed' -or $record.Sha256 -ne $expected -or
        (Get-FileHash "$folder/$file").Hash -ne $expected -or
        (Get-ChildItem $folder -Filter "$file.*.part")) { throw "Bad output for $file" }
    Write-Host "PASS $file SHA-256 $expected"
}

try {
    Add-AppxPackage -Register $manifest
    $packageInfo = Get-AppxPackage -Name $name
    if ($packageInfo.InstallLocation -ne $dest) { throw 'Unexpected test package.' }
    $pfn = $packageInfo.PackageFamilyName
    $state = "$env:LOCALAPPDATA/Packages/$pfn/LocalState"
    $folder = Join-Path $ArtifactsDir 'Downloads'
    New-Item -ItemType Directory -Path $state, $folder -Force | Out-Null
    @{
        DownloadPath = $folder
        AutoPasteClipboard = $false
        AppLanguage = 'en-US'
        NotifyOnDownloadCompleted = $false
        MaxConcurrentDownloads = 2
        ThreadCount = 2
        WatchClipboard = $false
        SmartLimit = $false
    } | ConvertTo-Json | Set-Content "$state/settings.json"

    $server = Start-Process node -WindowStyle Hidden -WorkingDirectory $ArtifactsDir -PassThru -ArgumentList "`"$PSScriptRoot/transfer-server.mjs`""
    $port = Wait-Until 'HTTP server' { Get-Content "$ArtifactsDir/port" -ErrorAction SilentlyContinue }
    $base = "http://127.0.0.1:$port"
    $expected = (Get-FileHash "$ArtifactsDir/source.bin").Hash
    Start-TestWindow
    Test-Settings -Enable
    Submit-Links @('same.bin', 'other/same.bin')
    Get-Control 'Possible duplicates' -ByName | Out-Null
    Get-Control 'Same file name' -ByName | Out-Null
    Save-Screenshot duplicates.png
    Press-Control CloseButton
    if (Read-Missions active) { throw 'Cancelled batch was queued.' }
    Write-Host 'PASS duplicate prompt and cancel'
    Submit-Links @('resume.bin', 'changed.bin', 'later.bin', 'whole.bin')
    Wait-Until 'two partial downloads' {
        $rows = Read-Missions active
        @($rows | Where-Object { $_.ChunkDone -contains $true -and $_.ChunkDone -contains $false }).Count -eq 2
    } | Out-Null
    Move-QueuedRow
    Save-Screenshot checkpoint.png
    $app = Get-TestProcess
    # Only terminate the executable under this run's unique package directory.
    # An orderly shutdown would flush state and hide stale checkpoint bugs.
    $app.Kill()
    $app.WaitForExit()
    Copy-Item "$state/missions-active.json" "$ArtifactsDir/checkpoint.json"
    $saved = Read-Missions active | Where-Object FileName -eq 'resume.bin'
    if ($saved.ChunkDone[0] -ne $true) { throw 'Missing initial block.' }
    New-Item "$ArtifactsDir/restart" -ItemType File | Out-Null
    Start-TestWindow
    Test-Settings
    if ((Get-Control 'whole.bin' -ByName).Current.BoundingRectangle.Y -ge
        (Get-Control 'later.bin' -ByName).Current.BoundingRectangle.Y) { throw 'Lost queue order.' }
    Write-Host 'PASS settings and queue order after restart'
    Start-Row 'resume.bin'
    Assert-Completed 'resume.bin'
    $requests = Import-Csv "$ArtifactsDir/requests.csv" -Header File,Restarted,Start,End,Status
    $ranges = @($requests | Where-Object { $_.File -eq '/resume.bin' -and $_.Restarted -eq 'true' -and [long]$_.End -gt 0 })
    if (!$ranges.Count) { throw 'No resumed requests.' }
    foreach ($request in $ranges) {
        $first = [int][Math]::Floor([long]$request.Start / $saved.ChunkSize)
        $last = [int][Math]::Floor([long]$request.End / $saved.ChunkSize)
        if ($request.Status -ne 206 -or $saved.ChunkDone[$first..$last] -contains $true) {
            throw 'Already saved bytes downloaded again.'
        }
    }
    Write-Host "PASS resume skipped $(@($saved.ChunkDone | Where-Object { $_ }).Count) saved chunks"
    Start-Row 'changed.bin'
    $failed = Wait-Until 'ETag mismatch' {
        Read-Missions active | Where-Object { $_.FileName -eq 'changed.bin' -and $_.State -eq 'Failed' }
    }
    if ((Test-Path "$folder/changed.bin") -or !$failed.ChunkDone.Contains($true)) { throw 'Lost ETag checkpoint.' }
    Write-Host 'PASS changed ETag rejected'
    Start-Row 'whole.bin'
    Assert-Completed 'whole.bin'
    $requests = Import-Csv "$ArtifactsDir/requests.csv" -Header File,Restarted,Start,End,Status
    $whole = $requests | Where-Object { $_.File -eq '/whole.bin' -and $_.Status -eq 200 }
    $changed = @($requests | Where-Object { $_.File -eq '/changed.bin' -and $_.Restarted -eq 'true' })
    if (!$whole -or $changed.Count -ne 1 -or $changed[0].End -ne '0') {
        throw 'Expected a full response and only a one-byte probe for the changed source.'
    }
    Save-Screenshot resumed.png

    Press-Control NewMissionButton
    (Get-Control NewUrisBox).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue("$base/repair.bin")
    Expand-Panel DownloadOptionsExpander
    $blocks = Get-Content "$ArtifactsDir/blocks.txt" -Raw
    (Get-Control TaskBlockHashes).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($blocks)
    Press-Control PrimaryButton
    Assert-Completed 'repair.bin'
    $ranges = @(Import-Csv "$ArtifactsDir/requests.csv" -Header File,Restarted,Start,End,Status |
        Where-Object { $_.File -eq '/repair.bin' -and [long]$_.End -gt 0 })
    $received = 0
    foreach ($range in $ranges) {
        $received += [long]$range.End - [long]$range.Start + 1
    }
    if ($received -ne (Get-Item "$ArtifactsDir/source.bin").Length + 1MB -or
        [long]$ranges[-1].Start -ne 5MB -or [long]$ranges[-1].End -ne (6MB - 1)) {
        throw 'Expected exactly one extra request for the corrupted 1 MiB block.'
    }
    Write-Host 'PASS repaired only the corrupted block'

    Wait-Until 'recorded transfer outcomes' {
        $stats = Get-Content "$state/statistics.json" -Raw | ConvertFrom-Json
        $stats.Succeeded -eq 3 -and $stats.Failed -eq 1 -and $stats.Bytes -ge (Get-Item "$ArtifactsDir/source.bin").Length * 2
    } | Out-Null
    Copy-Item "$state/statistics.json" $ArtifactsDir
    Open-Section Settings
    Expand-Panel DownloadStatistics
    Save-Screenshot statistics.png
    Write-Host 'PASS local traffic totals and success rate'
} finally {
    if ($server -and !$server.HasExited) { $server.Kill() }
    if ($packageInfo -and $packageInfo.InstallLocation -eq $dest) {
        $live = Get-TestProcess
        if ($live) {
            try { Save-Screenshot final.png } catch { Write-Warning $_ }
            $live.Kill()
            $live.WaitForExit()
        }
        Copy-Item "$state/missions-active.json" $ArtifactsDir -ErrorAction SilentlyContinue
        Copy-Item "$state/Logs/*.log" $ArtifactsDir -ErrorAction SilentlyContinue
        Remove-AppxPackage -Package $packageInfo.PackageFullName
    }
}
