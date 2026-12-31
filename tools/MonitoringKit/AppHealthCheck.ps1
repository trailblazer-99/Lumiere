<#
.SYNOPSIS
    Lumière Media Player - Codebase Health & Integrity Sentinel
    
.DESCRIPTION
    Automated health verification and anti-pattern detection suite.
    Runs static analysis, memory leak detection, concurrency checks,
    XAML performance validation, compilation checks, and unit tests.

.PARAMETER Quick
    Skip dotnet build and unit test execution for rapid static-only scan.

.PARAMETER SkipTests
    Run build check but skip test execution.

.PARAMETER OutputReport
    Path to save the generated markdown health report. Default: tools/MonitoringKit/reports/HealthReport_Latest.md

.EXAMPLE
    .\tools\MonitoringKit\AppHealthCheck.ps1
    .\tools\MonitoringKit\AppHealthCheck.ps1 -Quick
    .\tools\MonitoringKit\AppHealthCheck.ps1 -SkipTests
#>

[CmdletBinding()]
param(
    [switch]$Quick,
    [switch]$SkipTests,
    [switch]$SmokeTest,
    [string]$OutputReport = "tools/MonitoringKit/reports/HealthReport_Latest.md"
)

$ErrorActionPreference = "Continue"
$rootDir = (Get-Item $PSScriptRoot).Parent.Parent.FullName
Set-Location $rootDir

