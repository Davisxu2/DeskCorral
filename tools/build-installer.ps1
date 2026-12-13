<#
.SYNOPSIS
    一键发布 Standalone 版本并用 Inno Setup 6 打包安装程序。

.DESCRIPTION
    1. 从 src/DeskCorral/DeskCorral.csproj 解析 <Version>（缺失回退 <AssemblyVersion>，再回退 2.0.0）。
    2. 执行 Standalone-win-x64 发布（-SkipPublish 跳过）。
    3. 定位 ISCC.exe 编译 installer/DeskCorral.iss；未安装 Inno Setup 时仅提示手动命令，退出码 0。

.EXAMPLE
    .\tools\build-installer.ps1
    .\tools\build-installer.ps1 -SkipPublish -Version 2.1.0 -IsccPath "D:\Tools\Inno Setup 6\ISCC.exe"
#>
[CmdletBinding()]
param(
    [switch]$SkipPublish,
    [string]$IsccPath = "",
    [string]$Version = ""
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$csprojPath = Join-Path $repoRoot 'src\DeskCorral\DeskCorral.csproj'
$pubxmlPath = Join-Path $repoRoot 'src\DeskCorral\Properties\PublishProfiles\Standalone-win-x64.pubxml'
$issPath = Join-Path $repoRoot 'installer\DeskCorral.iss'

if (-not (Test-Path -LiteralPath $csprojPath)) {
    Write-Host "未找到项目文件：$csprojPath" -ForegroundColor Red
    exit 1
}

# ---- 1. 解析版本号 ----
function Get-ProjectVersion([string]$path) {
    [xml]$xml = Get-Content -LiteralPath $path -Raw -Encoding UTF8
    foreach ($tag in @('Version', 'AssemblyVersion')) {
        foreach ($node in @($xml.SelectNodes("//*[local-name()='$tag']"))) {
            $text = $node.InnerText
            if (-not [string]::IsNullOrWhiteSpace($text)) { return $text.Trim() }
        }
    }
    return '2.0.0'
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = Get-ProjectVersion $csprojPath
}
Write-Host "版本号：$Version"

# ---- 2. 解析发布输出目录（与 Standalone-win-x64.pubxml 保持一致）----
$publishDirRel = 'bin\Release\Publish-Standalone\'
if (Test-Path -LiteralPath $pubxmlPath) {
    [xml]$pub = Get-Content -LiteralPath $pubxmlPath -Raw -Encoding UTF8
    $node = $pub.SelectSingleNode("//*[local-name()='PublishDir']")
    if ($null -ne $node -and -not [string]::IsNullOrWhiteSpace($node.InnerText)) {
        $publishDirRel = $node.InnerText.Trim()
    }
}
$publishDir = [System.IO.Path]::GetFullPath((Join-Path (Join-Path $repoRoot 'src\DeskCorral') $publishDirRel)).TrimEnd('\')

# ---- 3. 发布 ----
if (-not $SkipPublish) {
    Write-Host "执行 Standalone 发布..." -ForegroundColor Cyan
    Push-Location $repoRoot
    try {
        & dotnet publish 'src\DeskCorral\DeskCorral.csproj' '-p:PublishProfile=Standalone-win-x64' "-p:Version=$Version" '--disable-build-servers' '-m:1'
        $publishExit = $LASTEXITCODE
    }
    finally {
        Pop-Location
    }
    if ($publishExit -ne 0) {
        Write-Host "dotnet publish 失败（退出码 $publishExit）。" -ForegroundColor Red
        exit $publishExit
    }
}
else {
    Write-Host "已跳过发布（-SkipPublish），直接使用现有输出。"
}

if (-not (Test-Path -LiteralPath (Join-Path $publishDir 'DeskCorral.exe'))) {
    Write-Host "发布目录中未找到 DeskCorral.exe：$publishDir" -ForegroundColor Red
    Write-Host "请去掉 -SkipPublish 重新执行，或先手动运行 Standalone 发布。" -ForegroundColor Red
    exit 1
}
Write-Host "发布输出：$publishDir"

# ---- 4. 定位 ISCC.exe ----
function Find-Iscc([string]$explicit) {
    if (-not [string]::IsNullOrWhiteSpace($explicit)) {
        if (Test-Path -LiteralPath $explicit -PathType Leaf) { return (Resolve-Path -LiteralPath $explicit).Path }
        Write-Host "指定的 -IsccPath 不存在：$explicit，继续自动查找。" -ForegroundColor Yellow
    }

    $cmd = Get-Command 'ISCC.exe' -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -ne $cmd) { return $cmd.Source }

    $candidates = @(
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe'
    )
    if ($env:LOCALAPPDATA) {
        $candidates += (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    }
    foreach ($c in $candidates) {
        if (Test-Path -LiteralPath $c -PathType Leaf) { return $c }
    }
    return $null
}

$iscc = Find-Iscc $IsccPath
$isccArgs = @("/DMyAppVersion=$Version", "/DPublishDir=$publishDir", $issPath)

if ($null -eq $iscc) {
    Write-Host ""
    Write-Host "Standalone 发布已成功完成，但未检测到 Inno Setup 6（ISCC.exe），已跳过安装包编译。" -ForegroundColor Yellow
    Write-Host "安装 Inno Setup 6（https://jrsoftware.org/isdl.php）后，可执行以下任一命令生成安装包："
    Write-Host "  .\tools\build-installer.ps1 -SkipPublish"
    Write-Host ("  & `"C:\Program Files (x86)\Inno Setup 6\ISCC.exe`" `"/DMyAppVersion={0}`" `"/DPublishDir={1}`" `"{2}`"" -f $Version, $publishDir, $issPath)
    exit 0
}

if (-not (Test-Path -LiteralPath $issPath)) {
    Write-Host "未找到安装脚本：$issPath" -ForegroundColor Red
    exit 1
}

# ---- 5. 编译安装包 ----
Write-Host "使用 Inno Setup 编译：$iscc" -ForegroundColor Cyan
$startTime = Get-Date
& $iscc @isccArgs
$isccExit = $LASTEXITCODE
if ($isccExit -ne 0) {
    Write-Host "ISCC 编译失败（退出码 $isccExit）。" -ForegroundColor Red
    exit $isccExit
}

# OutputDir=..\artifacts\installer，OutputBaseFilename=DeskCorral-Setup-<ver>-win-x64
$outputDir = Join-Path $repoRoot 'artifacts\installer'
$expected = Join-Path $outputDir ("DeskCorral-Setup-{0}-win-x64.exe" -f $Version)
$setup = $null
if (Test-Path -LiteralPath $expected) {
    $setup = Get-Item -LiteralPath $expected
}
elseif (Test-Path -LiteralPath $outputDir) {
    $setup = Get-ChildItem -LiteralPath $outputDir -Filter '*.exe' |
        Where-Object { $_.LastWriteTime -ge $startTime.AddSeconds(-5) } |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1
}

if ($null -ne $setup) {
    Write-Host ""
    Write-Host ("安装包已生成：{0}" -f $setup.FullName) -ForegroundColor Green
    Write-Host ("体积：{0:N2} MB" -f ($setup.Length / 1MB))
}
else {
    Write-Host "ISCC 编译成功，但未在 $outputDir 找到生成的安装包，请检查 installer\DeskCorral.iss 的 OutputDir 设置。" -ForegroundColor Yellow
}

exit 0
