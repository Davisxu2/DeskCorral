<#
.SYNOPSIS
    在一次性的 CI 环境里真正启动 DeskCorral，检查首启、旧配置迁移、围栏窗口、命令行和退出清理。

.DESCRIPTION
    会改写当前用户的配置目录和开机自启项，所以只允许在 CI 中运行。
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$ExePath)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
if ($env:GITHUB_ACTIONS -ne 'true') { throw '此脚本会改写用户配置，只能在 CI 中运行。' }

$exe = (Resolve-Path $ExePath).Path
$oldDir = Join-Path $env:APPDATA 'OpenFences'
$newDir = Join-Path $env:APPDATA 'DeskCorral'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

Add-Type @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class SmokeWindows {
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    struct RECT { public int L, T, R, B; }
    public static string[] Visible(int pid) {
        var list = new List<string>();
        EnumWindows((h, l) => {
            uint p; GetWindowThreadProcessId(h, out p);
            if (p == pid && IsWindowVisible(h)) {
                var c = new StringBuilder(256); GetClassName(h, c, 256);
                var t = new StringBuilder(256); GetWindowText(h, t, 256);
                RECT r; GetWindowRect(h, out r);
                list.Add(c + " | " + t + " | " + (r.R - r.L) + "x" + (r.B - r.T));
            }
            return true;
        }, IntPtr.Zero);
        return list.ToArray();
    }
}
'@

function Assert-That([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "检查未通过：$Message" }
    Write-Host "通过：$Message"
}

function Invoke-Cli([string[]]$Arguments) {
    $output = & $exe @Arguments | Out-String
    if ($LASTEXITCODE -ne 0) { throw "命令 $Arguments 失败：$output" }
    return $output
}

# 模拟从旧版升级：旧配置里有四种围栏，其中桌宠形象在新版中已不存在
New-Item -ItemType Directory -Force $oldDir | Out-Null
$portal = (New-Item -ItemType Directory -Force (Join-Path $env:TEMP 'smoke-portal')).FullName
Set-Content (Join-Path $portal 'sample.txt') 'sample'
$config = @{
    schemaVersion = 1
    onboardingCompleted = $true
    pet = @{ enabled = $true; coat = 'RetiredCoat' }
    fences = @(
        @{ id = 'smoke-custom'; title = '常用'; kind = 'Custom'; left = 20; top = 20; width = 300; height = 200 }
        @{ id = 'smoke-portal'; title = '文件夹'; kind = 'FolderPortal'; portalPath = $portal; left = 340; top = 20; width = 300; height = 200 }
        @{ id = 'smoke-memo'; title = '备忘'; kind = 'Memo'; memoText = '迁移后要保留的内容'; left = 20; top = 240; width = 300; height = 200 }
        @{ id = 'smoke-clock'; title = '时钟'; kind = 'Clock'; left = 340; top = 240; width = 300; height = 200 }
    )
} | ConvertTo-Json -Depth 5
$oldConfig = Join-Path $oldDir 'config.json'
[IO.File]::WriteAllText($oldConfig, $config)
$oldHash = (Get-FileHash $oldConfig).Hash
New-Item $runKey -Force -ErrorAction SilentlyContinue | Out-Null
Set-ItemProperty $runKey 'OpenFences' '"C:\old\OpenFences.exe"'

$app = Start-Process $exe -PassThru
try {
    $windows = @()
    $deadline = (Get-Date).AddSeconds(90)
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 2
        if ($app.HasExited) { throw "程序启动后退出，代码 $($app.ExitCode)" }
        $windows = @([SmokeWindows]::Visible($app.Id))
        if ($windows.Count -ge 5) { break }
    }
    Start-Sleep -Seconds 10
    $windows = @([SmokeWindows]::Visible($app.Id))
    Write-Host "可见窗口：`n  $($windows -join "`n  ")"

    Assert-That (-not $app.HasExited) '程序持续运行'
    Assert-That (@($windows | Where-Object { $_ -like '#32770*' }).Count -eq 0) '没有弹出错误对话框'
    Assert-That (@($windows | Where-Object { $_ -like 'HwndWrapper*' }).Count -ge 5) '四个围栏和桌宠窗口都已显示'

    $newConfig = Join-Path $newDir 'config.json'
    Assert-That (Test-Path $newConfig) '旧配置已复制到新目录'
    Assert-That ((Get-FileHash $oldConfig).Hash -eq $oldHash) '旧配置没有被改动'
    $run = Get-ItemProperty $runKey
    Assert-That ($run.PSObject.Properties.Name -notcontains 'OpenFences') '旧版自启项已移除'
    Assert-That ($run.DeskCorral -eq "`"$exe`"") '自启项指向新程序'

    $memo = Invoke-Cli @('fence', 'list', '--json')
    Write-Host $memo
    Assert-That ($memo.Contains('smoke-memo')) '命令行能连上主程序并读到备忘录'
    Invoke-Cli @('todo', 'add', '--fence', '备忘', '--text', 'smoke-todo', '--json') | Out-Null
    Assert-That ((Invoke-Cli @('todo', 'list', '--json')).Contains('smoke-todo')) '能新增并读到待办'

    Invoke-Cli @('--uninstall-cleanup') | Out-Null
    Assert-That ($app.WaitForExit(20000)) '清理命令能让主程序正常退出'
    Assert-That ((Get-ItemProperty $runKey).PSObject.Properties.Name -notcontains 'DeskCorral') '自启项已清理'
    # 重新序列化一遍，消除 \uXXXX 转义的影响
    $saved = Get-Content $newConfig -Raw | ConvertFrom-Json | ConvertTo-Json -Depth 30
    Assert-That ($saved.Contains('迁移后要保留的内容') -and $saved.Contains('smoke-todo')) '退出后内容已保存'
    Assert-That (Test-Path (Join-Path $portal 'sample.txt')) '传送门里的文件原样保留'
}
finally {
    if (-not $app.HasExited) { Stop-Process -Id $app.Id -Force }
}
Write-Host '启动检查全部通过。'
