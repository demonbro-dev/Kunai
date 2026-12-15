#Requires -Version 7.0
<#
.SYNOPSIS
    End-to-end UI smoke test for the installed Kunai package, driven through UI Automation.

.DESCRIPTION
    Requires a desktop session where the app has been registered (build-msix.ps1 -Deploy).
    Starts scripts\testserver.ps1, launches Kunai through its AppsFolder entry, drives the
    New-task dialog (AutomationIds, so the UI language does not matter), waits for range.bin
    to finish and checks the file byte for byte against the server's copy.

    Screenshots, the app logs and the mission files are copied to ui-smoke-artifacts/ so a CI
    job can upload them. Exit code 0 = the whole flow succeeded; anything else = failure.

.PARAMETER Port
    Port for the local test server.

.PARAMETER ArtifactsDir
    Where diagnostics are written. Defaults to <repo>/ui-smoke-artifacts.
#>
param(
    [int]$Port = 8917,
    [string]$ArtifactsDir,
    [int]$TimeoutSeconds = 120
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $ArtifactsDir) { $ArtifactsDir = Join-Path $repoRoot 'ui-smoke-artifacts' }
New-Item -ItemType Directory -Force -Path $ArtifactsDir | Out-Null

$pfn = 'Skarledd.Kunai_t05qxqj0r0xz2'
$aumid = 'Skarledd.Kunai_t05qxqj0r0xz2!App'
$localState = Join-Path $env:LOCALAPPDATA "Packages\$pfn\LocalState"
$logDir = Join-Path $localState 'Logs'

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing

Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class SmokeNative {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
}
"@
[SmokeNative]::SetProcessDPIAware() | Out-Null

function Write-Step([string]$text) { Write-Host "[ui-smoke] $text" }

$serverProcess = $null
$failure = $null

