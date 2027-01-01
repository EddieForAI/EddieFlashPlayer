<img src="src/MpvNet.Windows/EddieFlashPlayer.png" width="96" alt="EddieFlashPlayer">

# EddieFlashPlayer

[**下载 Windows x64 便携版**](https://github.com/EddieForAI/EddieFlashPlayer/releases/latest) · [English](README.md) · [EddieForAI](https://github.com/EddieForAI)

为连续浏览和筛选大量视频设计的 Windows 播放器。用 Page Up 和 Page Down 快速切换片段，遇到一批方向相同的竖拍素材，旋转一次就能接着看。需要看清细节时，可以直接框选放大。

## 开始使用

1. 从 [Releases](https://github.com/EddieForAI/EddieFlashPlayer/releases/latest) 下载文件名以 **win-x64.zip** 结尾的便携包，完整解压到可写目录，双击 **EddieFlashPlayer.exe**。无需另装 .NET。
2. **首次启动需要联网。** 为遵守开源分发要求，原生引擎由上游提供。播放器会下载 [mpv.net 7.1.2.0 官方 x64 便携包](https://github.com/mpvnet-player/mpv.net/releases/tag/v7.1.2.0)（约 109 MiB），对压缩包和两个 DLL 做 SHA-256 校验，仅保留 libmpv-2.dll 和 MediaInfo.dll。之后可以离线播放本地视频。[手动离线准备与校验值](SETUP.md)。
3. 按 **F3** 打开视频，或把文件夹拖入窗口。播放列表默认打开，自动跟随当前条目。设置保存在 portable_config 目录中。

窗口底部的单像素细线用蓝色显示已播放部分、深灰色显示缓存范围。鼠标移入画面时，细线切换为全宽进度条。播放器自带的截图功能会排除细线。

## 检查与安装更新

简体中文（zh-CN）系统首次下载引擎默认使用第三方加速 gh-proxy.com，也可切换 GitHub 官方直连。切换后重新下载，两条线路使用相同的内置 SHA-256 校验值。

从 v0.5.6 起，启动时每天自动检查一次 GitHub 正式版。阅读更新说明后，可选「立即更新」（下载完成后关闭并重启播放器）、「稍后提醒」（24 小时后再次启动时提示）或「跳过此版本」。帮助菜单可关闭自动检查，也可手动查看已跳过的版本。更新前请关闭其他播放器实例。

更新包按 GitHub 提供的 SHA-256 校验，在原目录替换程序文件，保留修改过的设置、自建文件、引擎和原快捷方式目标。安装成功后清除临时备份。更早版本需要先手动升级一次。

## 多音频输出（实验性，默认关闭）

按 F5 → 音频 → 多音频输出，启用后勾选至少两台 WASAPI 设备，分别选择双声道 PCM 或源码透传，关闭配置编辑器时保存并应用。再次打开可查看实际输出格式。禁用后恢复原单设备设置。无需额外下载组件。

- PCM 可用系统共享模式，或选择独占采样率（32、44.1、48、88.2、96、176.4、192 kHz）。设备不支持时该路停止。
- 透传为独占模式，要求设备与接收端均支持源格式（AC-3、E-AC-3、DTS、DTS-HD、TrueHD）。请先调低功放音量，再在功放调节音量。非正常倍速时暂停透传。透传失败不会改播 PCM。
- 适用于本地和共享文件的内置音轨。流媒体和外挂音轨走普通单路。每个输出单独读取文件并跟随主播放时钟，会增加磁盘或网络读取量。不同设备时钟和硬件延迟可能导致回声，不保证采样级同步。

## 常用操作

| 操作 | 默认按键 |
| --- | --- |
| 上一个 / 下一个 | Page Up / Page Down |
| 播放 / 暂停 | 空格或单击画面 |
| 全屏 / 退出全屏 | 回车或双击画面 |
| 顺时针旋转 90° | Alt+K |
| 框选放大 / 平移 | Ctrl+左键拖动 / Alt+左键拖动 |
| 设置循环起点 / 终点 / 清除 | `[` / `]` / `\` |
| 设置 / 播放列表 | F5 / F6 |
| 后退 / 前进（关键帧） | ← / → 默认 5 秒，Ctrl 30 秒，Shift 60 秒 |
| 音量增减 | ↑ / ↓ |
| 像素点对点与等比适应切换 / 循环预设 | 小键盘 7 / 0 |
| 切换文件打开后自动定位 | J |
| 带字幕截图 / 无字幕截图 | S / Shift+S |

手动旋转状态在向前和向后切换时都会保留，继续按 Alt+K 即可改变方向。

## 在 Windows 上构建

在 Windows x64 上安装 .NET 10 SDK，使用 PowerShell 在仓库根目录执行以下命令。便携包输出到 dist/。原生库在首次启动时获取，也可以[手动离线准备](SETUP.md)。

```powershell
./lang/po2mo.ps1
./src/Tools/build-videoplayer.ps1
dotnet test src/VideoPlayer.Tests -c Release
./src/Tools/package-videoplayer.ps1
```

## 致谢与授权

项目由 [EddieForAI](https://github.com/EddieForAI) 主导，OpenAI Codex 协助编程。基于 [mpv.net 7.1.2.0](https://github.com/mpvnet-player/mpv.net/tree/v7.1.2.0) 二次开发，使用 [mpv](https://github.com/mpv-player/mpv) 播放引擎和 [MediaInfo](https://mediaarea.net/MediaInfo) 媒体信息库。详见 [GPL v2 许可证](License.txt) 与[上游项目说明](README.upstream.md)。第三方组件的授权与源码信息见 [NOTICE.md](NOTICE.md)。

## 快捷键与时间跨度

F5 → 快捷键中选中功能，按组合键查看占用，可导出和导入本页的自定义绑定。F5 → 播放 → 时间跨度可调整三组秒数。文件打开后自动定位默认关闭，按 J 切换并记住状态。开启后，下一个文件按秒数或百分比寻找最近关键帧，等距选前一帧。目标超出片长时从头播放，探测超时回退到普通关键帧定位并提示。