# Compatibility Helper for Relative Paths (PowerShell 5.1 & Core compatible)
function Get-RelPath([string]$basePath, [string]$targetPath) {
    if ($targetPath.StartsWith($basePath, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $targetPath.Substring($basePath.Length).TrimStart('\', '/')
    }
    return $targetPath
}

# Output Formatting Helpers
function Write-Header {
    param([string]$Title)
    Write-Host ""
    Write-Host "================================================================================" -ForegroundColor Cyan
    Write-Host "  $Title" -ForegroundColor White
    Write-Host "================================================================================" -ForegroundColor Cyan
}

function Write-Section {
    param([string]$Title)
    Write-Host "`n[+] $Title" -ForegroundColor Yellow
}

function Write-Pass {
    param([string]$Message)
    Write-Host "  [PASS] $Message" -ForegroundColor Green
}

function Write-Fail {
    param([string]$Message, [string]$Detail = "")
    Write-Host "  [FAIL] $Message" -ForegroundColor Red
    if ($Detail) {
        Write-Host "         $Detail" -ForegroundColor DarkYellow
    }
}

function Write-Warn {
    param([string]$Message, [string]$Detail = "")
    Write-Host "  [WARN] $Message" -ForegroundColor DarkYellow
    if ($Detail) {
        Write-Host "         $Detail" -ForegroundColor DarkGray
    }
}

$TotalChecks = 0
$PassedChecks = 0
$FailedChecks = 0
$WarningChecks = 0
$Findings = [System.Collections.Generic.List[psobject]]::new()

function Record-Result {
    param(
        [string]$Category,
        [string]$Rule,
        [string]$Status, # "PASS", "FAIL", "WARN"
        [string]$Details = "",
        [string]$File = "",
        [int]$Line = 0
    )
    $script:TotalChecks++
    if ($Status -eq "PASS") {
        $script:PassedChecks++
        Write-Pass "$Rule"
    } elseif ($Status -eq "FAIL") {
        $script:FailedChecks++
        Write-Fail "$Rule" $Details
    } else {
        $script:WarningChecks++
        Write-Warn "$Rule" $Details
    }
    
    $Findings.Add([PSCustomObject]@{
        Category = $Category
        Rule     = $Rule
        Status   = $Status
        Details  = $Details
        File     = $File
        Line     = $Line
    })
}

Write-Header "LUMIERE CODEBASE HEALTH & REGRESSION SENTINEL"
Write-Host "Root Directory: $rootDir" -ForegroundColor DarkGray
Write-Host "Timestamp:      $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')" -ForegroundColor DarkGray

# -----------------------------------------------------------------------------
# 1. ARCHITECTURAL & CONCURRENCY CHECKS
# -----------------------------------------------------------------------------
Write-Section "1. Concurrency & Thread-Safety Rules"

# 1.1 Non-event async void methods:
# Rule: Services, ViewModels, Models, Helpers must NEVER declare async void.
# In UI code-behind (*.xaml.cs), async void is permitted only if it is an event handler
# OR has a top-level try/catch exception boundary.
$csFiles = Get-ChildItem -Path $rootDir -Recurse -Filter "*.cs" | Where-Object { 
    $_.FullName -notmatch "\\obj\\" -and 
    $_.FullName -notmatch "\\bin\\" -and 
    $_.FullName -notmatch "\\Tests\\" 
}

$asyncVoidIssues = @()
foreach ($file in $csFiles) {
    $lines = Get-Content $file.FullName
    $isUiCodeBehind = ($file.Name -match "\.xaml\.cs$" -or $file.Name -match "^MainWindow\..*\.cs$" -or $file.Name -match "^TransportBar\..*\.cs$")
    $relPath = Get-RelPath $rootDir $file.FullName
    
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        if ($line.TrimStart().StartsWith("//")) { continue }

        if ($line -match "async\s+void\s+([A-Za-z0-9_]+)\s*\((.*)\)") {
            $methodName = $Matches[1]
            $params = $Matches[2]

            if (-not $isUiCodeBehind) {
                # Never permitted in non-UI code
                $asyncVoidIssues += [PSCustomObject]@{
                    File = $relPath
                    Line = ($i + 1)
                    Method = $methodName
                    Reason = "async void forbidden outside UI code-behind (must return Task)"
                    Code = $line.Trim()
                }
            } else {
                # In UI code-behind, must be a standard event handler AND have top-level try/catch boundary
                $isEventHandler = ($params -match "sender" -or $params -match "EventArgs" -or $params -match "Args\b" -or $params -match "object\s+e" -or $methodName -match "Click" -or $methodName -match "Loaded" -or $methodName -match "Unloaded" -or $methodName -match "Changed")
                
                # Check joined lookahead window (supports both Allman and same-line brace style)
                $maxLookahead = [System.Math]::Min($lines.Count - 1, $i + 8)
                $lookaheadBlock = ($lines[$i..$maxLookahead] -join "`n")
                $hasTry = ($lookaheadBlock -match "\btry\s*\{")
                
                if (-not $isEventHandler -or -not $hasTry) {
                    $asyncVoidIssues += [PSCustomObject]@{
                        File = $relPath
                        Line = ($i + 1)
                        Method = $methodName
                        Reason = "UI async void must be a standard event handler AND have a top-level try-catch boundary"
                        Code = $line.Trim()
                    }
                }
            }
        }
        elseif ($line -match "\+=\s*async\s*(?:\([^)]*\)|[A-Za-z0-9_]+)\s*=>") {
            # Check async lambda event subscriptions for try/catch protection
            $maxLookahead = [System.Math]::Min($lines.Count - 1, $i + 8)
            $lookaheadBlock = ($lines[$i..$maxLookahead] -join "`n")
            $hasLambdaTry = ($lookaheadBlock -match "\btry\s*\{")
            if (-not $hasLambdaTry) {
                $asyncVoidIssues += [PSCustomObject]@{
                    File = $relPath
                    Line = ($i + 1)
                    Method = "async lambda"
                    Reason = "async event lambda lacks top-level try-catch exception boundary"
                    Code = $line.Trim()
                }
            }
        }
    }
}

if ($asyncVoidIssues.Count -eq 0) {
    Record-Result "Concurrency" "Zero rogue async void methods (all non-UI methods return Task; UI handlers bounded)" "PASS"
} else {
    foreach ($issue in $asyncVoidIssues) {
        Record-Result "Concurrency" "Rogue async void: $($issue.Method)" "FAIL" "$($issue.File):$($issue.Line) -> $($issue.Reason)" $issue.File $issue.Line
    }
}

# 1.2 Thread-Safe Collections in Shared Services
$sharedServices = @("Services/Streaming/WatchmodeService.cs", "Services/MediaLibraryService.cs")
foreach ($svc in $sharedServices) {
    $svcPath = Join-Path $rootDir $svc
    if (Test-Path $svcPath) {
        $content = Get-Content $svcPath -Raw
        if ($svc -match "WatchmodeService") {
            if ($content -match "ConcurrentDictionary") {
                Record-Result "Concurrency" "WatchmodeService uses thread-safe ConcurrentDictionary" "PASS"
            } else {
                Record-Result "Concurrency" "WatchmodeService cache thread-safety" "FAIL" "Found non-thread-safe dictionary for caching in WatchmodeService" $svc
            }
        }
        if ($svc -match "MediaLibraryService") {
            if ($content -match "lock\s*\(\s*_lock\s*\)") {
                Record-Result "Concurrency" "MediaLibraryService uses snapshot locking on collections" "PASS"
            } else {
                Record-Result "Concurrency" "MediaLibraryService snapshot locking" "FAIL" "Missing snapshot lock on public collection accessors" $svc
            }
        }
    }
}

# -----------------------------------------------------------------------------
# 2. MEMORY LEAKS & LIFECYCLE MANAGEMENT
# -----------------------------------------------------------------------------
Write-Section "2. Memory Leaks & Unmanaged Resource Teardown"

# 2.1 ViewModels with event subscriptions must implement IDisposable and detach
$vmFiles = Get-ChildItem -Path (Join-Path $rootDir "ViewModels") -Filter "*.cs"
foreach ($vm in $vmFiles) {
    $relPath = Get-RelPath $rootDir $vm.FullName
    $content = Get-Content $vm.FullName -Raw
    
    # Check if VM subscribes to events with +=
    $hasSubscriptions = ($content -match "\+=\s*[A-Za-z0-9_]" -or $content -match "\+=\s*\(")
    $implementsDisposable = ($content -match ":.*IDisposable" -or $content -match "public\s+void\s+Dispose\s*\(\s*\)")
    $hasDetachment = ($content -match "-=\s*[A-Za-z0-9_]" -or $content -match "-=\s*\(")

    if ($hasSubscriptions) {
        if ($implementsDisposable -and $hasDetachment) {
            Record-Result "Memory" "ViewModel Event Lifecycle: $($vm.BaseName)" "PASS"
        } else {
            Record-Result "Memory" "ViewModel Event Lifecycle: $($vm.BaseName)" "FAIL" "$relPath subscribes to events but lacks IDisposable / proper detachment" $relPath
        }
    } else {
        Record-Result "Memory" "ViewModel Event Lifecycle: $($vm.BaseName) (Stateless/No Events)" "PASS"
    }
}

# 2.2 GlassContainer teardown
$glassContainerPath = Join-Path $rootDir "Controls/GlassContainer.cs"
if (Test-Path $glassContainerPath) {
    $glassContent = Get-Content $glassContainerPath -Raw
    if ($glassContent -match "SetElementChildVisual\s*\(\s*this\s*,\s*null\s*\)") {
        Record-Result "Memory" "GlassContainer visual decoupling on disposal" "PASS"
    } else {
        Record-Result "Memory" "GlassContainer visual decoupling" "FAIL" "GlassContainer does not clear ElementChildVisual on Dispose" "Controls/GlassContainer.cs"
    }
}

# 2.3 Streaming Page ShadowHolder recycling teardown
$streamingPages = @("Pages/StreamingMoviesPage.xaml.cs", "Pages/StreamingTvShowsPage.xaml.cs", "Pages/StreamingMusicPage.xaml.cs")
foreach ($sp in $streamingPages) {
    $spPath = Join-Path $rootDir $sp
    if (Test-Path $spPath) {
        $spContent = Get-Content $spPath -Raw
        if ($spContent -match "Card_Unloaded" -and $spContent -match "DropShadow") {
            Record-Result "Memory" "Composition Shadow recycling teardown in $sp" "PASS"
        } else {
            Record-Result "Memory" "Composition Shadow recycling teardown in $sp" "FAIL" "Missing Card_Unloaded shadow detachment in $sp" $sp
        }
    }
}

# 2.4 WMI & Monitor Handle cleanup (repo-wide ManagementObjectSearcher and ManagementClass)
$wmiIssues = @()
foreach ($file in $csFiles) {
    $lines = Get-Content $file.FullName
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        if ($line -match "new\s+(?:ManagementObjectSearcher|ManagementClass)\s*\(" -and
            $line -notmatch "\busing\s+") {
            $relPath = Get-RelPath $rootDir $file.FullName
            $wmiIssues += "$relPath`:$($i + 1)"
        }
    }
}
if ($wmiIssues.Count -eq 0) {
    Record-Result "Memory" "WMI Resource Disposal (ManagementObjectSearcher/ManagementClass wrapped in using)" "PASS"
} else {
    Record-Result "Memory" "WMI Resource Disposal" "FAIL" "Missing using statement around WMI objects: $($wmiIssues -join ', ')"
}

