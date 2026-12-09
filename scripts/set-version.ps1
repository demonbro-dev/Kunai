#Requires -Version 5.1
<#
.SYNOPSIS
    Show or change the Kunai version.

.DESCRIPTION
    The version is declared in two places that must agree:

      Kunai\Kunai.csproj          <Version>1.0.0</Version>
      Kunai\Package.appxmanifest  <Identity ... Version="1.0.0.0" />

    The build fails when they drift (the VerifyPackageVersion target in the csproj), so this
    script updates both at once. The manifest always gets a fourth part of 0.

.PARAMETER Version
    New version in three parts, for example 1.2.0. Omit it to print what is currently set.

.PARAMETER DryRun
    Print the changes without writing anything.

.EXAMPLE
    .\set-version.ps1

.EXAMPLE
    .\set-version.ps1 1.2.0

.EXAMPLE
    .\set-version.ps1 1.2.0 -DryRun
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [string]$Version,

    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$csprojPath = Join-Path $root 'Kunai\Kunai.csproj'
$manifestPath = Join-Path $root 'Kunai\Package.appxmanifest'

foreach ($path in @($csprojPath, $manifestPath)) {
    if (-not (Test-Path $path)) {
        throw "Not found: $path"
    }
}

$csprojText = Get-Content $csprojPath -Raw
$manifestText = Get-Content $manifestPath -Raw

# The Identity element spans several lines in the manifest, hence Singleline.
$csprojPattern = '<Version>([^<]+)</Version>'
$manifestPattern = '<Identity\s[^>]*?Version="([^"]+)"'

$currentCsproj = [regex]::Match($csprojText, $csprojPattern).Groups[1].Value
$currentManifest = [regex]::Match($manifestText, $manifestPattern, 'Singleline').Groups[1].Value

if (-not $currentCsproj -or -not $currentManifest) {
    throw 'Could not read the current version from the project or the manifest.'
}

if (-not $Version) {
    Write-Host 'Current version' -ForegroundColor Cyan
    Write-Host "  Kunai.csproj          $currentCsproj"
    Write-Host "  Package.appxmanifest  $currentManifest"
    Write-Host ''
    Write-Host 'Pass a version to change it, e.g. set-version.ps1 1.2.0'
    return
}

# Three numeric parts, each within what the manifest schema allows (0-65535).
if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    throw "Version '$Version' must be three numeric parts, e.g. 1.2.0."
}

foreach ($part in $Version.Split('.')) {
    $value = 0
    if (-not [int]::TryParse($part, [ref]$value) -or $value -lt 0 -or $value -gt 65535) {
        throw "Version part '$part' must be an integer between 0 and 65535."
    }
}

$newManifestVersion = "$Version.0"

Write-Host 'Version change' -ForegroundColor Cyan
Write-Host "  Kunai.csproj          $currentCsproj -> $Version"
Write-Host "  Package.appxmanifest  $currentManifest -> $newManifestVersion"

if ($DryRun) {
    Write-Host ''
    Write-Host 'Dry run - nothing was written.' -ForegroundColor Yellow
    return
}

# Write back with the same byte-order-mark state the file already had. The manifest picks up a
# BOM during packaging, and dropping it here would show up as a spurious diff on the next build.
function Write-PreservingBom {
    param([string]$Path, [string]$Text, [string]$OldText)

    $bytes = [System.IO.File]::ReadAllBytes($Path)
    $hadBom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF

    # Keep the original line endings: Get-Content -Raw leaves them alone, but a file that used
    # CRLF must not be flattened to LF by the round trip.
    if ($OldText -match "`r`n") {
        $Text = $Text -replace "(?<!`r)`n", "`r`n"
    }

    [System.IO.File]::WriteAllText($Path, $Text, (New-Object System.Text.UTF8Encoding($hadBom)))
}

$newCsprojText = [regex]::Replace($csprojText, $csprojPattern, "<Version>$Version</Version>")

# The Identity tag is multi-line and carries other attributes, so splice only the version value
# rather than rewriting the whole element.
$newManifestText = [regex]::Replace(
    $manifestText,
    '(<Identity\s[^>]*?Version=")[^"]+(")',
    { param($m) $m.Groups[1].Value + $newManifestVersion + $m.Groups[2].Value },
    'Singleline')

Write-PreservingBom -Path $csprojPath -Text $newCsprojText -OldText $csprojText
Write-PreservingBom -Path $manifestPath -Text $newManifestText -OldText $manifestText

$verifyCsproj = [regex]::Match((Get-Content $csprojPath -Raw), $csprojPattern).Groups[1].Value
$verifyManifest = [regex]::Match((Get-Content $manifestPath -Raw), $manifestPattern, 'Singleline').Groups[1].Value

if ($verifyCsproj -ne $Version -or $verifyManifest -ne $newManifestVersion) {
    throw "Write verification failed: csproj=$verifyCsproj manifest=$verifyManifest"
}

Write-Host ''
Write-Host 'Updated. Review with git diff, then rebuild.' -ForegroundColor Green
