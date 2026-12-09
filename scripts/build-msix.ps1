#Requires -Version 5.1
<#
.SYNOPSIS
    Builds Kunai for the architecture of the current machine.

.DESCRIPTION
    Produces one of three package shapes:

      msix        single-architecture package for this machine (default)
      msixbundle  x86 + x64 + arm64 in one bundle
      msixupload  Store submission bundle (.msixupload)

    Packages are unsigned, so they cannot be installed by double-clicking. Use -Deploy to
    unpack and register instead, or sign the package with a trusted certificate.

.PARAMETER Configuration
    Debug (default) or Release. Release enables PublishTrimmed.

.PARAMETER PackageType
    msix (default), msixbundle, or msixupload.

.PARAMETER Deploy
    Unpack and register the result, replacing any existing install. Not valid for msixupload.

.EXAMPLE
    .\build-msix.ps1

.EXAMPLE
    .\build-msix.ps1 -Configuration Release -Deploy

.EXAMPLE
    .\build-msix.ps1 -PackageType msixbundle

.EXAMPLE
    .\build-msix.ps1 -Configuration Release -PackageType msixupload
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',

    [ValidateSet('msix', 'msixbundle', 'msixupload')]
    [string]$PackageType = 'msix',

    [switch]$Deploy
)

$ErrorActionPreference = 'Stop'

if ($Deploy -and $PackageType -eq 'msixupload') {
    throw 'msixupload is a Store artifact and cannot be deployed locally.'
}

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'Kunai\Kunai.csproj'

if (-not (Test-Path $project)) {
    throw "Project not found: $project"
}

# Map the host process architecture onto the Platform value the project expects.
$platform = switch ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture) {
    'X64' { 'x64' }
    'X86' { 'x86' }
    'Arm64' { 'ARM64' }
    default { throw "Unsupported architecture: $([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture)" }
}

Write-Host "Building $PackageType for $platform ($Configuration)" -ForegroundColor Cyan

$buildArgs = @(
    'build', $project
    '-c', $Configuration
    '-p:GenerateAppxPackageOnBuild=true'
)

switch ($PackageType) {
    'msix' {
        $buildArgs += @('-p:AppxPackageSigningEnabled=false', "-p:Platform=$platform")
    }
    'msixbundle' {
        $buildArgs += @(
            '-p:AppxPackageSigningEnabled=false'
            '-p:AppxBundle=Always'
            '-p:AppxBundlePlatforms=x86|x64|arm64'
        )
    }
    'msixupload' {
        # StoreUpload turns on a disposable signing certificate, but the target that creates it
        # is conditional, so the matching cleanup task ends up with an empty thumbprint and
        # fails with MSB4044. Disabling both halves keeps the pipeline consistent; the Store
        # re-signs the upload on submission anyway.
        $buildArgs += @(
            '-p:AppxBundle=Always'
            '-p:AppxBundlePlatforms=x86|x64|arm64'
            '-p:UapAppxPackageBuildMode=StoreUpload'
            '-p:GenerateTemporaryStoreCertificate=false'
            '-p:AppxPackageSigningEnabled=false'
            # The csproj sets AppxBundleAutoResourcePackageQualifiers=None so sideload packages
            # carry every language and scale inline. The Store expects split resource packages,
            # and None crashes the PRI indexer there (PRI175), so restore the SDK default.
            '-p:AppxBundleAutoResourcePackageQualifiers=Language|Scale|DXFeatureLevel'
            # The StoreUpload path goes through publish. Release sets PublishTrimmed, which
            # requires a self-contained output (NETSDK1102 otherwise).
            '-p:SelfContained=true'
        )
    }
}

& dotnet @buildArgs
if ($LASTEXITCODE -ne 0) {
    throw "Build failed with exit code $LASTEXITCODE."
}

# Locate the artefact this run produced. A single-platform build writes into bin\<Platform>\...
# and a bundle into AppPackages\; upload packages carry no configuration in their name, so
# "newest matching file" is what identifies this build's output.
$filter = switch ($PackageType) {
    'msix' { "*_${platform}_*.msix" }
    'msixbundle' { '*.msixbundle' }
    'msixupload' { '*.msixupload' }
}

$artifact = Get-ChildItem $root -Recurse -Filter $filter -File -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch '\\obj\\' } |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1

if (-not $artifact) {
    throw "Build succeeded but no $PackageType was found under $root."
}

Write-Host ''
Write-Host "Package : $($artifact.FullName)" -ForegroundColor Green
Write-Host ('Size    : {0:N1} MB' -f ($artifact.Length / 1MB))

if (-not $Deploy) {
    Write-Host ''
    if ($PackageType -eq 'msixupload') {
        Write-Host 'This is a Store submission artifact - upload it in Partner Center.' -ForegroundColor Yellow
    }
    else {
        Write-Host 'Unsigned packages cannot be installed by double-clicking.' -ForegroundColor Yellow
        Write-Host 'Re-run with -Deploy to unpack and register it instead.'
    }
    return
}

# Unpack and register. A bundle needs one extra level of extraction to reach a .msix.
$deployDir = Join-Path $env:LOCALAPPDATA 'Kunai\Deployed'
Remove-Item $deployDir -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Path $deployDir -Force | Out-Null

$inner = $artifact
if ($artifact.Extension -eq '.msixbundle') {
    Expand-Archive $artifact.FullName -DestinationPath $deployDir -Force
    $inner = Get-ChildItem $deployDir -Filter "*_${platform}_*.msix" -File | Select-Object -First 1
    if (-not $inner) {
        throw "The bundle does not contain a $platform package."
    }
}

$zip = Join-Path $deployDir 'package.zip'
Copy-Item $inner.FullName $zip -Force
Expand-Archive $zip -DestinationPath $deployDir -Force
Remove-Item $zip -Force

Get-AppxPackage -Name '*Kunai*' -ErrorAction SilentlyContinue | Remove-AppxPackage
Add-AppxPackage -Register (Join-Path $deployDir 'AppxManifest.xml')

# Read the family name back instead of hardcoding it: it is derived from Publisher, so it
# changes whenever the manifest switches between the local and the Store identity.
$pfn = (Get-AppxPackage -Name '*Kunai*' -ErrorAction SilentlyContinue |
    Select-Object -First 1).PackageFamilyName

Write-Host ''
Write-Host 'Registered. Launch with:' -ForegroundColor Green
if ($pfn) {
    Write-Host "  Start-Process explorer.exe 'shell:AppsFolder\$pfn!App'"
}
else {
    Write-Host '  (could not read the package family name)'
}
