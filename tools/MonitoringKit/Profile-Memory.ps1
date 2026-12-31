<#
.SYNOPSIS
    Lumiere Media Player - Headless Memory Profiler & Trend Harness
.DESCRIPTION
    Measures all 4 Lumiere memory budgets (Managed GC, Process/Handles, GPU estimates from
    memory_profile.log, and strict descendant msedgewebview2.exe child tree).
    Wraps installed dotnet-counters, dotnet-gcdump, dotnet-dump, and wpr/wpa tools.
.PARAMETER Mode
    Quick | Counters | GcDump | Dump | Wpr | LeakLoop
.PARAMETER DurationSeconds
    Duration for Counters/Wpr modes (default: 10).
.PARAMETER Label
    Optional label saved into MemoryReport_Latest.json and memory_history.csv.
.EXAMPLE
    .\tools\MonitoringKit\Profile-Memory.ps1 -Mode Quick
    .\tools\MonitoringKit\Profile-Memory.ps1 -Mode LeakLoop -Label "AfterOpt"
    .\tools\MonitoringKit\Profile-Memory.ps1 -Mode Counters -DurationSeconds 15
    .\tools\MonitoringKit\Profile-Memory.ps1 -Mode GcDump
#>
[CmdletBinding()]
param(
    [ValidateSet("Quick", "Counters", "GcDump", "Dump", "Wpr", "LeakLoop")]
    [string]$Mode = "Quick",
    [int]$DurationSeconds = 10,
    [string]$Label = "",
    [switch]$LaunchFresh,
    [string]$AppPath = ""
)

$ErrorActionPreference = "Stop"
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$rootDir = (Resolve-Path (Join-Path $scriptDir "..\..")).Path
$reportDir = Join-Path $scriptDir "reports"
New-Item -ItemType Directory -Path $reportDir -Force | Out-Null

if (-not $AppPath) {
    $AppPath = Join-Path $rootDir "bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\LumiereMediaPlayer.exe"
}

function Get-DescendantWebView2Stats([int]$RootPid) {
    $count = 0; $priv = 0.0; $ws = 0.0
    try {
        $all = Get-CimInstance Win32_Process -Property ProcessId, ParentProcessId, Name -ErrorAction SilentlyContinue
        $children = @{}
        $names = @{}
        foreach ($p in $all) {
            $names[$p.ProcessId] = $p.Name
            if (-not $children.ContainsKey($p.ParentProcessId)) {
                $children[$p.ParentProcessId] = [System.Collections.Generic.List[int]]::new()
            }
            $children[$p.ParentProcessId].Add($p.ProcessId)
        }
        $q = [System.Collections.Generic.Queue[int]]::new()
        $seen = [System.Collections.Generic.HashSet[int]]::new()
        $q.Enqueue($RootPid); [void]$seen.Add($RootPid)
        while ($q.Count -gt 0) {
            $cur = $q.Dequeue()
            if ($children.ContainsKey($cur)) {
                foreach ($cid in $children[$cur]) {
                    if ($seen.Add($cid)) {
                        $q.Enqueue($cid)
                        if ($names[$cid] -eq "msedgewebview2.exe") {
                            $gp = Get-Process -Id $cid -ErrorAction SilentlyContinue
                            if ($gp) {
                                $count++
                                $priv += ($gp.PrivateMemorySize64 / 1MB)
                                $ws += ($gp.WorkingSet64 / 1MB)
                            }
                        }
                    }
                }
            }
        }
    } catch { }
    return [PSCustomObject]@{
        Count = $count
        PrivateMB = [math]::Round($priv, 2)
        WorkingSetMB = [math]::Round($ws, 2)
    }
}

function Get-MemorySnapshot($Process) {
    $Process.Refresh()
    $wv2 = Get-DescendantWebView2Stats -RootPid $Process.Id
    $memLog = Join-Path $env:APPDATA "LumiereMediaPlayer\memory_profile.log"
    $lastEntry = $null
    if (Test-Path $memLog) {
        $tail = Get-Content $memLog -Tail 1 -ErrorAction SilentlyContinue
        if ($tail) {
            try { $lastEntry = $tail | ConvertFrom-Json } catch { }
        }
    }
    return [PSCustomObject]@{
        Timestamp = (Get-Date -Format "o")
        Label = $Label
        Mode = $Mode
        Pid = $Process.Id
        PrivateMB = [math]::Round($Process.PrivateMemorySize64 / 1MB, 2)
        WorkingSetMB = [math]::Round($Process.WorkingSet64 / 1MB, 2)
        PeakWorkingSetMB = [math]::Round($Process.PeakWorkingSet64 / 1MB, 2)
        PagedMB = [math]::Round($Process.PagedMemorySize64 / 1MB, 2)
        Handles = $Process.HandleCount
        Threads = $Process.Threads.Count
        ChildWebView2Count = $wv2.Count
        ChildWebView2PrivateMB = $wv2.PrivateMB
        ChildWebView2WsMB = $wv2.WorkingSetMB
        LogManagedMB = if ($lastEntry) { $lastEntry.mgdMb } else { $null }
        LogGpuEstMB = if ($lastEntry) { $lastEntry.gpuEstMb } else { $null }
        LogAlert = if ($lastEntry) { $lastEntry.alert } else { $null }
    }
}

