# 离线准备 / Offline setup

首次运行可通过 GitHub 直连或第三方加速 gh-proxy.com 下载约 109 MiB 的上游发布包。若播放电脑不能联网，可在另一台电脑上完成以下步骤。不要从第三方 DLL 下载站获取文件。

First launch downloads the 109 MiB upstream archive directly from GitHub or via gh-proxy.com. If the playback PC is offline, use a connected PC for the following steps. Avoid third-party DLL download sites.

1. 在 [mpv.net v7.1.2.0 官方发布页](https://github.com/mpvnet-player/mpv.net/releases/tag/v7.1.2.0) 下载下表中的 x64 ZIP。Download the exact x64 ZIP below from the official release.
2. 核对压缩包的 SHA-256，解压并核对两个 DLL 的 SHA-256。如不匹配，请停止。Verify the ZIP before extracting it, then verify both DLLs. Stop if any hash differs.
3. 将这两个 DLL 复制到 EddieFlashPlayer.exe 所在目录，无需安装 mpv.net。Copy just these two DLLs beside EddieFlashPlayer.exe. Both must be present to skip the download. No mpv.net installation is needed.

| File | SHA-256 |
| --- | --- |
| mpv.net-v7.1.2.0-portable-x64.zip | `33CBA35BC6A8EBBB441A68CB9F3D26C366A2457F6A969CE50B95B0E7DD163431` |
| libmpv-2.dll | `44AF8B7F5FF45CF50DB49B9866FE9238E84C4D935122576C4C6F7CE859226E8A` |
| MediaInfo.dll | `B591AC1B2E08F48BCE81C67B12F82DDB86D8395C16DA9F93E455ED1374DAB02F` |

在文件所在目录使用 PowerShell 检查。Run in the folder containing each file.

```powershell
Get-FileHash .\mpv.net-v7.1.2.0-portable-x64.zip -Algorithm SHA256
Get-FileHash .\libmpv-2.dll, .\MediaInfo.dll -Algorithm SHA256
```

下载失败时请检查 GitHub 连接、可用空间和解压目录写入权限。取消后可重新打开播放器。If setup fails, check GitHub access, free space and write permissions. Start the app again to retry.

[中文说明](README.zh-CN.md) · [English](README.md) · [Notices](NOTICE.md)
