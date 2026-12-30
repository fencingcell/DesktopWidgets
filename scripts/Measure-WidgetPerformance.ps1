# Read-only Windows measurement for an already running DesktopWidgets instance.
# Values are per-process. No screen content, window names or user data are collected.
[CmdletBinding()]
param(
    [ValidateRange(0, 600)] [int]$WarmupSeconds = 60,
    [ValidateRange(1, 3600)] [int]$Seconds = 120,
    [ValidateRange(1, 30)] [int]$Rounds = 3
)

$ErrorActionPreference = 'Stop'
$apps = @(Get-Process -Name DesktopWidgets -ErrorAction SilentlyContinue)
if ($apps.Count -ne 1) { throw 'Start one DesktopWidgets instance before measuring.' }
$app = $apps[0]
$cores = [Environment]::ProcessorCount
if ($WarmupSeconds) { Start-Sleep -Seconds $WarmupSeconds }
$timer = [Diagnostics.Stopwatch]::StartNew()

function Read-WidgetSample {
    $app.Refresh()
    if ($app.HasExited) { throw 'DesktopWidgets exited while being measured.' }
    [pscustomobject]@{
        Time = $timer.Elapsed.TotalMilliseconds
        Cpu = $app.TotalProcessorTime.TotalMilliseconds
        WorkingSetMiB = $app.WorkingSet64 / 1MB
        PrivateMiB = $app.PrivateMemorySize64 / 1MB
        Handles = $app.HandleCount
    }
}

function Get-WidgetThreadTimes {
    $app.Refresh()
    $times = @{}
    foreach ($thread in $app.Threads) {
        try { $times[$thread.Id] = $thread.TotalProcessorTime.TotalMilliseconds }
        catch [System.InvalidOperationException] { continue } # Thread exited.
        catch [System.ComponentModel.Win32Exception] { continue }
    }
    $times
}

function Get-WidgetGpuCounters {
    $category = [Diagnostics.PerformanceCounterCategory]::new('GPU Engine')
    foreach ($name in $category.GetInstanceNames()) {
        if ($name -notlike "pid_$($app.Id)_*") { continue }
        $counter = [Diagnostics.PerformanceCounter]::new('GPU Engine', 'Utilization Percentage', $name, $true)
        $null = $counter.NextValue()
        $counter
    }
}

foreach ($round in 1..$Rounds) {
    $counters = @()
    try {
        try { $counters = @(Get-WidgetGpuCounters) }
        catch { Write-Warning 'GPU counters unavailable. CPU and memory are still measured.' }
        $threads = Get-WidgetThreadTimes
        $previous = Read-WidgetSample
        $start = $previous.Time
        $engine = $null
        $samples = foreach ($i in 1..$Seconds) {
            $delay = $start + $i * 1000 - $timer.Elapsed.TotalMilliseconds
            Start-Sleep -Milliseconds ([math]::Max(1, $delay))
            $current = Read-WidgetSample
            $gpu = $null
            foreach ($counter in $counters) {
                try { $value = $counter.NextValue() }
                catch { continue }
                if ($null -eq $gpu -or $value -gt $gpu) {
                    $gpu = $value
                    $engine = $counter.InstanceName -replace '^.*_engtype_', ''
                }
            }
            [pscustomobject]@{
                CpuPercent = ($current.Cpu - $previous.Cpu) * 100 / ($current.Time - $previous.Time) / $cores
                GpuPercent = $gpu
                Engine = if ($gpu -gt 0) { $engine }
                WorkingSetMiB = $current.WorkingSetMiB
                PrivateMiB = $current.PrivateMiB
                Handles = $current.Handles
            }
            $previous = $current
        }
        $end = Get-WidgetThreadTimes
        $deltas = foreach ($id in $threads.Keys) {
            if ($end.ContainsKey($id)) { $end[$id] - $threads[$id] }
        }
        $maximum = ($deltas | Measure-Object -Maximum).Maximum
        if ($null -ne $maximum) {
            $peakThread = 100 * $maximum / ($previous.Time - $start) / $cores
            Write-Verbose ('Busiest surviving thread, mean CPU {0:F3}%' -f $peakThread)
        }
        $leader = $samples.Engine | Where-Object { $_ } | Group-Object | Sort-Object Count -Descending | Select-Object -First 1
        if ($leader) { Write-Verbose "Most frequent busiest GPU engine: $($leader.Name)" }
        foreach ($metric in 'CpuPercent', 'GpuPercent', 'WorkingSetMiB', 'PrivateMiB', 'Handles') {
            $values = @($samples.$metric | Where-Object { $null -ne $_ } | Sort-Object)
            if ($values.Count -ne $Seconds) {
                Write-Warning "$metric has missing samples. Omitting this metric for round $round."
                continue
            }
            $stats = $values | Measure-Object -Average -Maximum
            [pscustomobject]@{
                Round = $round
                Metric = $metric
                Mean = [math]::Round($stats.Average, 3)
                P95 = [math]::Round($values[[math]::Ceiling($Seconds * 0.95) - 1], 3)
                Maximum = [math]::Round($stats.Maximum, 3)
            }
        }
    }
    finally { foreach ($counter in $counters) { $counter.Dispose() } }
}
