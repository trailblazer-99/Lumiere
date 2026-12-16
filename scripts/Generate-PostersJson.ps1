param(
    [string]$OutputPath = "V:\Projects\Lumiere\website\posters.json",
    [string]$AppSettingsPath = "V:\Projects\Lumiere\appsettings.json"
)

$ErrorActionPreference = "Stop"

$proxyUrl = $env:LUMIERE_PROXY_URL
$proxyToken = $env:LUMIERE_PROXY_TOKEN

if ([string]::IsNullOrWhiteSpace($proxyUrl) -and (Test-Path $AppSettingsPath)) {
    $cfg = Get-Content $AppSettingsPath -Raw | ConvertFrom-Json
    $proxyUrl = $cfg.ProxyBaseUrl
    $proxyToken = $cfg.ProxyAppToken
}

if ([string]::IsNullOrWhiteSpace($proxyUrl) -or [string]::IsNullOrWhiteSpace($proxyToken)) {
    Write-Output "Skipping posters.json refresh (no Azure LumiereProxy config found)."
    exit 0
}

$base = $proxyUrl.TrimEnd('/')
$headers = @{
    "X-Lumiere-App-Token" = $proxyToken
    "Accept" = "application/json"
}

function Convert-Entry($raw, [string]$type) {
    $title = if ($raw.title) { $raw.title } else { $raw.name }
    $rawDate = if ($raw.release_date) { $raw.release_date } else { $raw.first_air_date }
    $year = if ($rawDate -and $rawDate.Length -ge 4) { $rawDate.Substring(0, 4) } else { "" }
    $rating = if ($raw.vote_average -and [double]$raw.vote_average -gt 0) { [math]::Round([double]$raw.vote_average, 1).ToString("0.0") } else { $null }
    $subParts = @()
    if ($year) { $subParts += $year }
    if ($rating) { $subParts += "★ $rating" }

    return [ordered]@{
        id = "$type-$($raw.id)"
        tmdbId = [int]$raw.id
        mediaType = $type
        title = $title
        subtitle = ($subParts -join " • ")
        year = $year
        rating = $rating
        overview = $raw.overview
        posterUrl = if ($raw.poster_path) { "https://image.tmdb.org/t/p/w500$($raw.poster_path)" } else { $null }
        backdropUrl = if ($raw.backdrop_path) { "https://image.tmdb.org/t/p/w1280$($raw.backdrop_path)" } else { $null }
        logoUrl = $null
        durationText = if ($type -eq "tv") { "00:44:20" } else { "02:14:00" }
    }
}

$moviesResp = Invoke-RestMethod -Uri "$base/tmdb/trending/movie/week?language=en-US" -Headers $headers -TimeoutSec 20
$tvResp = Invoke-RestMethod -Uri "$base/tmdb/trending/tv/week?language=en-US" -Headers $headers -TimeoutSec 20

$movies = @($moviesResp.results | Where-Object { $_.poster_path } | Select-Object -First 12 | ForEach-Object { Convert-Entry $_ "movie" })
$tvShows = @($tvResp.results | Where-Object { $_.poster_path } | Select-Object -First 12 | ForEach-Object { Convert-Entry $_ "tv" })

$featuredHero = if ($movies.Count -gt 0) { $movies[0] } else { $null }
if ($featuredHero) {
    try {
        $det = Invoke-RestMethod -Uri "$base/tmdb/movie/$($featuredHero.tmdbId)?append_to_response=images,videos&include_image_language=en,null" -Headers $headers -TimeoutSec 15
        if ($det.images.logos -and $det.images.logos.Count -gt 0) {
            $featuredHero.logoUrl = "https://image.tmdb.org/t/p/w500$($det.images.logos[0].file_path)"
        }
        $yt = @($det.videos.results | Where-Object { $_.site -eq "YouTube" }) | Select-Object -First 1
        if ($yt) { $featuredHero.trailerKey = $yt.key }
    } catch { }
}

$visionsStill = $null
try {
    $epDet = Invoke-RestMethod -Uri "$base/tmdb/tv/114478?append_to_response=images&include_image_language=en,null" -Headers $headers -TimeoutSec 15
    $s1 = Invoke-RestMethod -Uri "$base/tmdb/tv/114478/season/1" -Headers $headers -TimeoutSec 15
    $ep8 = $s1.episodes | Where-Object { $_.episode_number -eq 8 } | Select-Object -First 1
    $visionsStill = [ordered]@{
        showTitle = $epDet.name
        posterUrl = if ($epDet.poster_path) { "https://image.tmdb.org/t/p/w500$($epDet.poster_path)" } else { $null }
        logoUrl = if ($epDet.images.logos -and $epDet.images.logos.Count -gt 0) { "https://image.tmdb.org/t/p/w500$($epDet.images.logos[0].file_path)" } else { $null }
        stillUrl = if ($ep8.still_path) { "https://image.tmdb.org/t/p/w500$($ep8.still_path)" } else { $null }
        episodeLabel = "Season 1 Episode $($ep8.episode_number) • $($ep8.name)"
        overview = $ep8.overview
    }
} catch { }

$payload = [ordered]@{
    connected = $true
    source = "azure-lumiereproxy-snapshot"
    generatedAtUtc = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
    featuredHero = $featuredHero
    movies = $movies
    tvShows = $tvShows
    sampleEpisode = $visionsStill
}

$json = $payload | ConvertTo-Json -Depth 8
[System.IO.File]::WriteAllText($OutputPath, $json, [System.Text.Encoding]::UTF8)
Write-Output "Generated $OutputPath with $($movies.Count) movies and $($tvShows.Count) TV shows (zero secrets embedded)."
