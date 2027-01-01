# EddieFlashPlayer 构建脚本
#
# 用法：
#   powershell -ExecutionPolicy Bypass -File src\Tools\build-videoplayer.ps1
#
# 功能：
#   1. 以 Release 配置编译 src\MpvNet.sln；
#   2. 将原生依赖（libmpv-2.dll、MediaInfo.dll）复制到输出目录；
#   3. 将 packaging\config 模板（含定制 osc.lua）部署为输出目录的 portable_config；
#   4. 输出可执行文件路径。
#
# 依赖位置约定（项目内独立环境，不污染系统）：
#   <项目根>\..\deps\libmpv-2.dll
#   <项目根>\..\deps\MediaInfo.dll
#   <项目根>\..\ .dotnet\dotnet.exe   （项目内 .NET SDK；缺失时回退 PATH 中的 dotnet）

$ErrorActionPreference = "Stop"

$toolsDir = $PSScriptRoot
$repoRoot = Split-Path (Split-Path $toolsDir -Parent) -Parent
$devRoot = Split-Path $repoRoot -Parent
$depsRoot = Join-Path $devRoot "deps"

$configuration = "Release"

# --- 定位 dotnet ---
$dotnet = Join-Path $devRoot ".dotnet\dotnet.exe"

if (-not (Test-Path $dotnet)) {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue

    if (-not $cmd) {
        throw "dotnet 未找到：$dotnet 或 PATH"
    }

    $dotnet = $cmd.Source
}

Write-Host "dotnet: $dotnet"

# --- 编译 ---
$sln = Join-Path $repoRoot "src\MpvNet.sln"

& $dotnet build $sln -c $configuration -v minimal

if ($LASTEXITCODE -ne 0) {
    throw "编译失败（exit $LASTEXITCODE）"
}

# --- 部署原生依赖 ---
$outDir = Join-Path $repoRoot "src\MpvNet.Windows\bin\$configuration"

foreach ($dll in @("libmpv-2.dll", "MediaInfo.dll")) {
    $src = Join-Path $depsRoot $dll

    if (-not (Test-Path $src)) {
        Write-Host "首次启动时将从上游下载：$dll"
        continue
    }

    Copy-Item $src (Join-Path $outDir $dll) -Force
}

# --- 部署 portable_config（含定制 osc.lua 与配置模板） ---
$configSrc = Join-Path $repoRoot "packaging\config"
$configDst = Join-Path $outDir "portable_config"

if (Test-Path $configSrc) {
    New-Item -ItemType Directory -Force -Path $configDst | Out-Null

    # 逐项复制内容（Copy-Item -Recurse 在目标已存在时会嵌套出 config 子目录）
    Get-ChildItem $configSrc | Where-Object Name -ne "Locale" | ForEach-Object {
        Copy-Item $_.FullName $configDst -Recurse -Force
    }
}

# Locale 翻译包部署在 exe 目录（WpfTranslator 读取 Folder.Startup + "Locale"）。
# 先删后拷（幂等）：Copy-Item -Recurse 在目标已存在时会嵌套出 Locale\Locale，
# 应用将读到上一轮的旧 .mo（V0.4.1 基线缺陷，V0.5.2-R1/R1 修复）。
$localeSrc = Join-Path $configSrc "Locale"
$localeDst = Join-Path $outDir "Locale"

if (Test-Path $localeSrc) {
    if (Test-Path $localeDst) {
        Remove-Item $localeDst -Recurse -Force
    }

    Copy-Item $localeSrc $localeDst -Recurse -Force
}

# --- 结果 ---
$exe = Join-Path $outDir "EddieFlashPlayer.exe"
Write-Host ""
Write-Host "构建完成：$exe"
