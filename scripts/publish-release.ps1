#Requires -Version 7.0
# Run after building the Release msixupload and browser ZIPs. Omit -Publish for a local preview.
[CmdletBinding()]
param([switch]$Publish)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = Split-Path -Parent $PSScriptRoot
Push-Location $repo
try {
    $project = 'Kunai/Kunai.csproj'
    $version = ([xml](Get-Content $project -Raw)).SelectSingleNode('//Version').InnerText
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a three-part version.' }
    $tag = "v$version"
    $head = git rev-parse HEAD
    if ((git tag --list $tag) -and (git rev-list -1 "refs/tags/$tag") -ne $head) {
        throw "$tag already points to another commit."
    }

    $previous = git tag --merged HEAD --sort=-version:refname |
        Where-Object { $_ -cmatch '^v\d+\.\d+\.\d+$' -and [version]$_.Substring(1) -lt [version]$version } |
        Select-Object -First 1
    # Older versions were recorded only in the project file, before the first release tag.
    if (!$previous) {
        $changes = git log --first-parent --format=%H -G '<Version>' HEAD -- $project
        foreach ($commit in $changes) {
            $xml = [xml]((git show "${commit}:$project") -join "`n")
            $node = $xml.SelectSingleNode('//Version')
            if ($node -and $node.InnerText -ne $version) {
                $previous = $commit
                break
            }
        }
    }
    if (!$previous -and (git rev-parse --is-shallow-repository) -eq 'true') {
        throw 'Fetch more history to locate the previous version.'
    }
    $range = if ($previous) { "$previous..HEAD" } else { 'HEAD' }
    $entries = @(git -c i18n.logOutputEncoding=utf-8 log --reverse --format='- %h %s' $range)
    if (!$entries.Count) { throw 'No commits found for the changelog.' }

    $uploads = @(Get-ChildItem Kunai/AppPackages -Recurse -File -Filter "Kunai_${version}.0_*.msixupload" |
        Where-Object { $_.Name -notmatch '_Debug' })
    if ($uploads.Count -ne 1) {
        throw "Expected one Store upload for $tag, found $($uploads.Count)."
    }

    # StoreUpload rebuilds AppPackages. Use the exact bundle verified inside the upload.
    $upload = $uploads[0].FullName
    $archive = [IO.Compression.ZipFile]::OpenRead($upload)
    try {
        $bundles = @($archive.Entries | Where-Object { $_.Name -like '*.msixbundle' })
        if ($bundles.Count -ne 1 -or $bundles[0].Name -notlike "Kunai_${version}.0_*" -or
            $bundles[0].Name -match '_Debug' -or !$bundles[0].Length) {
            throw "Expected one non-empty Release bundle for $tag inside $upload."
        }
        $output = New-Item -ItemType Directory -Force -Path "artifacts/release/$version"
        $bundle = Join-Path $output.FullName $bundles[0].Name
        [IO.Compression.ZipFileExtensions]::ExtractToFile($bundles[0], $bundle, $true)
    } finally {
        $archive.Dispose()
    }
    $folder = "artifacts/browser/$version"
    $assets = @(
        $bundle
        $upload
        "$folder/Kunai-BrowserBridge-$version.zip"
        "$folder/Kunai-Extension-$version.zip"
    )
    foreach ($asset in $assets) {
        if (!(Get-Item -LiteralPath $asset).Length) { throw "Empty asset: $asset" }
    }
    $notes = "$folder/Changelog.md"
    @('## Changelog', '') + $entries | Set-Content $notes -Encoding utf8
    Write-Host "$tag ($range)"
    Get-Content $notes
    $assets | ForEach-Object { Write-Host (Split-Path $_ -Leaf) }
    if ($Publish) {
        gh release create $tag --target $head --title $tag --notes-file $notes @assets
        if ($LASTEXITCODE) { throw "Failed to publish $tag." }
    }
} finally {
    Pop-Location
}