function Write-ReportArtifacts($Snap, $Notes = "") {
    $jsonPath = Join-Path $reportDir "MemoryReport_Latest.json"
    $mdPath = Join-Path $reportDir "MemoryReport_Latest.md"
    $csvPath = Join-Path $reportDir "memory_history.csv"

    $Snap | ConvertTo-Json -Depth 4 | Set-Content -Path $jsonPath -Encoding UTF8

    $sb = [System.Text.StringBuilder]::new()
    [void]$sb.AppendLine("# Lumiere Memory Profile Report")
    [void]$sb.AppendLine("**Timestamp:** $($Snap.Timestamp)  ")
    [void]$sb.AppendLine("**Mode:** $($Snap.Mode) $(if ($Snap.Label) { "($($Snap.Label))" })  ")
    [void]$sb.AppendLine()
    [void]$sb.AppendLine("| Metric | Value |")
    [void]$sb.AppendLine("| :--- | ---: |")
    [void]$sb.AppendLine("| **Private Bytes** | $($Snap.PrivateMB) MB |")
    [void]$sb.AppendLine("| **Working Set** | $($Snap.WorkingSetMB) MB |")
    [void]$sb.AppendLine("| **Peak Working Set** | $($Snap.PeakWorkingSetMB) MB |")
    [void]$sb.AppendLine("| **Managed GC (log)** | $(if ($null -ne $Snap.LogManagedMB) { "$($Snap.LogManagedMB) MB" } else { "n/a" }) |")
    [void]$sb.AppendLine("| **GPU Est. (log)** | $(if ($null -ne $Snap.LogGpuEstMB) { "$($Snap.LogGpuEstMB) MB" } else { "n/a" }) |")
    [void]$sb.AppendLine("| **Child WebView2** | $($Snap.ChildWebView2Count) proc ($($Snap.ChildWebView2PrivateMB) MB priv) |")
    [void]$sb.AppendLine("| **Handles / Threads** | $($Snap.Handles) / $($Snap.Threads) |")
    [void]$sb.AppendLine("| **Policy Alert** | $(if ($Snap.LogAlert) { $Snap.LogAlert } else { "n/a" }) |")
    if ($Notes) {
        [void]$sb.AppendLine()
        [void]$sb.AppendLine("## Notes")
        [void]$sb.AppendLine($Notes)
    }
    Set-Content -Path $mdPath -Value $sb.ToString() -Encoding UTF8

    $csvLine = $Snap | Select-Object Timestamp, Label, Mode, PrivateMB, WorkingSetMB, PeakWorkingSetMB, LogManagedMB, LogGpuEstMB, ChildWebView2Count, ChildWebView2PrivateMB, Handles, Threads, LogAlert
    $csvLine | Export-Csv -Path $csvPath -Append -NoTypeInformation -Encoding UTF8
    Write-Host "Saved: $mdPath, $jsonPath, $csvPath" -ForegroundColor Cyan
}

# Attach to existing instance or launch Release x64 temporarily
$existing = if ($LaunchFresh) { $null } else { Get-Process -Name "LumiereMediaPlayer" -ErrorAction SilentlyContinue }
$launchedByUs = $false
if ($existing) {
    $proc = $existing[0]
    Write-Host "Attached to running LumiereMediaPlayer.exe (PID $($proc.Id))" -ForegroundColor Green
} else {
    if (-not (Test-Path $AppPath)) {
        Write-Error "Executable not found: $AppPath. Build Release x64 first."
        exit 1
    }
    $psi = [System.Diagnostics.ProcessStartInfo]::new($AppPath)
    $psi.WorkingDirectory = (Split-Path -Parent $AppPath)
    $psi.UseShellExecute = $true
    $proc = [System.Diagnostics.Process]::Start($psi)
    $launchedByUs = $true
    Write-Host "Launched LumiereMediaPlayer.exe (PID $($proc.Id)), stabilizing 10s..." -ForegroundColor Yellow
    Start-Sleep -Seconds 10
}

