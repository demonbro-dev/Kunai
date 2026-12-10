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

# Every package shape is supposed to carry both UI languages inline. The packaging pipeline can
# lose zh-CN without failing: it splits the strings into language resource packages and then
# filters those out, leaving an English-only package and a green build. So inspect the finished
# artefacts rather than trusting the log.
function Assert-PackageLanguages {
    param(
        [Parameter(Mandatory)][string]$PackagePath
    )

    $work = Join-Path $env:TEMP ('kunai-verify-' + [System.Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $work -Force | Out-Null

    try {
        $source = Get-Item $PackagePath
        $bundleDir = Join-Path $work 'outer'

        if ($source.Extension -in '.msixupload', '.msixbundle') {
            Copy-Item $source.FullName (Join-Path $work 'outer.zip') -Force
            Expand-Archive (Join-Path $work 'outer.zip') -DestinationPath $bundleDir -Force

            # A .msixupload wraps the bundle, so there is one more level to unpack.
            $innerBundle = Get-ChildItem $bundleDir -Filter '*.msixbundle' -Recurse -File -ErrorAction SilentlyContinue |
                Select-Object -First 1
            if ($innerBundle) {
                Copy-Item $innerBundle.FullName (Join-Path $work 'inner-bundle.zip') -Force
                $bundleDir = Join-Path $work 'bundle'
                Expand-Archive (Join-Path $work 'inner-bundle.zip') -DestinationPath $bundleDir -Force
            }
        }
        else {
            New-Item -ItemType Directory -Path $bundleDir -Force | Out-Null
            Copy-Item $source.FullName (Join-Path $bundleDir $source.Name) -Force
        }

        # Debug bundles name their payload Kunai_<version>_x64_Debug.msix, so the architecture is
        # matched anywhere before the extension rather than at the end of the file name.
        $applications = @(Get-ChildItem $bundleDir -Filter '*.msix' -File |
            Where-Object { $_.Name -match '_(x86|x64|arm64)[_.]' })
        if ($applications.Count -eq 0) {
            throw "No application package found in $($source.Name); cannot verify the languages."
        }

        foreach ($application in $applications) {
            $architecture = [regex]::Match($application.Name, '_(x86|x64|arm64)[_.]').Groups[1].Value
            $expanded = Join-Path $work "expanded-$architecture"
            Copy-Item $application.FullName (Join-Path $work "$architecture.zip") -Force
            Expand-Archive (Join-Path $work "$architecture.zip") -DestinationPath $expanded -Force

            $manifestPath = Join-Path $expanded 'AppxManifest.xml'
            $priPath = Join-Path $expanded 'resources.pri'
            if (-not (Test-Path $manifestPath) -or -not (Test-Path $priPath)) {
                throw "$($application.Name) is missing AppxManifest.xml or resources.pri."
            }

            $manifest = [System.IO.File]::ReadAllText($manifestPath)
            # PRI strings are UTF-16, so decode the bytes instead of searching for ASCII.
            $pri = [System.Text.Encoding]::Unicode.GetString([System.IO.File]::ReadAllBytes($priPath))
            $inManifest = $manifest -match 'Language\s*=\s*"zh-CN"'
            $inPri = $pri -match 'zh-CN'

            if (-not ($inManifest -and $inPri)) {
                throw ("$($application.Name) lost its Chinese UI: manifest declares zh-CN = $inManifest, " +
                    "resources.pri contains zh-CN = $inPri. Check AppxBundleAutoResourcePackageQualifiers - " +
                    'adding "Language" to the split qualifiers makes the packaging targets drop the ' +
                    'language resource packages they just created.')
            }

            Write-Host "  $architecture : EN-US + zh-CN present" -ForegroundColor Green
        }
    }
    finally {
        Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
    }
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

        if ($Configuration -eq 'Release') {
            # Packaging publishes under the hood, and Release turns on PublishTrimmed, which the
            # SDK refuses for a framework-dependent output (NETSDK1102).
            $buildArgs += '-p:SelfContained=true'
        }
    }
    'msixbundle' {
        $buildArgs += @(
            '-p:AppxPackageSigningEnabled=false'
            '-p:AppxBundle=Always'
            '-p:AppxBundlePlatforms=x86|x64|arm64'
        )

        if ($Configuration -eq 'Release') {
            # Packaging publishes under the hood, and Release turns on PublishTrimmed, which the
            # SDK refuses for a framework-dependent output (NETSDK1102). Debug stays
            # framework-dependent, which keeps that bundle small.
            $buildArgs += '-p:SelfContained=true'
        }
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
            # The StoreUpload path goes through publish. Release sets PublishTrimmed, which
            # requires a self-contained output (NETSDK1102 otherwise).
            '-p:SelfContained=true'
        )
        # No AppxBundleAutoResourcePackageQualifiers override on purpose: the csproj already
        # sets "Scale|DXFeatureLevel" for this build mode, which keeps both UI languages inline.
        # Putting "Language" back into that list is what made the upload English-only - the
        # strings move into language resource packages that the packaging targets then discard.
    }
}

& dotnet @buildArgs
if ($LASTEXITCODE -ne 0) {
    throw "Build failed with exit code $LASTEXITCODE."
}

# Locate the artefact this run produced. A single-platform build writes under bin\, a bundle into
# AppPackages\; upload packages carry no configuration in their name, so "newest matching file" is
# what identifies this build's output.
#
# The name has to be matched loosely: a Release single-platform package is named
# Kunai_1.0.0.0_x64.msix while Debug calls itself Kunai_1.0.0.0_x64_Debug.msix, so a pattern that
# insists on "..._x64_..." misses the Release one and silently picks up a stale Debug package from
# an earlier run. The configuration filter below is what actually separates the two.
$artifact = Get-ChildItem $root -Recurse -File -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch '\\obj\\' } |
    Where-Object {
        ($PackageType -eq 'msix' -and $_.Extension -eq '.msix' -and $_.Name -match "_${platform}[_.]") -or
        ($PackageType -eq 'msixbundle' -and $_.Extension -eq '.msixbundle') -or
        ($PackageType -eq 'msixupload' -and $_.Extension -eq '.msixupload')
    } |
    Where-Object { if ($Configuration -eq 'Debug') { $_.Name -match '_Debug' } else { $_.Name -notmatch '_Debug' } } |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1

if (-not $artifact) {
    throw "Build succeeded but no $PackageType was found under $root."
}

Write-Host ''
Write-Host "Package : $($artifact.FullName)" -ForegroundColor Green
Write-Host ('Size    : {0:N1} MB' -f ($artifact.Length / 1MB))

Write-Host 'Languages:' -ForegroundColor Cyan
Assert-PackageLanguages -PackagePath $artifact.FullName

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
