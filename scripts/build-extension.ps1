#Requires -Version 7.0
[CmdletBinding()]
param(
    [switch]$ZipOnly,
    [string]$KeyPath = "$env:LOCALAPPDATA\Kunai\Signing\extension.pem",
    [string]$BrowserPath = "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$browser = Join-Path $repo 'browser'
$source = Join-Path $browser 'extension'
$manifest = Get-Content "$source/manifest.json" -Raw | ConvertFrom-Json
$project = [xml](Get-Content "$repo/Kunai/Kunai.csproj" -Raw)
$version = $project.SelectSingleNode('//Version').InnerText
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a three-part app version.' }

# The ZIP uses the checked-in public key. Only local CRX signing needs the private key.
$public = [Convert]::FromBase64String($manifest.key)
if (!$ZipOnly) {
    $key = (Resolve-Path -LiteralPath $KeyPath).Path
    $rsa = [Security.Cryptography.RSA]::Create()
    try {
        $rsa.ImportFromPem([IO.File]::ReadAllText($key))
        if ([Convert]::ToBase64String($rsa.ExportSubjectPublicKeyInfo()) -cne $manifest.key) {
            throw 'Signing key does not match manifest.json.'
        }
    } finally {
        $rsa.Dispose()
    }
}
$digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($public))
$id = -join ($digest[0..31] | ForEach-Object { [char](97 + [Convert]::ToInt32([string]$_, 16)) })
foreach ($file in 'install.ps1', 'NativeHost.cs') {
    if (!(Get-Content "$browser/$file" -Raw).Contains("chrome-extension://$id/")) {
        throw "Unexpected extension ID in $file."
    }
}

$out = Join-Path $repo "artifacts/browser/$version"
$stage = Join-Path $out ([Guid]::NewGuid().ToString('N'))
$ext = Join-Path $stage 'extension'
$bridge = Join-Path $stage 'bridge'
New-Item -ItemType Directory -Path $ext, $bridge -Force | Out-Null
try {
    # Stage only runtime assets. Browser profiles, private keys and channel IDs stay local.
    $files = 'manifest.json', 'icon.png', 'popup.css', 'popup.html', 'popup.js', 'rules.mjs',
        'worker.js', '_locales/en/messages.json', '_locales/zh_CN/messages.json'
    foreach ($file in $files) {
        $target = Join-Path $ext $file
        [IO.Directory]::CreateDirectory((Split-Path $target)) | Out-Null
        Copy-Item -LiteralPath "$source/$file" -Destination $target
    }
    if ($manifest.version -ne $version) {
        $manifest.version = $version
        $manifest | ConvertTo-Json -Depth 20 | Set-Content "$ext/manifest.json" -Encoding utf8
    }
    [IO.Compression.ZipFile]::CreateFromDirectory($ext, "$stage/extension.zip")
    if (!$ZipOnly) {
        $arguments = @(
            "--user-data-dir=""$stage\profile"""
            "--pack-extension=""$ext"""
            "--pack-extension-key=""$key"""
            '--no-first-run'
        )
        $process = Start-Process -FilePath $BrowserPath -ArgumentList $arguments -PassThru -WindowStyle Hidden
        if (!$process.WaitForExit(30000) -or $process.ExitCode -ne 0) {
            throw 'Browser failed to pack the extension.'
        }
        $bytes = [IO.File]::ReadAllBytes("$stage/extension.crx")
        if ([Text.Encoding]::ASCII.GetString($bytes, 0, 4) -ne 'Cr24' -or [BitConverter]::ToUInt32($bytes, 4) -ne 3) {
            throw 'Expected CRX3 output.'
        }
    }
    # Stamp the staged source so future desktop releases need only one version bump.
    Copy-Item "$browser/install.ps1" $stage
    $sourceText = Get-Content "$browser/NativeHost.cs" -Raw
    $sourceText -replace 'AssemblyVersion\("[\d.]+"\)', "AssemblyVersion(""$version.0"")" |
        Set-Content "$stage/NativeHost.cs"
    & "$stage/install.ps1" -BuildOnly "$stage/host"
    $hostExe = Get-Item "$stage/host/Kunai.BrowserHost.exe"
    if ($hostExe.VersionInfo.FileVersion -ne "$version.0") { throw 'Unexpected browser host version.' }
    Copy-Item $hostExe.FullName, "$browser/install.ps1", "$browser/uninstall.ps1", "$browser/README.md" -Destination $bridge
    [IO.Compression.ZipFile]::CreateFromDirectory($bridge, "$stage/bridge.zip")
    Copy-Item "$stage/extension.zip" "$out/Kunai-Extension-$version.zip" -Force
    if (!$ZipOnly) {
        Copy-Item "$stage/extension.crx" "$out/Kunai-Extension-$version.crx" -Force
    }
    Copy-Item "$stage/bridge.zip" "$out/Kunai-BrowserBridge-$version.zip" -Force
    Write-Output "Built $version for $id in $out"
} finally {
    if ((Split-Path $stage -Parent) -eq $out -and (Split-Path $stage -Leaf) -match '^[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