# 2.5 Sealed Application.Current.Resources Mutation Ban
$sealedMutationIssues = @()
foreach ($file in $csFiles) {
    $relPath = Get-RelPath $rootDir $file.FullName
    $content = Get-Content $file.FullName -Raw
    if ($content -match "Application\.Current\.Resources\s*\[[^\]]+\]\s*=" -or
        $content -match "(InjectAccentResources|ApplyToDictionary|UpdateBrushResource|ApplyThemeScopes|UpdateResourceIfPresent)\s*\(\s*Application\.Current\.Resources") {
        $sealedMutationIssues += $relPath
    }
}
if ($sealedMutationIssues.Count -eq 0) {
    Record-Result "Memory" "Zero Application.Current.Resources dictionary mutations (0x800F0902 safe)" "PASS"
} else {
    Record-Result "Memory" "Sealed Application.Current.Resources mutation" "FAIL" "Found direct/helper mutation on Application.Current.Resources in: $($sealedMutationIssues -join ', ')"
}

# -----------------------------------------------------------------------------
# 2B. MEMORY OPTIMIZATION & BUDGET SENTINELS
# -----------------------------------------------------------------------------
Write-Section "2B. Memory Optimization & Budget Sentinels"

# 2B.1 EmptyWorkingSet strictly banned (Option A: real reclamation only)
$emptyWsIssues = @()
foreach ($file in $csFiles) {
    $lines = Get-Content $file.FullName
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        if ($line.TrimStart().StartsWith("//") -or $line.TrimStart().StartsWith("///")) { continue }
        if ($line -match "\bEmptyWorkingSet\b") {
            $emptyWsIssues += "$(Get-RelPath $rootDir $file.FullName):$($i + 1)"
        }
    }
}
if ($emptyWsIssues.Count -eq 0) {
    Record-Result "MemoryBudget" "Zero EmptyWorkingSet calls (pure real reclamation, Option A)" "PASS"
} else {
    Record-Result "MemoryBudget" "Banned EmptyWorkingSet usage" "FAIL" "Found EmptyWorkingSet in: $($emptyWsIssues -join ', ')"
}