try {
    switch ($Mode) {
        "Quick" {
            $snap = Get-MemorySnapshot $proc
            $snap | Format-List
            Write-ReportArtifacts $snap
        }
        "Counters" {
            $outCsv = Join-Path $reportDir "counters_latest.csv"
            $dur = [TimeSpan]::FromSeconds([Math]::Max(3, $DurationSeconds)).ToString("hh\:mm\:ss")
            Write-Host "Collecting dotnet-counters for $dur..." -ForegroundColor Yellow
            dotnet-counters collect -p $proc.Id --counters System.Runtime --format csv -o $outCsv --duration $dur
            $snap = Get-MemorySnapshot $proc
            Write-ReportArtifacts $snap "Counters saved to $outCsv"
        }
        "GcDump" {
            $dumpPath = Join-Path $reportDir "heap_latest.gcdump"
            Write-Host "Collecting dotnet-gcdump -> $dumpPath" -ForegroundColor Yellow
            dotnet-gcdump collect -p $proc.Id -o $dumpPath
            $report = dotnet-gcdump report $dumpPath 2>&1 | Select-Object -First 35 | Out-String
            Write-Host $report
            $snap = Get-MemorySnapshot $proc
            Write-ReportArtifacts $snap ("``````text`n$report`n``````")
        }
        "Dump" {
            $dumpPath = Join-Path $reportDir "lumiere_latest.dmp"
            Write-Host "Collecting dotnet-dump -> $dumpPath" -ForegroundColor Yellow
            dotnet-dump collect -p $proc.Id --type Heap -o $dumpPath
            $snap = Get-MemorySnapshot $proc
            Write-ReportArtifacts $snap "Heap dump saved to $dumpPath"
        }
        "Wpr" {
            $etlPath = Join-Path $reportDir "lumiere_mem.etl"
            Write-Host "Starting WPR VirtualAllocation/ReferenceSet for ${DurationSeconds}s..." -ForegroundColor Yellow
            wpr -start VirtualAllocation -start ReferenceSet -filemode
            Start-Sleep -Seconds ([Math]::Max(3, $DurationSeconds))
            wpr -stop $etlPath
            Write-Host "WPR trace saved: $etlPath (open in wpa.exe)" -ForegroundColor Green
            $snap = Get-MemorySnapshot $proc
            Write-ReportArtifacts $snap "WPR ETL trace saved to $etlPath"
        }
        "LeakLoop" {
            $startSnap = Get-MemorySnapshot $proc
            Write-Host "Before: Private=$($startSnap.PrivateMB) MB, WS=$($startSnap.WorkingSetMB) MB, Wv2=$($startSnap.ChildWebView2Count) ($($startSnap.ChildWebView2PrivateMB) MB)" -ForegroundColor Cyan

            $gcBefore = Join-Path $reportDir "leak_before.gcdump"
            $gcAfter = Join-Path $reportDir "leak_after.gcdump"
            dotnet-gcdump collect -p $proc.Id -o $gcBefore | Out-Null

            # Let periodic sampling + memory pressure settle; if UI smoke interactive, caller can navigate during wait
            Write-Host "Stabilizing / monitoring loop for ${DurationSeconds}s..." -ForegroundColor Yellow
            Start-Sleep -Seconds ([Math]::Max(5, $DurationSeconds))

            dotnet-gcdump collect -p $proc.Id -o $gcAfter | Out-Null
            $endSnap = Get-MemorySnapshot $proc
            $deltaPriv = [math]::Round($endSnap.PrivateMB - $startSnap.PrivateMB, 2)
            $deltaWs = [math]::Round($endSnap.WorkingSetMB - $startSnap.WorkingSetMB, 2)
            $notes = "Before Private: $($startSnap.PrivateMB) MB -> After Private: $($endSnap.PrivateMB) MB (Delta: $deltaPriv MB, WS Delta: $deltaWs MB). GC dumps saved: leak_before.gcdump / leak_after.gcdump."
            Write-Host $notes -ForegroundColor Green
            Write-ReportArtifacts $endSnap $notes
        }
    }
}
finally {
    if ($launchedByUs -and -not $proc.HasExited) {
        try {
            $null = $proc.CloseMainWindow()
            if (-not $proc.WaitForExit(5000)) {
                $proc.Kill()
            }
        } catch { }
    }
}
