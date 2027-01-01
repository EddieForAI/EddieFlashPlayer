# EddieFlashPlayer 便携包打包脚本（任务书 §14）
#
# 用法：
#   powershell -ExecutionPolicy Bypass -File src\Tools\package-videoplayer.ps1
#
# 产出：
#   dist\EddieFlashPlayer-v0.5.7-R1-win-x64\        自包含发布目录
#   dist\EddieFlashPlayer-v0.5.7-R1-win-x64.zip     压缩包
#
# 要求核对（任务书 §14）：
#   - 自包含 .NET 发布（无需安装运行时）；
#   - 引擎首次运行从 mpv.net 官方下载；包含 Locale / portable_config；
#   - 含许可证与第三方声明；不含编译缓存 / NuGet 缓存 / 测试素材 / 源码工程；
#   - 不修改系统文件关联、不注册默认播放器。

$ErrorActionPreference = "Stop"

$toolsDir = $PSScriptRoot
$repoRoot = Split-Path (Split-Path $toolsDir -Parent) -Parent
$devRoot = Split-Path $repoRoot -Parent
$depsRoot = Join-Path $devRoot "deps"
$distRoot = Join-Path $repoRoot "dist" | ForEach-Object { [System.IO.Path]::GetFullPath($_) }

$version = "0.5.7-R1"
$packageName = "EddieFlashPlayer-v$version-win-x64"
$outDir = Join-Path $distRoot $packageName
$zipPath = Join-Path $distRoot "$packageName.zip"

$dotnet = Join-Path $devRoot ".dotnet\dotnet.exe"

if (-not (Test-Path $dotnet)) {
    $dotnet = (Get-Command dotnet -ErrorAction Stop).Source
}

# --- 清理旧产出 ---
foreach ($p in @($outDir, $zipPath)) {
    if (Test-Path $p) {
        Remove-Item $p -Recurse -Force
    }
}

New-Item -ItemType Directory -Force -Path $outDir | Out-Null

# --- 自包含发布 ---
$csproj = Join-Path $repoRoot "src\MpvNet.Windows\MpvNet.Windows.csproj"

& $dotnet publish $csproj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:DebugType=none -p:DebugSymbols=false `
    -o $outDir -v minimal

if ($LASTEXITCODE -ne 0) {
    throw "publish 失败（exit $LASTEXITCODE）"
}

Copy-Item (Join-Path $repoRoot "packaging\config\Locale") (Join-Path $outDir "Locale") -Recurse -Force

Copy-Item (Join-Path $repoRoot "licenses") (Join-Path $outDir "licenses") -Recurse
Copy-Item (Join-Path $repoRoot "NOTICE.md") $outDir
$configDst = Join-Path $outDir "portable_config"
New-Item -ItemType Directory -Force -Path $configDst | Out-Null
Get-ChildItem (Join-Path $repoRoot "packaging\config") |
    Where-Object { $_.Name -ne "Locale" } |
    ForEach-Object { Copy-Item $_.FullName $configDst -Recurse -Force }

# --- 许可证与说明 ---
Copy-Item (Join-Path $repoRoot "License.txt") (Join-Path $outDir "License.txt") -Force

@"
EddieFlashPlayer $version（Windows x64 便携版）
=========================================

基于 mpv.net 7.1.2.0 二次开发（GPL v2，见 License.txt）。
播放引擎：libmpv 0.41。第三方授权和来源见 NOTICE.md 与 licenses 目录。
This product uses MediaInfo library (https://mediaarea.net/MediaInfo), Copyright (c) 2002-2025 MediaArea.net SARL.

启动：双击 EddieFlashPlayer.exe（无需安装、无需管理员权限、不修改系统文件关联）。

配置目录：portable_config\（便携独立，与系统其他 mpv/播放器配置互不污染）。
项目与操作说明：https://github.com/EddieForAI/EddieFlashPlayer
首次启动可通过 GitHub 直连或第三方加速下载 mpv.net 官方便携包（约 109 MiB），校验后仅提取播放引擎和 MediaInfo。以后可离线使用。
First run needs internet access. After setup, local playback works offline.
Offline setup and checksums: https://github.com/EddieForAI/EddieFlashPlayer#building-on-windows

本包不含编译缓存、NuGet 缓存与测试素材。
"@ | Out-File (Join-Path $outDir "README.txt") -Encoding utf8

# 独立更新器使用 Windows 自带的 .NET Framework，避免锁住待替换的运行库。
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /target:winexe /r:System.IO.Compression.dll /r:System.Windows.Forms.dll "/out:$outDir\EfpUpdate.exe" "$toolsDir\EfpUpdate.cs"
if ($LASTEXITCODE) { throw 'Updater build failed' }
$files = Get-ChildItem $outDir -Recurse -File | Where-Object Name -ne 'EfpUpdate.exe' | ForEach-Object {
    (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash + ' ' + $_.FullName.Substring($outDir.Length + 1).Replace('\','/')
}
$files | Set-Content -LiteralPath "$outDir\EfpFiles.txt" -Encoding ascii

New-Item -ItemType File -Path (Join-Path $outDir 'EfpGate') | Out-Null
# --- 压缩 ---
Compress-Archive -Path (Join-Path $outDir "*") -DestinationPath $zipPath -CompressionLevel Optimal

Write-Host ""
Write-Host "打包完成："
Write-Host "  目录：$outDir"
Write-Host "  压缩包：$zipPath"
Get-ChildItem $outDir | ForEach-Object { "  {0}" -f $_.Name }
