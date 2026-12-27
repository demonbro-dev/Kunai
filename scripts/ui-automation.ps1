# Shared by the isolated UI runs. Each caller owns its package, process and evidence folder.
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing

Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class TransferDesktop
{
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, int x, int y, int delta, UIntPtr info);
}
"@
[TransferDesktop]::SetProcessDPIAware() | Out-Null

function Save-Screenshot([string]$file) {
    $rect = $root.Current.BoundingRectangle
    $bitmap = [Drawing.Bitmap]::new([int]$rect.Width, [int]$rect.Height)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen([int]$rect.X, [int]$rect.Y, 0, 0, $bitmap.Size)
        $bitmap.Save((Join-Path $ArtifactsDir $file), [Drawing.Imaging.ImageFormat]::Png)
    } finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

function Get-Control($value, [switch]$ByName) {
    $property = if ($ByName) { [System.Windows.Automation.AutomationElement]::NameProperty }
                else { [System.Windows.Automation.AutomationElement]::AutomationIdProperty }
    $condition = [System.Windows.Automation.PropertyCondition]::new($property, $value)
    Wait-Until $value { $root.FindFirst('Descendants', $condition) }
}

function Invoke-Control($control) {
    $control.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 600
}

function Press-Control($id) {
    Invoke-Control (Get-Control $id)
}

function Open-Section($name) {
    $control = Get-Control $name -ByName
    $control.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 650
}

function Expand-Panel($id) {
    $panel = (Get-Control $id).GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    if ($panel.Current.ExpandCollapseState -eq 'Collapsed') { $panel.Expand() }
    Start-Sleep -Milliseconds 450
}

function Toggle-Option($id) {
    (Get-Control $id).GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Start-Sleep -Milliseconds 300
}

function Get-TestProcess {
    Get-Process Kunai -ErrorAction SilentlyContinue | Where-Object Path -eq $exe
}

function Wait-Until($description, [scriptblock]$check) {
    $deadline = [DateTime]::UtcNow.AddSeconds(25)
    do {
        $result = & $check
        if ($result) { return $result }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $description"
}

function Start-TestWindow {
    Start-Process explorer.exe "shell:AppsFolder\$pfn!App"
    $script:p = Wait-Until 'test window' { Get-TestProcess | Where-Object MainWindowHandle -ne 0 }
    [TransferDesktop]::SetForegroundWindow($p.MainWindowHandle) | Out-Null
    $script:root = [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
    Get-Control NewMissionButton | Out-Null
}

function Submit-Links([string[]]$files) {
    Press-Control NewMissionButton
    $links = ($files | ForEach-Object { "$base/$_" }) -join "`n"
    (Get-Control NewUrisBox).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($links)
    Press-Control PrimaryButton
}

function Read-Missions($list) {
    $path = "$state/missions-$list.json"
    if (Test-Path $path) { Get-Content $path -Raw | ConvertFrom-Json }
}
