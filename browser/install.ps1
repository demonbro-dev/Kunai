[CmdletBinding(DefaultParameterSetName = 'Install')]
param(
    [Parameter(ParameterSetName = 'Uninstall')][switch]$Uninstall,
    [Parameter(ParameterSetName = 'Build')][string]$BuildOnly
)

$ErrorActionPreference = 'Stop'
$hostId = 'dev.skarledd.kunai'
$registrations = 'Google\Chrome', 'Microsoft\Edge' | ForEach-Object {
    "HKCU:\Software\$_\NativeMessagingHosts\$hostId"
}
$managed = Join-Path $env:LOCALAPPDATA 'Packages\Skarledd.Kunai_t05qxqj0r0xz2\LocalState\BrowserBridge'
$folder = if ($BuildOnly) { [IO.Path]::GetFullPath($BuildOnly) } elseif (Test-Path (Join-Path $managed 'channel.txt')) {
    $managed
} else {
    Join-Path $env:LOCALAPPDATA 'Kunai\BrowserBridge'
}
$executable = Join-Path $folder 'Kunai.BrowserHost.exe'
$json = Join-Path $folder "$hostId.json"
$channel = Join-Path $folder 'channel.txt'

if ($Uninstall) {
    foreach ($key in $registrations) {
        if ((Test-Path -LiteralPath $key) -and (Get-Item -LiteralPath $key).GetValue('') -eq $json) {
            Remove-Item -LiteralPath $key
        }
    }
    if ($folder -eq $managed) {
        $task = 'Kunai BrowserBridge Cleanup ' + [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        $scheduler = New-Object -ComObject Schedule.Service
        $scheduler.Connect()
        $root = $scheduler.GetFolder('\')
        if ($root.GetTasks(0) | Where-Object Name -eq $task) {
            $root.DeleteTask($task, 0)
        }
    }
    foreach ($file in $json, $channel, $executable, (Join-Path $folder 'cleanup.txt')) {
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
    }
    Write-Output 'Kunai browser host removed. Restart Kunai to close the listener.'
    return
}

$compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
[IO.Directory]::CreateDirectory($folder) | Out-Null
$source = Join-Path $PSScriptRoot 'NativeHost.cs'
if (Test-Path -LiteralPath $source) {
    & $compiler /nologo /target:exe /optimize+ "/out:$executable" $source
    if ($LASTEXITCODE -ne 0) { throw 'Failed to build the Kunai browser host.' }
} else {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Kunai.BrowserHost.exe') -Destination $executable -Force
}

$manifest = [ordered]@{
    name = $hostId
    description = 'Kunai download manager'
    path = $executable
    type = 'stdio'
    allowed_origins = @('chrome-extension://phdbcghlejcoenoobgjimaaalimhocna/')
}
[IO.File]::WriteAllText($json, ($manifest | ConvertTo-Json))
if (-not (Test-Path -LiteralPath $channel)) {
    [IO.File]::WriteAllText($channel, [Guid]::NewGuid().ToString('N'))
}

if ($BuildOnly) { return }
foreach ($key in $registrations) {
    if (-not (Test-Path -LiteralPath $key)) { New-Item -Path $key -Force | Out-Null }
    Set-Item -LiteralPath $key -Value $json
}
Write-Output 'Kunai browser host installed. Restart Kunai and load the extension in Chrome or Edge.'
