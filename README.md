<img src="src/MpvNet.Windows/EddieFlashPlayer.png" width="96" alt="EddieFlashPlayer">

# EddieFlashPlayer

[**Download for Windows x64**](https://github.com/EddieForAI/EddieFlashPlayer/releases/latest) · [简体中文](README.zh-CN.md) · [EddieForAI](https://github.com/EddieForAI)

A Windows video player for reviewing large folders of clips. Step through a shoot with Page Up and Page Down, rotate a whole batch once, and zoom into a detail without stopping playback.

## Getting started

1. Download the **win-x64.zip** asset from [Releases](https://github.com/EddieForAI/EddieFlashPlayer/releases/latest), extract the entire ZIP to a writable folder and run **EddieFlashPlayer.exe**. No separate .NET installation is needed.
2. **The first launch needs internet access.** To keep the native engine distribution with its upstream provider, the app fetches the [official mpv.net 7.1.2.0 x64 ZIP](https://github.com/mpvnet-player/mpv.net/releases/tag/v7.1.2.0) (109 MiB). It verifies the ZIP and both DLLs with SHA-256, then keeps only libmpv-2.dll and MediaInfo.dll. Local playback works offline after setup. [Manual offline setup and hashes](SETUP.md).
3. Press **F3** to open a video or drop a folder onto the window. The playlist opens alongside the video and follows the current clip. Settings stay in portable_config.

The one-pixel line at the bottom shows playback in blue and buffered ranges in gray. Move the pointer over the video to reveal a full-width seek bar. Player screenshots omit the progress line.

## Updates

On zh-CN systems, setup defaults to the third-party gh-proxy.com accelerator. GitHub direct is also available. Switching restarts the download. Both routes use the same pinned SHA-256 hashes.

From v0.5.6, the player checks GitHub Releases at launch once a day. Read the release notes and choose **Update now** (downloads, closes and restarts the player), **Remind me later** (after 24 hours), or **Skip this version**. Use Help to change automatic checks or check manually, including skipped versions. Close other player instances before updating.

Updates verify the GitHub asset digest and replace packaged files in place. Edited settings, personal files, engine DLLs and shortcut targets stay in place. Temporary rollback files are removed after installation. Older builds require a one-time manual upgrade.

## Multiple audio outputs (experimental, off by default)

Press F5 and open **Audio → 多音频输出**. Enable the feature, choose at least two WASAPI endpoints and configure each independently. Close the editor to apply changes and reopen it to see negotiated formats. Disabling restores normal single-device playback. No extra downloads are required.

- Stereo PCM uses the Windows shared format or an exclusive rate of 32, 44.1, 48, 88.2, 96, 176.4 or 192 kHz.
- Exclusive bitstream output requires compatible hardware and AC-3, E-AC-3, DTS, DTS-HD or TrueHD audio at normal playback speed. Turn down the receiver first and control volume there. Incompatible routes stop instead of switching formats.
- Local files and network shares with embedded audio are supported. Streams and external audio use normal single-device playback. Each output reads the file independently and follows the main clock. Expect extra I/O and possible timing differences between devices.

## Keyboard and mouse

| Action | Default control |
| --- | --- |
| Previous / next video | Page Up / Page Down |
| Play / pause | Space or single click |
| Toggle fullscreen | Enter or double click |
| Rotate clockwise by 90° | Alt+K |
| Zoom into a selection / pan | Ctrl+drag / Alt+drag |
| Set loop start / end / clear | `[` / `]` / `\` |
| Settings / playlist | F5 / F6 |
| Keyframe seek | ← / → 5 s, Ctrl 30 s, Shift 60 s |
| Volume | ↑ / ↓ |
| Toggle actual pixels / fit, cycle presets | NumPad 7, NumPad 0 |
| Toggle automatic start position | J |
| Screenshot with / without subtitles | S / Shift+S |

Manual rotation stays in effect across clips in either direction. Press Alt+K again to continue rotating.

## Building on Windows

Install the .NET 10 SDK and use PowerShell on Windows x64. Run from the repository root. The portable ZIP is written to dist/. Native libraries are obtained at first launch or via [offline setup](SETUP.md).

```powershell
./lang/po2mo.ps1
./src/Tools/build-videoplayer.ps1
dotnet test src/VideoPlayer.Tests -c Release
./src/Tools/package-videoplayer.ps1
```

## Credits and license

Project lead [EddieForAI](https://github.com/EddieForAI). Programming assistance by OpenAI Codex. Based on [mpv.net 7.1.2.0](https://github.com/mpvnet-player/mpv.net/tree/v7.1.2.0), powered by [mpv](https://github.com/mpv-player/mpv), with metadata from [MediaInfo](https://mediaarea.net/MediaInfo). See the [GPL v2 license](License.txt) and [upstream README](README.upstream.md). See [third-party notices and source information](NOTICE.md).

## Shortcuts and seeking

Press F5 and select 快捷键 to check key assignments and export or import custom bindings. Under Playback → 时间跨度, set the three seek intervals and optional start time or percentage. J toggles this setting for future files and persists across restarts. The player chooses the nearest keyframe, preferring the earlier one on ties. Short clips start at zero if the target exceeds their duration. A probe timeout falls back to a regular keyframe seek with an on-screen notice.