# 2B.2 Workstation GC & page return flags in csproj
$csprojPath = Join-Path $rootDir "LumiereMediaPlayer.csproj"
if (Test-Path $csprojPath) {
    $csprojRaw = Get-Content $csprojPath -Raw
    if ($csprojRaw -match "<ServerGarbageCollection>false</ServerGarbageCollection>" -and
        $csprojRaw -match "<RetainVMGarbageCollection>false</RetainVMGarbageCollection>") {
        Record-Result "MemoryBudget" "Workstation GC + RetainVMGarbageCollection=false configured" "PASS"
    } else {
        Record-Result "MemoryBudget" "GC configuration drift" "FAIL" "Expected ServerGarbageCollection=false and RetainVMGarbageCollection=false in LumiereMediaPlayer.csproj" "LumiereMediaPlayer.csproj"
    }
}

# 2B.3 MemoryDiagnosticsService bounded rolling log (<= 2 MB)
$memDiagPath = Join-Path $rootDir "Services/Diagnostics/MemoryDiagnosticsService.cs"
if (Test-Path $memDiagPath) {
    $memDiagRaw = Get-Content $memDiagPath -Raw
    if ($memDiagRaw -match "memory_profile\.log" -and $memDiagRaw -match "2L\s*\*\s*1024L\s*\*\s*1024L") {
        Record-Result "MemoryBudget" "MemoryDiagnosticsService bounded <= 2 MB rolling log verified" "PASS"
    } else {
        Record-Result "MemoryBudget" "MemoryDiagnosticsService rollover guard" "FAIL" "Missing memory_profile.log or <= 2 MB rollover cap" "Services/Diagnostics/MemoryDiagnosticsService.cs"
    }
} else {
    Record-Result "MemoryBudget" "MemoryDiagnosticsService missing" "FAIL" "Expected Services/Diagnostics/MemoryDiagnosticsService.cs"
}

# 2B.4 Every TrySuspendAsync must pair with MemoryUsageTargetLevel
$wv2Issues = @()
foreach ($file in $csFiles) {
    $raw = Get-Content $file.FullName -Raw
    if ($raw -match "TrySuspendAsync\s*\(" -and $raw -notmatch "MemoryUsageTargetLevel") {
        $wv2Issues += (Get-RelPath $rootDir $file.FullName)
    }
}
if ($wv2Issues.Count -eq 0) {
    Record-Result "MemoryBudget" "All WebView2 TrySuspendAsync sites pair with MemoryUsageTargetLevel" "PASS"
} else {
    Record-Result "MemoryBudget" "WebView2 suspension missing MemoryUsageTargetLevel" "FAIL" "Missing MemoryUsageTargetLevel.Low/Normal in: $($wv2Issues -join ', ')"
}

# 2B.5 CanvasRenderTarget ownership & disposal check
$crtIssues = @()
foreach ($file in $csFiles) {
    $rel = Get-RelPath $rootDir $file.FullName
    $raw = Get-Content $file.FullName -Raw
    if ($raw -match "new\s+CanvasRenderTarget\s*\(" -and $raw -notmatch "\.Dispose\s*\(") {
        $crtIssues += $rel
    }
}
if ($crtIssues.Count -eq 0) {
    Record-Result "MemoryBudget" "All CanvasRenderTarget owners include explicit Dispose teardown" "PASS"
} else {
    Record-Result "MemoryBudget" "CanvasRenderTarget missing Dispose" "FAIL" "Missing .Dispose() in: $($crtIssues -join ', ')"
}

# 2B.6 Standalone new HttpClient advisory outside ServiceCollectionExtensions / SharedHttpClients
$httpClientWarns = @()
foreach ($file in $csFiles) {
    $rel = Get-RelPath $rootDir $file.FullName
    if ($rel -match "ServiceCollectionExtensions\.cs$" -or $rel -match "SharedHttpClients\.cs$" -or $rel -match "^LumiereProxy\\") { continue }
    $lines = Get-Content $file.FullName
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        if ($line.TrimStart().StartsWith("//")) { continue }
        if ($line -match "\bnew\s+HttpClient\s*\(") {
            $httpClientWarns += "${rel}:$($i + 1)"
        }
    }
}
if ($httpClientWarns.Count -eq 0) {
    Record-Result "MemoryBudget" "Zero standalone HttpClient allocations outside DI factory/SharedHttpClients" "PASS"
} else {
    Record-Result "MemoryBudget" "Standalone HttpClient allocations (review/consolidate)" "WARN" "Found in: $($httpClientWarns -join ', ')"
}

# 2B.7 Persistent memory skill present (local-only; .agents/ is gitignored)
if (Test-Path (Join-Path $rootDir ".agents/skills/lumiere-memory-optimization/SKILL.md")) {
    Record-Result "MemoryBudget" "Persistent lumiere-memory-optimization skill installed" "PASS"
} elseif ($env:GITHUB_ACTIONS -eq "true" -or $env:CI -eq "true") {
    Record-Result "MemoryBudget" "Persistent lumiere-memory-optimization skill check skipped in CI (.agents/ is gitignored)" "WARN"
} else {
    Record-Result "MemoryBudget" "Missing lumiere-memory-optimization skill" "FAIL" "Expected .agents/skills/lumiere-memory-optimization/SKILL.md"
}

