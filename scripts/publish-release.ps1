#Requires -Version 7.0
# Run after both builds. Omit -Publish to preview the notes and asset list locally.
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

    $bundles = @(Get-ChildItem Kunai/AppPackages -Recurse -File -Filter '*.msixbundle' |
        Where-Object { $_.Name -like "Kunai_${version}.0_*" -and $_.Name -notmatch '_Debug' })
    if ($bundles.Count -ne 1) { throw "Expected one Release bundle for $tag, found $($bundles.Count)." }
    $folder = "artifacts/browser/$version"
    $assets = @(
        $bundles[0].FullName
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
