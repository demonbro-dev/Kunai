#Requires -Version 7.0
# Build the real app and its external helper under a separate identity. Merely editing
# AppxManifest.xml after packaging would leave the production registry paths in the helper.
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$stage = Join-Path $repo "artifacts/ui-build-$([guid]::NewGuid().ToString('N'))"
$files = git -C $repo ls-files --cached --others --exclude-standard -- Kunai browser/BridgeSetup.cs browser/NativeHost.cs THIRD-PARTY-NOTICES.txt
if ($LASTEXITCODE) { throw 'Unable to enumerate project files.' }
foreach ($file in $files) {
    $target = Join-Path $stage $file
    [IO.Directory]::CreateDirectory((Split-Path $target)) | Out-Null
    Copy-Item -LiteralPath (Join-Path $repo $file) -Destination $target
}

$replacements = @{
    'Skarledd.Kunai' = 'Skarledd.KunaiFullTest'
    'dev.skarledd.kunai' = 'dev.kunaifulltest.bridge'
    '"Kunai", "BrowserBridge"' = '"KunaiFullTest", "BrowserBridge"'
    'Kunai BrowserBridge Cleanup' = 'KunaiFullTest BrowserBridge Cleanup'
    '"Kunai.BridgeSetup."' = '"KunaiFullTest.BridgeSetup."'
    '8B7F1A2C-3D4E-4F5A-9B6C-7D8E9F0A1B2C' = [guid]::NewGuid().ToString()
    'e68b736a-41bf-4de0-8ae3-d3f24e694ab4' = [guid]::NewGuid().ToString()
}
foreach ($file in 'Kunai/Package.appxmanifest', 'Kunai/Infrastructure/BridgeMaintenance.cs', 'browser/BridgeSetup.cs', 'browser/NativeHost.cs') {
    $path = Join-Path $stage $file
    $text = Get-Content $path -Raw
    foreach ($entry in $replacements.GetEnumerator()) {
        $text = $text.Replace($entry.Key, $entry.Value)
    }
    if ($text -match 'Skarledd\.Kunai(?!FullTest)|dev\.skarledd\.kunai|"Kunai", "BrowserBridge"|Kunai BrowserBridge Cleanup') {
        throw "Production identity found in $file."
    }
    Set-Content $path $text -NoNewline
}
dotnet build "$stage/Kunai/Kunai.csproj" -c Debug -p:Platform=x64 -p:GenerateAppxPackageOnBuild=true -p:AppxPackageSigningEnabled=false
if ($LASTEXITCODE) { throw 'Fixture build failed.' }
$packages = @(Get-ChildItem "$stage/Kunai/AppPackages" -Recurse -Filter '*_x64_Debug.msix')
if ($packages.Count -ne 1) { throw 'Expected exactly one isolated x64 package.' }
Copy-Item $packages[0].FullName "$repo/artifacts/KunaiFullTest.msix" -Force