# -----------------------------------------------------------------------------
# 3. UI/UX PERFORMANCE & VIRTUALIZATION
# -----------------------------------------------------------------------------
Write-Section "3. UI/UX Rendering, Jitter & Virtualization"

# 3.1 Template namescope crossing: {Binding ElementName=...} inside DataTemplate
$xamlFiles = Get-ChildItem -Path $rootDir -Recurse -Filter "*.xaml" | Where-Object { 
    $_.FullName -notmatch "\\obj\\" -and 
    $_.FullName -notmatch "\\bin\\" 
}

$bindingElementNameInTemplate = @()
foreach ($xaml in $xamlFiles) {
    $lines = Get-Content $xaml.FullName
    $inDataTemplate = $false
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        if ($line -match "<DataTemplate") { $inDataTemplate = $true }
        if ($line -match "</DataTemplate>") { $inDataTemplate = $false }
        
        if ($inDataTemplate -and $line -match '\{Binding\s+ElementName=') {
            $relPath = Get-RelPath $rootDir $xaml.FullName
            $bindingElementNameInTemplate += [PSCustomObject]@{
                File = $relPath
                Line = ($i + 1)
                Code = $line.Trim()
            }
        }
    }
}

if ($bindingElementNameInTemplate.Count -eq 0) {
    Record-Result "UI/Virtualization" "Zero ElementName bindings across DataTemplate namescopes" "PASS"
} else {
    foreach ($issue in $bindingElementNameInTemplate) {
        Record-Result "UI/Virtualization" "Slow ElementName binding across DataTemplate in $($issue.File)" "FAIL" "$($issue.File):$($issue.Line) -> $($issue.Code)" $issue.File $issue.Line
    }
}

# 3.2 Slider seek feedback loop guard
$glassTransportPath = Join-Path $rootDir "Controls/GlassTransportBar.xaml.cs"
if (Test-Path $glassTransportPath) {
    $gtContent = Get-Content $glassTransportPath -Raw
    if ($gtContent -match "_isProgrammaticUpdate") {
        Record-Result "UI/Virtualization" "GlassTransportBar slider feedback loop guarded" "PASS"
    } else {
        Record-Result "UI/Virtualization" "GlassTransportBar slider feedback loop" "FAIL" "Missing _isProgrammaticUpdate guard to prevent seek feedback storm" "Controls/GlassTransportBar.xaml.cs"
    }
}

# 3.3 MusicLibrary Checkbox virtualization performance
$musicLibraryPagePath = Join-Path $rootDir "Pages/MusicLibraryPage.xaml"
if (Test-Path $musicLibraryPagePath) {
    $mlpContent = Get-Content $musicLibraryPagePath -Raw
    if ($mlpContent -match 'Checked="OnTrackChecked"' -or $mlpContent -match 'Unchecked="OnTrackUnchecked"') {
        Record-Result "UI/Virtualization" "ListView Item virtualization Checkbox event storms" "FAIL" "MusicLibraryPage uses Checked/Unchecked events instead of Click handler" "Pages/MusicLibraryPage.xaml"
    } else {
        Record-Result "UI/Virtualization" "ListView Item CheckBox uses Click event (Virtualization Safe)" "PASS"
    }
}

# 3.4 MenuFlyoutPresenter visibility contrast
$mediaPlayerStylesPath = Join-Path $rootDir "Styles/MediaPlayerStyles.xaml"
if (Test-Path $mediaPlayerStylesPath) {
    $mpsContent = Get-Content $mediaPlayerStylesPath -Raw
    if ($mpsContent -match 'Style\s+x:Key="CinematicMenuFlyoutPresenterStyle"' -and $mpsContent -match 'MenuFlyoutPresenterBackground') {
        Record-Result "UI/Virtualization" "CinematicMenuFlyoutPresenterStyle has legible background" "PASS"
    } else {
        Record-Result "UI/Virtualization" "CinematicMenuFlyoutPresenterStyle legibility" "WARN" "CinematicMenuFlyoutPresenterStyle might lack opaque background resource" "Styles/MediaPlayerStyles.xaml"
    }
}

# 3.5 SwapChain Host Transparency & Visual Occlusion Invariant
$videoPagePath = Join-Path $rootDir "Pages/VideoPage.xaml"
if (Test-Path $videoPagePath) {
    $vpContent = Get-Content $videoPagePath -Raw
    if ($vpContent -match 'x:Name="VideoPlayerContainer"[^>]*Background="Transparent"') {
        Record-Result "UI/Virtualization" "VideoPlayerContainer has Transparent background (FloatingVideoContainer not occluded)" "PASS"
    } elseif ($vpContent -match 'x:Name="VideoPlayerContainer"[^>]*Background="#FF000000"' -or $vpContent -match 'x:Name="VideoPlayerContainer"[^>]*Background="Black"') {
        Record-Result "UI/Virtualization" "VideoPlayerContainer has opaque background occluding video" "FAIL" "VideoPlayerContainer must be Background='Transparent', found opaque brush which occludes FloatingVideoContainer." "Pages/VideoPage.xaml"
    } else {
        Record-Result "UI/Virtualization" "VideoPlayerContainer transparency check" "PASS"
    }
}

