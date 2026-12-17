param(
    [string]$ChangelogPath = "CHANGELOG.md",
    [string]$OutputPath = "deploy\releases.json",
    [string]$Version = "",
    [string]$ReleaseTag = "",
    [string]$BundleUrl = "",
    [string]$BundleSizeMb = "",
    [string]$Sha256 = "",
    [string]$ReleaseDate = "",
    [string]$Repository = "trailblazer-99/Lumiere",
    [switch]$IncludeGitHubApi
)

$ErrorActionPreference = "Stop"

function Parse-Changelog {
    param([string]$Path)

    $entries = New-Object System.Collections.ArrayList
    if (-not (Test-Path $Path)) {
        return @()
    }

    $lines = Get-Content -Path $Path -Encoding UTF8
    $current = $null
    $currentGroup = $null

    foreach ($line in $lines) {
        if ($line -match '^##\s+\[(?<ver>[^\]]+)\](?:\s*-\s*(?<date>\d{4}-\d{2}-\d{2}))?') {
            if ($current) {
                if ($currentGroup) { $null = $current.sections.Add($currentGroup); $currentGroup = $null }
                $null = $entries.Add($current)
            }
            $ver = $Matches['ver'].Trim()
            $dt = if ($Matches['date']) { $Matches['date'].Trim() } else { "" }
            $current = [ordered]@{
                version  = $ver
                date     = $dt
                sections = New-Object System.Collections.ArrayList
            }
            continue
        }

        if (-not $current) { continue }

        if ($line -match '^###\s+(?<sec>.+)$') {
            if ($currentGroup) { $null = $current.sections.Add($currentGroup) }
            $currentGroup = [ordered]@{
                heading = $Matches['sec'].Trim()
                items   = New-Object System.Collections.ArrayList
            }
            continue
        }

        if ($line -match '^\s*-\s+(?<item>.+)$') {
            if (-not $currentGroup) {
                $currentGroup = [ordered]@{
                    heading = "Changes"
                    items   = New-Object System.Collections.ArrayList
                }
            }
            $cleanItem = ($Matches['item'] -replace '\*\*', '' -replace '`', '').Trim()
            $null = $currentGroup.items.Add($cleanItem)
        }
    }

    if ($current) {
        if ($currentGroup) { $null = $current.sections.Add($currentGroup) }
        $null = $entries.Add($current)
    }

    return @($entries)
}

$changelogEntries = @(Parse-Changelog -Path $ChangelogPath)

$effectiveDate = if (-not [string]::IsNullOrWhiteSpace($ReleaseDate)) {
    $ReleaseDate
} else {
    (Get-Date).ToUniversalTime().ToString("yyyy-MM-dd")
}

$releasesList = New-Object System.Collections.ArrayList

if ($IncludeGitHubApi) {
    try {
        $headers = @{
            "Accept"     = "application/vnd.github+json"
            "User-Agent" = "LumiereMediaPlayer-ReleaseFeed/1.0"
        }
        if (-not [string]::IsNullOrWhiteSpace($env:GITHUB_TOKEN)) {
            $headers["Authorization"] = "Bearer $($env:GITHUB_TOKEN)"
        }
        $apiReleases = Invoke-RestMethod -Uri "https://api.github.com/repos/$Repository/releases?per_page=10" -Headers $headers -TimeoutSec 10
        foreach ($rel in $apiReleases) {
            $bundleAsset = $rel.assets | Where-Object { $_.name -like "*.msixbundle" } | Select-Object -First 1
            $cerAsset = $rel.assets | Where-Object { $_.name -like "*.cer" } | Select-Object -First 1
            $tagStr = [string]$rel.tag_name
            $verClean = ($tagStr -replace '^v', '' -replace '-(test|beta)$', '')
            $matchingChangelog = $changelogEntries | Where-Object { $_.version -eq $verClean } | Select-Object -First 1

            $sizeStr = if ($bundleAsset) { "$([math]::Round($bundleAsset.size / 1MB, 1)) MB" } else { "" }
            $pubDate = if ($rel.published_at) { ([DateTimeOffset]$rel.published_at).UtcDateTime.ToString("yyyy-MM-dd") } else { "" }

            $null = $releasesList.Add([ordered]@{
                tag          = $tagStr
                version      = $verClean
                name         = [string]$rel.name
                date         = $pubDate
                prerelease   = [bool]$rel.prerelease
                htmlUrl      = [string]$rel.html_url
                bundleUrl    = if ($bundleAsset) { [string]$bundleAsset.browser_download_url } else { [string]$rel.html_url }
                bundleName   = if ($bundleAsset) { [string]$bundleAsset.name } else { "" }
                bundleSize   = $sizeStr
                downloadCount = [int](($rel.assets | Measure-Object -Property download_count -Sum).Sum)
                cerUrl       = if ($cerAsset) { [string]$cerAsset.browser_download_url } else { "https://trailblazer-99.github.io/Lumiere/LumiereMediaPlayer.cer" }
                sections     = if ($matchingChangelog) { $matchingChangelog.sections } else { @() }
                body         = [string]$rel.body
            })
        }
    } catch {
        Write-Warning "GitHub Releases API lookup skipped: $($_.Exception.Message)"
    }
}