function Save-Screenshot([string]$name) {
    try {
        $p = Get-Process Kunai -ErrorAction SilentlyContinue | Select-Object -First 1
        if (-not $p -or $p.MainWindowHandle -eq 0) { return }
        $el = [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
        $r = $el.Current.BoundingRectangle
        if ([double]::IsInfinity($r.Width) -or $r.Width -le 0) { return }
        $w = [int]$r.Width; $h = [int]$r.Height
        $bmp = New-Object System.Drawing.Bitmap -ArgumentList $w, $h
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.CopyFromScreen([int]$r.X, [int]$r.Y, 0, 0, (New-Object System.Drawing.Size($w, $h)))
        $g.Dispose()
        $bmp.Save((Join-Path $ArtifactsDir $name), [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
    }
    catch { Write-Host "screenshot failed: $($_.Exception.Message)" }
}

function Copy-Diagnostics {
    try {
        $stateDir = Join-Path $ArtifactsDir 'state'
        New-Item -ItemType Directory -Force -Path $stateDir | Out-Null
        foreach ($name in 'settings.json', 'missions-active.json', 'missions-completed.json') {
            $src = Join-Path $localState $name
            if (Test-Path $src) { Copy-Item $src (Join-Path $stateDir $name) -Force }
        }
        if (Test-Path $logDir) {
            $logsOut = Join-Path $ArtifactsDir 'logs'
            New-Item -ItemType Directory -Force -Path $logsOut | Out-Null
            Copy-Item (Join-Path $logDir '*.log') $logsOut -Force -ErrorAction SilentlyContinue
        }
    }
    catch { Write-Host "diagnostics copy failed: $($_.Exception.Message)" }
}

function Get-AppWindow([int]$timeoutSeconds = 60) {
    $deadline = (Get-Date).AddSeconds($timeoutSeconds)
    do {
        $proc = Get-Process Kunai -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($proc -and $proc.MainWindowHandle -ne 0) { return $proc }
        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $deadline)
    throw "Kunai window did not appear within $timeoutSeconds s."
}

function Find-ByAutomationId($root, [string]$id) {
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    return $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
}

function Wait-ForAutomationId($root, [string]$id, [int]$timeoutSeconds = 30) {
    $deadline = (Get-Date).AddSeconds($timeoutSeconds)
    do {
        $el = Find-ByAutomationId $root $id
        if ($el) { return $el }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $deadline)
    return $null
}

try {
    Get-Process Kunai -ErrorAction SilentlyContinue | Stop-Process -Force

    # Fresh state: downloads go to a temp folder, clipboard prefill is off so the dialog is empty.
    New-Item -ItemType Directory -Force -Path $localState | Out-Null
    Remove-Item (Join-Path $localState 'missions-*.json') -Force -ErrorAction SilentlyContinue
    $downloadDir = Join-Path ([System.IO.Path]::GetTempPath()) 'kunai-ui-smoke-downloads'
    if (Test-Path $downloadDir) { Remove-Item $downloadDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $downloadDir | Out-Null
    @{ DownloadPath = $downloadDir; AutoPasteClipboard = $false } | ConvertTo-Json |
        Set-Content (Join-Path $localState 'settings.json') -Encoding UTF8

    # Local HTTP source.
    $serverScript = Join-Path $PSScriptRoot 'testserver.ps1'
    $serverProcess = Start-Process pwsh -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $serverScript, '-Port', "$Port") -WindowStyle Hidden -PassThru
    $listening = $false
    $deadline = (Get-Date).AddSeconds(30)
    do {
        Start-Sleep -Milliseconds 500
        $listening = [bool](Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue)
    } while (-not $listening -and (Get-Date) -lt $deadline)
    if (-not $listening) { throw "Test server did not start listening on port $Port." }
    Write-Step "test server listening on $Port"

    $url = "http://localhost:$Port/range.bin"
    Start-Process explorer.exe "shell:AppsFolder\$aumid"
    $proc = Get-AppWindow 60
    Write-Step "window up (pid $($proc.Id))"

    $root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)

    $newButton = Wait-ForAutomationId $root 'NewMissionButton' 30
    if (-not $newButton) { throw 'New button not found (AutomationId NewMissionButton).' }
    $newButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Write-Step "New dialog opened"

    $edit = Wait-ForAutomationId $root 'NewUrisBox' 15
    if (-not $edit) { throw 'New-task URL box not found (AutomationId NewUrisBox).' }
    $edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($url)
    Start-Sleep -Milliseconds 400

    # The dialog's primary button is labelled "Start" (en) or "开始下载" (zh). The toolbar Start
    # carries the same English word but is disabled while nothing is selected.
    $buttonType = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    $start = $null
    foreach ($b in $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $buttonType)) {
        if ($b.Current.IsEnabled -and ($b.Current.Name -eq 'Start' -or $b.Current.Name -eq '开始下载')) { $start = $b; break }
    }
    if (-not $start) { throw 'New dialog Start button not found.' }
    $start.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Write-Step "submitted $url"

    $source = Join-Path $env:TEMP 'kunai-testserver\range.bin'
    $target = Join-Path $downloadDir 'range.bin'
    $completed = Join-Path $localState 'missions-completed.json'

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        Start-Sleep -Milliseconds 500
        $done = (Test-Path $target) -and (Test-Path $completed) -and
                ((Get-Content $completed -Raw) -match 'range\.bin')
    } while (-not $done -and (Get-Date) -lt $deadline)
    if (-not $done) { throw "range.bin did not complete within $TimeoutSeconds s." }
    Write-Step "download completed"

    $expectedHash = (Get-FileHash $source -Algorithm SHA256).Hash.ToLowerInvariant()
    $actualHash = (Get-FileHash $target -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualHash -ne $expectedHash) {
        throw "SHA-256 mismatch: expected $expectedHash, got $actualHash"
    }
    Write-Step "SHA-256 matches ($actualHash)"

    # The hash is computed right after the Completed line; give the log a moment to catch up.
    $deadline = (Get-Date).AddSeconds(20)
    $logText = ''
    do {
        Start-Sleep -Milliseconds 400
        $latest = Get-ChildItem $logDir -Filter '*.log' -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($latest) { $logText = Get-Content $latest.FullName -Raw }
    } while ($logText -notmatch "SHA-256 of range\.bin: $actualHash" -and (Get-Date) -lt $deadline)

    if ($logText -notmatch 'Completed range\.bin') { throw 'Log has no "Completed range.bin" line.' }
    if ($logText -notmatch "SHA-256 of range\.bin: $actualHash") { throw 'Log has no matching SHA-256 line.' }
    Write-Step "log confirms completion and checksum"

    Save-Screenshot 'after-download.png'
    Write-Step 'PASS'
}
catch {
    $failure = $_
    Write-Host "[ui-smoke] FAILED: $($_.Exception.Message)"
    Save-Screenshot 'failure.png'
}
finally {
    Copy-Diagnostics
    Get-Process Kunai -ErrorAction SilentlyContinue | Stop-Process -Force
    if ($serverProcess -and -not $serverProcess.HasExited) {
        try { Stop-Process -Id $serverProcess.Id -Force -ErrorAction SilentlyContinue } catch { }
    }
}

if ($failure) { exit 1 }
exit 0