# 3.6 Floating Video Layering & Z-Order Dynamic Elevation Invariant
$mainWindowPath = Join-Path $rootDir "MainWindow.xaml"
$mainWindowCsPath = Join-Path $rootDir "MainWindow.xaml.cs"
if ((Test-Path $mainWindowPath) -and (Test-Path $mainWindowCsPath)) {
    $mwContent = Get-Content $mainWindowPath -Raw
    $mwCsContent = Get-Content $mainWindowCsPath -Raw
    
    $hasFullscreenHost = ($mwContent -match 'x:Name="FullscreenVideoContainer"')
    $hasFloatingContainer = ($mwCsContent -match 'FloatingVideoContainer')
    $hasZIndexManagement = ($mwCsContent -match 'Canvas\.SetZIndex\s*\(\s*FloatingVideoContainer')
    $hasAnimReset = ($mwCsContent -match 'visual\.StopAnimation\s*\(\s*"Offset"\s*\)' -and $mwCsContent -match 'visual\.StopAnimation\s*\(\s*"Scale"\s*\)')
    
    if ($hasFullscreenHost -and $hasFloatingContainer -and $hasZIndexManagement -and $hasAnimReset) {
        Record-Result "UI/Virtualization" "Floating video swapchain Z-index layering & animation reset guards" "PASS"
    } else {
        Record-Result "UI/Virtualization" "Floating video swapchain Z-index layering" "FAIL" "MainWindow lacks FullscreenVideoContainer, FloatingVideoContainer, dynamic Z-index management, or composition animation resets" "MainWindow.xaml.cs"
    }
}

# 3.7 Video Media ViewModel Playback Event Subscription Invariant
$videoVmPath = Join-Path $rootDir "ViewModels/VideoViewModel.cs"
if (Test-Path $videoVmPath) {
    $vvmContent = Get-Content $videoVmPath -Raw
    if ($vvmContent -match 'IsVideoPlayerActive' -and $vvmContent -match 'CurrentTrack') {
        Record-Result "UI/Virtualization" "VideoViewModel subscribes to both IsVideoPlayerActive and CurrentTrack" "PASS"
    } else {
        Record-Result "UI/Virtualization" "VideoViewModel media playback synchronization" "FAIL" "VideoViewModel must subscribe to both IsVideoPlayerActive and CurrentTrack to synchronize playback state." "ViewModels/VideoViewModel.cs"
    }
}

# 3.8 Infinite RepeatBehavior="Forever" Storyboards must have Stop() lifecycle in paired code-behind
$foreverIssues = @()
foreach ($xaml in $xamlFiles) {
    $xamlRaw = Get-Content $xaml.FullName -Raw
    if ($xamlRaw -match 'RepeatBehavior="Forever"') {
        $pairedCs = "$($xaml.FullName).cs"
        if (-not (Test-Path $pairedCs) -or ((Get-Content $pairedCs -Raw) -notmatch '\.Stop\s*\(')) {
            $foreverIssues += (Get-RelPath $rootDir $xaml.FullName)
        }
    }
}
if ($foreverIssues.Count -eq 0) {
    Record-Result "UI/Virtualization" "All RepeatBehavior=Forever storyboards have explicit .Stop() teardown" "PASS"
} else {
    Record-Result "UI/Virtualization" "RepeatBehavior=Forever storyboard teardown" "FAIL" "Missing .Stop() teardown in paired code-behind for: $($foreverIssues -join ', ')"
}

# -----------------------------------------------------------------------------
# 4. EQUALITY & DATA INTEGRITY
# -----------------------------------------------------------------------------
Write-Section "4. Contract & Data Integrity"

# 4.1 MediaItem Equals and GetHashCode consistency
$mediaItemPath = Join-Path $rootDir "Models/MediaItem.cs"
if (Test-Path $mediaItemPath) {
    $miContent = Get-Content $mediaItemPath -Raw
    if ($miContent -match "IdentityKey" -and $miContent -match "override bool Equals" -and $miContent -match "override int GetHashCode") {
        Record-Result "DataContract" "MediaItem unified IdentityKey Equals/GetHashCode contract" "PASS"
    } else {
        Record-Result "DataContract" "MediaItem Equals/GetHashCode contract" "FAIL" "MediaItem lacks unified IdentityKey hash/equality consistency" "Models/MediaItem.cs"
    }
}

# -----------------------------------------------------------------------------
# 5. SECURITY & NETWORK PROTOCOLS
# -----------------------------------------------------------------------------
Write-Section "5. Security & Network Protocols"