if (-not [string]::IsNullOrWhiteSpace($Version)) {
    $normTag = if (-not [string]::IsNullOrWhiteSpace($ReleaseTag)) { $ReleaseTag } else { "v$Version" }
    $existingIdx = -1
    for ($i = 0; $i -lt $releasesList.Count; $i++) {
        if ($releasesList[$i].tag -eq $normTag -or $releasesList[$i].version -eq $Version) {
            $existingIdx = $i
            break
        }
    }

    $matchingLog = $changelogEntries | Where-Object { $_.version -eq $Version } | Select-Object -First 1
    if (-not $matchingLog) {
        $matchingLog = $changelogEntries | Where-Object { $_.version -eq "Unreleased" } | Select-Object -First 1
    }

    $sizeDisplay = if (-not [string]::IsNullOrWhiteSpace($BundleSizeMb)) { "$BundleSizeMb MB" } else { "" }
    $currentObj = [ordered]@{
        tag           = $normTag
        version       = $Version
        name          = "Lumière Media Player v$Version"
        date          = $effectiveDate
        prerelease    = ($normTag -match '-(test|beta)\b')
        htmlUrl       = "https://github.com/$Repository/releases/tag/$normTag"
        bundleUrl     = if ($BundleUrl) { $BundleUrl } else { "https://github.com/$Repository/releases/latest" }
        bundleName    = if ($BundleUrl) { [System.IO.Path]::GetFileName($BundleUrl) } else { "" }
        bundleSize    = $sizeDisplay
        sha256        = $Sha256
        downloadCount = if ($existingIdx -ge 0) { $releasesList[$existingIdx].downloadCount } else { 0 }
        cerUrl        = "https://trailblazer-99.github.io/Lumiere/LumiereMediaPlayer.cer"
        sections      = if ($matchingLog) { $matchingLog.sections } else { @() }
    }

    if ($existingIdx -ge 0) {
        $releasesList[$existingIdx] = $currentObj
    } else {
        $releasesList.Insert(0, $currentObj)
    }
}

$payload = [ordered]@{
    repository     = $Repository
    generatedAtUtc = (Get-Date).ToUniversalTime().ToString("o")
    latestVersion  = if ($releasesList.Count -gt 0) { $releasesList[0].version } elseif (-not [string]::IsNullOrWhiteSpace($Version)) { $Version } else { "1.0.1.156" }
    changelog      = $changelogEntries
    releases       = @($releasesList)
}

$resolvedOut = [System.IO.Path]::GetFullPath($OutputPath)
$outDir = Split-Path -Parent $resolvedOut
if (-not [string]::IsNullOrWhiteSpace($outDir) -and -not (Test-Path $outDir)) {
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
}

$utf8NoBom = New-Object System.Text.UTF8Encoding $false
$json = $payload | ConvertTo-Json -Depth 8
[System.IO.File]::WriteAllText($resolvedOut, $json, $utf8NoBom)
Write-Host "Generated $resolvedOut with $(@($releasesList).Count) release(s) and $(@($changelogEntries).Count) changelog section(s)."
