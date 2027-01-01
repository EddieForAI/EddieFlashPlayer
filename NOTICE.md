# EddieFlashPlayer | Copyright and distribution

EddieFlashPlayer is a modified version of [mpv.net](https://github.com/mpvnet-player/mpv.net), maintained by [EddieForAI](https://github.com/EddieForAI). Programming assistance by OpenAI Codex. Original authors retain their copyrights. Distributed under [GNU GPL version 2](License.txt), without warranty. Modified for EddieFlashPlayer on 2027-01-01. Changes include the playlist, keyboard and mouse controls, display geometry, OSC, translations, branding, first-run setup and user-confirmed updates.

## Code and components

- Source and build scripts for this version: https://github.com/EddieForAI/EddieFlashPlayer/tree/v0.5.7-R1
- Player base: mpv.net 7.1.2.0 and subsequent upstream source changes through ef45bae. See [upstream README](README.upstream.md).
- The OSC, selection and stats Lua scripts derive from [mpv](https://github.com/mpv-player/mpv/tree/85bf9f4ff/player/lua). See [mpv copyright](licenses/mpv-Copyright.txt) and [GPL v2](License.txt).
- .NET 10 runtime and Windows Desktop runtime, CommunityToolkit.Mvvm 8.4.0, Microsoft.Xaml.Behaviors.Wpf 1.1.135 and NGettext 0.6.7 use MIT terms. See the license and third-party notice files in [licenses](licenses/).

## External playback components

This release does not ship the native playback libraries. First run downloads the [official mpv.net v7.1.2.0 Windows x64 archive](https://github.com/mpvnet-player/mpv.net/releases/tag/v7.1.2.0) over HTTPS. Setup uses GitHub directly or the third-party accelerator gh-proxy.com (default for zh-CN). The selected service receives the request. Automatic update checks contact the GitHub Releases API and can be disabled in Help. No local media or playlist is sent. An existing installation with both libraries present skips this step.

- libmpv-2.dll reports mpv v0.41.0-60-g85bf9f4ff and FFmpeg N-122394-g272c273d3. See [mpv](https://github.com/mpv-player/mpv/tree/85bf9f4ff), [FFmpeg](https://github.com/FFmpeg/FFmpeg/tree/272c273d3) and [build project](https://github.com/shinchiro/mpv-winbuild-cmake). These are project references, not a claim to have complete corresponding sources for the external binary.
- This product uses [MediaInfo](https://mediaarea.net/MediaInfo) library, Copyright (c) 2002-2025 MediaArea.net SARL. See [MediaInfoLib 25.10 terms](licenses/MediaInfoLib.html).

Do not repackage a populated application folder without reviewing the distribution terms for the added components.