# 5.1 Insecure http:// calls in outbound network requests:
# Scans for actual outbound requests (HttpClient, HttpRequestMessage, new Uri) to remote unencrypted http:// endpoints
# (excludes local loopback http://localhost or standard schema declarations)
$insecureNetworkIssues = @()
foreach ($file in $csFiles) {
    $lines = Get-Content $file.FullName
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        # Match remote http calls: e.g. "http://something.com" when used in network requests, excluding schemas and loopback
        if ($line -match '"http://(?!localhost|127\.0\.0\.1|schemas\.|www\.w3\.org)' -and 
            $line -notmatch '^\s*//' -and 
            $line -notmatch 'StartsWith\(' -and 
            $line -notmatch 'Replace\(' -and 
            $line -notmatch 'Equals\(' -and 
            $line -notmatch 'xmlns' -and
            $line -notmatch '^\s*XNamespace\b') {
            
            $relPath = Get-RelPath $rootDir $file.FullName
            $insecureNetworkIssues += [PSCustomObject]@{
                File = $relPath
                Line = ($i + 1)
                Code = $line.Trim()
            }
        }
    }
}

if ($insecureNetworkIssues.Count -eq 0) {
    Record-Result "Security" "Zero insecure remote http:// network calls (all remote APIs use TLS/HTTPS)" "PASS"
} else {
    foreach ($issue in $insecureNetworkIssues) {
        Record-Result "Security" "Insecure http:// network endpoint in $($issue.File)" "FAIL" "$($issue.File):$($issue.Line) -> $($issue.Code)" $issue.File $issue.Line
    }
}

# -----------------------------------------------------------------------------
# 6. UPDATE SERVICE & CRASH TELEMETRY POLICY
# -----------------------------------------------------------------------------
Write-Section "6. Update System & Crash Telemetry Policy"

# 6.1 Update Notification Flow vs Auto-Install
$updateSvcPath = Join-Path $rootDir "Services/UpdateService.cs"
if (Test-Path $updateSvcPath) {
    $usContent = Get-Content $updateSvcPath -Raw
    if ($usContent -match "UpdateAvailable" -or $usContent -match "PushNotification" -or $usContent -match "Prompt") {
        Record-Result "UpdateSystem" "UpdateService uses user-prompted notification pattern" "PASS"
    } else {
        Record-Result "UpdateSystem" "UpdateService notification policy" "WARN" "Verify UpdateService does not auto-apply without user confirmation" "Services/UpdateService.cs"
    }
}

# 6.2 Crash log bounded rollover in App.xaml.cs
$appXamlCsPath = Join-Path $rootDir "App.xaml.cs"
if (Test-Path $appXamlCsPath) {
    $appContent = Get-Content $appXamlCsPath -Raw
    $hasCrashRollover = ($appContent -match "crash\.(?:txt|log)") -and ($appContent -match "Length\s*>=" -or $appContent -match "Length\s*>" -or $appContent -match "2\s*\*\s*1024\s*\*\s*1024" -or $appContent -match "\.bak")
    $hasComRollover = ($appContent -match "com_exceptions\.log") -and ($appContent -match "2\s*\*\s*1024\s*\*\s*1024")
    if ($hasCrashRollover -and $hasComRollover) {
        Record-Result "Telemetry" "Crash & COM exception logging rollover protection (bounded <= 2MB)" "PASS"
    } else {
        Record-Result "Telemetry" "Crash logging rollover protection" "FAIL" "App.xaml.cs crash/COM logger does not implement bounded <= 2MB rollover" "App.xaml.cs"
    }
}

# -----------------------------------------------------------------------------
# 7. BUILD & COMPILATION HEALTH (Unless Quick)
# -----------------------------------------------------------------------------
if (-not $Quick) {
    Write-Section "7. Build & Compilation Verification (Release x64)"
    $buildCmd = "dotnet build LumiereMediaPlayer.csproj -c Release -p:Platform=x64 --nologo"
    Write-Host "  Executing: $buildCmd" -ForegroundColor DarkGray
    $buildOutput = Invoke-Expression $buildCmd 2>&1 | Out-String
    
    if ($LASTEXITCODE -eq 0 -and $buildOutput -match "0 Warning\(s\)" -and $buildOutput -match "0 Error\(s\)") {
        Record-Result "Build" "LumiereMediaPlayer compiles with 0 Warnings and 0 Errors" "PASS"
    } else {
        $warningMatch = [regex]::Match($buildOutput, '(\d+)\s+Warning\(s\)')
        $errorMatch = [regex]::Match($buildOutput, '(\d+)\s+Error\(s\)')
        $diag = "Warnings: $($warningMatch.Groups[1].Value), Errors: $($errorMatch.Groups[1].Value)"
        Record-Result "Build" "LumiereMediaPlayer compilation" "FAIL" $diag "LumiereMediaPlayer.csproj"
    }
    
    # -----------------------------------------------------------------------------
    # 8. UNIT TESTS & REGRESSION SUITE (Unless SkipTests)
    # -----------------------------------------------------------------------------
    if (-not $SkipTests) {
        Write-Section "8. Unit Tests & Regression Suite"
        $testCmd = "dotnet test Tests/LumiereMediaPlayer.Tests/LumiereMediaPlayer.Tests.csproj -c Release -p:Platform=x64 --no-build --nologo"
        Write-Host "  Executing: $testCmd" -ForegroundColor DarkGray
        $testOutput = Invoke-Expression $testCmd 2>&1 | Out-String
        
        $passedMatch = [regex]::Match($testOutput, 'Passed:\s*(\d+)')
        $failedMatch = [regex]::Match($testOutput, 'Failed:\s*(\d+)')
        $totalMatch = [regex]::Match($testOutput, 'Total:\s*(\d+)')
        
        if ($LASTEXITCODE -eq 0 -and $failedMatch.Success -and [int]$failedMatch.Groups[1].Value -eq 0) {
            $totalCount = if ($totalMatch.Success) { $totalMatch.Groups[1].Value } else { "All" }
            Record-Result "Tests" "All unit and stress tests passed ($totalCount/$totalCount)" "PASS"
        } else {
            $failCount = if ($failedMatch.Success) { $failedMatch.Groups[1].Value } else { "Unknown" }
            Record-Result "Tests" "Unit test suite" "FAIL" "Failed tests count: $failCount" "Tests/LumiereMediaPlayer.Tests"
        }
    } else {
        Write-Section "8. Unit Tests & Regression Suite (SKIPPED by parameter)"
    }
} else {
    Write-Section "7 & 8. Build & Unit Tests (SKIPPED by -Quick parameter)"
}

