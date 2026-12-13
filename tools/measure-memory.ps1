<#
.SYNOPSIS
    采样运行中的 DeskCorral 进程内存、线程、句柄与 CPU% 基线。

.DESCRIPTION
    兼容 Windows PowerShell 5.1 与 PowerShell 7+。按固定间隔采样目标进程的
    Private Bytes、Working Set、线程数、句柄数，以及按逻辑核数归一化（0–100%）的进程 CPU%。
    结束后输出汇总表；指定 -OutputJson 时将汇总与样本序列保存为 UTF-8 JSON。

.EXAMPLE
    .\tools\measure-memory.ps1 -Seconds 120 -IntervalSeconds 5 -OutputJson .\artifacts\baseline.json
#>
[CmdletBinding()]
param(
    [int]$Seconds = 60,
    [int]$IntervalSeconds = 2,
    [string]$ProcessName = "DeskCorral",
    [string]$OutputJson = "",
    [switch]$Quiet
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

if ($Seconds -lt 1) { $Seconds = 1 }
if ($IntervalSeconds -lt 1) { $IntervalSeconds = 1 }

$procs = @(Get-Process -Name $ProcessName -ErrorAction SilentlyContinue)
if ($procs.Count -eq 0) {
    Write-Host "未找到正在运行的进程 '$ProcessName'。请先启动 DeskCorral 后再执行本脚本。" -ForegroundColor Yellow
    exit 1
}
if ($procs.Count -gt 1) {
    Write-Host "发现 $($procs.Count) 个 '$ProcessName' 进程，将采样最早启动的一个。" -ForegroundColor Yellow
}
$target = $procs | Sort-Object { try { $_.StartTime } catch { [datetime]::MaxValue } } | Select-Object -First 1
$targetId = $target.Id
$cpuCount = [Environment]::ProcessorCount

if (-not $Quiet) {
    Write-Host ("采样 {0} (PID {1})：共 {2} 秒，间隔 {3} 秒，逻辑核数 {4}" -f $ProcessName, $targetId, $Seconds, $IntervalSeconds, $cpuCount)
}

$samples = New-Object System.Collections.Generic.List[object]
$prevCpu = $null
$prevTime = $null
$stopwatch = [System.Diagnostics.Stopwatch]::StartNew()
$exited = $false

while ($true) {
    try {
        $p = Get-Process -Id $targetId -ErrorAction Stop
        $p.Refresh()
        $now = [DateTime]::UtcNow
        $cpuTotal = $p.TotalProcessorTime
        $privMb = [math]::Round($p.PrivateMemorySize64 / 1MB, 2)
        $wsMb = [math]::Round($p.WorkingSet64 / 1MB, 2)
        $threadCount = $p.Threads.Count
        $handleCount = $p.HandleCount
    }
    catch {
        Write-Host "目标进程 (PID $targetId) 已退出，提前结束采样。" -ForegroundColor Yellow
        $exited = $true
        break
    }

    $cpuPct = $null
    if ($null -ne $prevCpu) {
        $wallMs = ($now - $prevTime).TotalMilliseconds
        if ($wallMs -gt 0) {
            $cpuPct = (($cpuTotal - $prevCpu).TotalMilliseconds / $wallMs / $cpuCount) * 100.0
            if ($cpuPct -lt 0) { $cpuPct = 0.0 }
            if ($cpuPct -gt 100) { $cpuPct = 100.0 }
            $cpuPct = [math]::Round($cpuPct, 2)
        }
    }
    $prevCpu = $cpuTotal
    $prevTime = $now

    $sample = [pscustomobject]@{
        Timestamp    = (Get-Date).ToString('o')
        ElapsedSec   = [math]::Round($stopwatch.Elapsed.TotalSeconds, 1)
        PrivateMB    = $privMb
        WorkingSetMB = $wsMb
        Threads      = $threadCount
        Handles      = $handleCount
        CpuPercent   = $cpuPct
    }
    $samples.Add($sample)

    if (-not $Quiet) {
        $cpuText = if ($null -eq $cpuPct) { '   -  ' } else { '{0,6:N2}' -f $cpuPct }
        Write-Host ("[{0,6:N1}s] Private {1,8:N2} MB | WS {2,8:N2} MB | Threads {3,4} | Handles {4,5} | CPU {5}%" -f `
                $sample.ElapsedSec, $sample.PrivateMB, $sample.WorkingSetMB, $sample.Threads, $sample.Handles, $cpuText)
    }

    if ($stopwatch.Elapsed.TotalSeconds -ge $Seconds) { break }
    Start-Sleep -Seconds $IntervalSeconds
}

if ($samples.Count -eq 0) {
    Write-Host "未采集到任何样本。" -ForegroundColor Yellow
    exit 1
}

function Get-Stat([object[]]$values) {
    $nums = @($values | Where-Object { $null -ne $_ })
    if ($nums.Count -eq 0) {
        return [pscustomobject]@{ Initial = $null; Average = $null; Peak = $null }
    }
    $m = $nums | Measure-Object -Average -Maximum
    return [pscustomobject]@{
        Initial = $nums[0]
        Average = [math]::Round($m.Average, 2)
        Peak    = $m.Maximum
    }
}

$all = $samples.ToArray()
$privStat = Get-Stat ($all | ForEach-Object { $_.PrivateMB })
$wsStat = Get-Stat ($all | ForEach-Object { $_.WorkingSetMB })
$thrStat = Get-Stat ($all | ForEach-Object { $_.Threads })
$hndStat = Get-Stat ($all | ForEach-Object { $_.Handles })
$cpuStat = Get-Stat ($all | ForEach-Object { $_.CpuPercent })

$summaryRows = @(
    [pscustomobject]@{ Metric = 'Private MB';    Initial = $privStat.Initial; Average = $privStat.Average; Peak = $privStat.Peak }
    [pscustomobject]@{ Metric = 'WorkingSet MB'; Initial = $wsStat.Initial;   Average = $wsStat.Average;   Peak = $wsStat.Peak }
    [pscustomobject]@{ Metric = 'Threads';       Initial = $thrStat.Initial;  Average = $thrStat.Average;  Peak = $thrStat.Peak }
    [pscustomobject]@{ Metric = 'Handles';       Initial = $hndStat.Initial;  Average = $hndStat.Average;  Peak = $hndStat.Peak }
    [pscustomobject]@{ Metric = 'CPU %';         Initial = $cpuStat.Initial;  Average = $cpuStat.Average;  Peak = $cpuStat.Peak }
)

Write-Host ""
Write-Host ("汇总：{0} (PID {1})，{2} 个样本，时长 {3:N1} 秒{4}" -f `
        $ProcessName, $targetId, $samples.Count, $stopwatch.Elapsed.TotalSeconds, $(if ($exited) { '（进程中途退出）' } else { '' }))
$summaryRows | Format-Table -AutoSize | Out-String | Write-Host

if (-not [string]::IsNullOrWhiteSpace($OutputJson)) {
    $report = [pscustomobject]@{
        ProcessName     = $ProcessName
        ProcessId       = $targetId
        ProcessorCount  = $cpuCount
        StartedAt       = $all[0].Timestamp
        DurationSec     = [math]::Round($stopwatch.Elapsed.TotalSeconds, 1)
        IntervalSeconds = $IntervalSeconds
        ExitedEarly     = $exited
        Summary         = [pscustomobject]@{
            PrivateMB    = $privStat
            WorkingSetMB = $wsStat
            Threads      = $thrStat
            Handles      = $hndStat
            CpuPercent   = $cpuStat
        }
        Samples         = $all
    }

    $fullPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputJson)
    $dir = Split-Path -Parent $fullPath
    if ($dir -and -not (Test-Path -LiteralPath $dir)) {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }
    $json = $report | ConvertTo-Json -Depth 6
    # 统一写 UTF-8 无 BOM（PS 5.1 的 -Encoding UTF8 会带 BOM）
    [System.IO.File]::WriteAllText($fullPath, $json, (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "已保存 JSON 报告：$fullPath"
}

exit 0