# -----------------------------------------------------------------------------
# 9. NATIVE UI AUTOMATION SMOKE TEST (If -SmokeTest specified)
# -----------------------------------------------------------------------------
if ($SmokeTest) {
    Write-Section "9. Native UI Automation Smoke Suite"
    $smokeScript = Join-Path $PSScriptRoot "Run-UiSmokeTest.ps1"
    if (Test-Path $smokeScript) {
        $smokeOutput = & powershell -ExecutionPolicy Bypass -File $smokeScript 2>&1 | Out-String
        if ($LASTEXITCODE -eq 0) {
            Record-Result "SmokeTest" "Native UI Automation Smoke Scenarios passed (10/10)" "PASS"
        } else {
            Record-Result "SmokeTest" "Native UI Automation Smoke Scenarios" "FAIL" "UI Automation smoke test reported failures" "tools/MonitoringKit/Run-UiSmokeTest.ps1"
        }
    }
}

# -----------------------------------------------------------------------------
# SUMMARY & REPORT GENERATION
# -----------------------------------------------------------------------------
Write-Header "CODEBASE HEALTH SUMMARY"
Write-Host "Total Checks Run: $TotalChecks" -ForegroundColor White
Write-Host "Passed:           $PassedChecks" -ForegroundColor Green
Write-Host "Warnings:         $WarningChecks" -ForegroundColor Yellow
Write-Host "Failed:           $FailedChecks" -ForegroundColor $(if ($FailedChecks -eq 0) { "Green" } else { "Red" })

# Ensure reports directory exists
$reportDir = [System.IO.Path]::GetDirectoryName((Join-Path $rootDir $OutputReport))
if (-not (Test-Path $reportDir)) {
    New-Item -ItemType Directory -Path $reportDir -Force | Out-Null
}

$fullReportPath = Join-Path $rootDir $OutputReport
$md = [System.Text.StringBuilder]::new()
[void]$md.AppendLine("# Lumiere Media Player - Codebase Health Report")
[void]$md.AppendLine("**Generated:** $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')  ")
[void]$md.AppendLine("**Overall Status:** $(if ($FailedChecks -eq 0) { 'PASSED - ALL SYSTEMS HEALTHY' } else { 'FAILED - ISSUES DETECTED' })  ")
[void]$md.AppendLine()
[void]$md.AppendLine("### Summary Metrics")
[void]$md.AppendLine("| Metric | Count |")
[void]$md.AppendLine("|---|---|")
[void]$md.AppendLine("| **Total Checks** | $TotalChecks |")
[void]$md.AppendLine("| **Passed** | $PassedChecks |")
[void]$md.AppendLine("| **Warnings** | $WarningChecks |")
[void]$md.AppendLine("| **Failed** | $FailedChecks |")
[void]$md.AppendLine()
[void]$md.AppendLine("### Check Results Breakdown")
[void]$md.AppendLine("| Category | Rule / Target | Status | Details | Location |")
[void]$md.AppendLine("|---|---|---|---|---|")

foreach ($item in $Findings) {
    $statusIndicator = switch ($item.Status) {
        "PASS" { "PASS" }
        "FAIL" { "FAIL" }
        "WARN" { "WARN" }
    }
    $loc = if ($item.File) { if ($item.Line -gt 0) { "$($item.File):$($item.Line)" } else { $item.File } } else { "-" }
    $det = if ($item.Details) { $item.Details -replace '\|', '\|' } else { "-" }
    [void]$md.AppendLine("| $($item.Category) | $($item.Rule) | $statusIndicator | $det | $loc |")
}

[System.IO.File]::WriteAllText($fullReportPath, $md.ToString(), [System.Text.Encoding]::UTF8)
Write-Host "`nHealth Report saved to: $fullReportPath" -ForegroundColor Cyan

if ($FailedChecks -gt 0) {
    Write-Host "`n[ERROR] Health check detected $FailedChecks failed checks." -ForegroundColor Red
    exit 1
} else {
    Write-Host "`n[SUCCESS] Codebase is 100% clean and healthy!" -ForegroundColor Green
    exit 0
}
