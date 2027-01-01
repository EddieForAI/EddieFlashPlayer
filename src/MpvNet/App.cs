// Modified by EddieForAI for EddieFlashPlayer on 2027-01-01.

using CommunityToolkit.Mvvm.Messaging;

using MpvNet.Extensions;
using MpvNet.Help;
using MpvNet.MVVM;

namespace MpvNet;

public class AppClass
{
    public List<string> TempFiles { get; } = new ();

    public string ConfPath { get => Player.ConfigFolder + "mpvnet.conf"; }
    public string ProcessInstance { get; set; } = "single";
    public string DarkMode { get; set; } = "always";
    public string DarkTheme { get; set; } = "dark";
    public string LightTheme { get; set; } = "light";
    public string StartSize { get; set; } = "height-session";
    public string Language { get; set; } = "system";
    public string CommandLine { get; set; } = Environment.CommandLine;
    public string MenuSyntax { get; set; } = "#menu:";

    public bool AutoLoadFolder { get; set; }
    public bool DebugMode { get; set; }
    public bool Exit { get; set; }
    public bool IsTerminalAttached { get; } = Environment.GetEnvironmentVariable("_started_from_console") == "yes";
    public bool MediaInfo { get; set; } = true;
    public bool Queue { get; set; }
    public bool RememberAudioDevice { get; set; } = true;
    public bool RememberVolume { get; set; } = true;
    public bool RememberWindowPosition { get; set; }

    public int RecentCount { get; set; } = 15;

    public float AutofitAudio { get; set; } = 0.7f;
    public float AutofitImage { get; set; } = 0.8f;
    public float MinimumAspectRatio { get; set; }
    public float MinimumAspectRatioAudio { get; set; }

    /// <summary>画面操作步长配置（mpvnet.conf：view-zoom-step / view-pan-step / view-scale-step）。</summary>
    public double ViewZoomStep { get; set; } = 0.1;
    public double ViewPanStep { get; set; } = 0.01;
    public double ViewScaleStep { get; set; } = 0.02;

    /// <summary>播放列表显示名称模式（mpvnet.conf：playlist-display，
    /// V0.5.2-R1 R5）：filename（默认）/ title。</summary>
    public string PlaylistDisplay { get; set; } = PlaylistNames.ModeFilename;

    /// <summary>播放列表排除扩展名（mpvnet.conf：playlist-exclude-exts，
    /// V0.5.3 问题4）：目录展开/自动填充播放列表时排除这些扩展名的文件
    /// （小写、不区分大小写匹配）。默认与 mpv image-exts 同口径的静态图像
    /// 扩展名——本产品为视频播放器，图片默认不进播放列表；用户可在配置
    /// 编辑器中增删或清空（清空 = 不过滤）。仅作用于自动填充路径，
    /// 用户明确选择的单个文件不受影响。</summary>
    public string[] PlaylistExcludeExts { get; set; } = DefaultPlaylistExcludeExts;

    /// <summary>默认排除扩展名（与 mpv image-exts 默认口径一致）。</summary>
    public static readonly string[] DefaultPlaylistExcludeExts =
        ["avif", "bmp", "gif", "j2k", "jp2", "jpeg", "jpg", "jxl",
         "png", "svg", "tga", "tif", "tiff", "webp"];

    /// <summary>窗口尺寸跟随视频（mpvnet.conf：window-follow-video，
    /// V0.5.3 问题5）：切换文件时把窗口视频显示区域设为视频自然尺寸
    /// （100%），工作区容纳不下时进入最大化；窗口最大化/全屏时视频适应
    /// 窗口/屏幕（不改变窗口状态）。默认开启。</summary>
    public bool WindowFollowVideo { get; set; } = true;

    /// <summary>解析扩展名列表配置值：逗号/分号/空白分隔，小写去重去空。
    /// 空值 = 空列表（不过滤）。</summary>
    public static string[] ParseExtensionList(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return [];

        return value
            .Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(i => i.Trim().ToLowerInvariant())
            .Where(i => i.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>当前生效的画面预设表（用户编辑后的表优先，否则默认表）。</summary>
    public List<ViewPreset> ViewPresets => Settings.ViewPresets is { Count: > 0 } presets ? presets : DefaultViewPresets.Create();

    readonly ExtensionLoader _extensionManager = new ExtensionLoader();

    AppSettings? _settings;

    public AppClass()
    {
        _extensionManager.UnhandledException +=  ex => Terminal.WriteError(ex);

        StrongReferenceMessenger.Default.Register<MainWindowIsLoadedMessage>(this, (r, msg) =>
        {
            TaskHelp.Run(() => _extensionManager.LoadFolder(Player.ConfigFolder + "extensions"));
        });
    }

    public AppSettings Settings => _settings ??= SettingsManager.Load();

    /// <summary>保存运行时设置（settings.xml）。</summary>
    public void SaveSettings() => SettingsManager.Save(Settings);

    public void Init()
    {
        var useless1 = Player.ConfigFolder;
        var useless2 = Player.Conf;

        foreach (var i in Conf)
            ProcessProperty(i.Key, i.Value, true);

        if (DebugMode)
        {
            string filePath = Player.ConfigFolder + "MpvNet-debug.log";

            if (File.Exists(filePath))
                File.Delete(filePath);

            Trace.Listeners.Add(new TextWriterTraceListener(filePath));
            Trace.AutoFlush = true;
        }

        Player.Shutdown += Player_Shutdown;
        Player.Initialized += Player_Initialized;
    }

    public static string About =>
        $"{AppInfo.Product} v{AppInfo.Informational}" + GetLastWriteTime(Environment.ProcessPath!) + BR +
        $"基于 mpv.net 7.1.2.0 (Copyright (C) 2000-2024 mpv.net/mpv/mplayer)\n" +
        $"{Player.GetPropertyString("mpv-version")}" + GetLastWriteTime(Folder.Startup + "libmpv-2.dll") + "\n" +
        $"ffmpeg {Player.GetPropertyString("ffmpeg-version")}\n" +
        $"MediaInfo v{FileVersionInfo.GetVersionInfo(Folder.Startup + "MediaInfo.dll").FileVersion}" +
        $"{GetLastWriteTime(Folder.Startup + "MediaInfo.dll")}" + "\n" + "GPL v2 License";

    static string GetLastWriteTime(string path) => $" ({File.GetLastWriteTime(path).ToShortDateString()})";

    void Player_Initialized()
    {
        if (RememberVolume)
        {
            Player.SetPropertyInt("volume", Settings.Volume);
            Player.SetPropertyString("mute", Settings.Mute);
        }

        if (RememberAudioDevice && Settings.AudioDevice != "")
            Player.SetPropertyString("audio-device", Settings.AudioDevice);

        // V0.5.2-R1 R5：播放列表显示名称模式暴露给 Lua 脚本
        Player.SetPropertyString("user-data/videoplayer/playlist-display",
            PlaylistNames.NormalizeMode(PlaylistDisplay));
    }

    /// <summary>
    /// 写入 mpvnet.conf 单个键值：存在同名行则替换，否则追加。
    /// 其余行（含中文注释）原样保留（V0.5.2-R1 R5）。
    /// </summary>
    public void WriteConfValue(string name, string value)
    {
        try
        {
            string path = ConfPath;

            string[] lines = File.Exists(path) ? File.ReadAllLines(path) : [];
            bool found = false;

            for (int i = 0; i < lines.Length; i++)
            {
                int eq = lines[i].IndexOf('=');

                if (eq > 0 &&
                    string.Equals(lines[i][..eq].Trim().TrimStart('-', ' '), name,
                        StringComparison.OrdinalIgnoreCase))
                {
                    lines[i] = name + "=" + value;
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                var updated = new List<string>(lines) { name + "=" + value };
                lines = updated.ToArray();
            }

            File.WriteAllLines(path, lines, new System.Text.UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            Terminal.WriteError(ex);
        }
    }

    void Player_Shutdown()
    {
        Settings.Volume = Player.GetPropertyInt("volume");
        Settings.Mute = Player.GetPropertyString("mute");

        SettingsManager.Save(Settings);

        foreach (string file in TempFiles)
            FileHelp.Delete(file);
    }

    Dictionary<string, string>? _Conf;

    public Dictionary<string, string> Conf {
        get {
            if (_Conf == null)
            {
                _Conf = new Dictionary<string, string>();

                if (File.Exists(ConfPath))
                    foreach (string i in File.ReadAllLines(ConfPath))
                        if (i.Contains('=') && !i.StartsWith("#"))
                            _Conf[i[..i.IndexOf("=")].Trim()] = i[(i.IndexOf("=") + 1)..].Trim();
            }

            return _Conf;
        }
    }

    public bool ProcessProperty(string name, string value, bool writeError = false)
    {
        switch (name)
        {
            case "auto-load-folder": AutoLoadFolder = value == "yes"; return true;
            case "autofit-audio": AutofitAudio = value.Trim('%').ToInt(70) / 100f; return true;
            case "autofit-image": AutofitImage = value.Trim('%').ToInt(80) / 100f; return true;
            case "dark-mode": DarkMode = value; return true;
            case "dark-theme": DarkTheme = value.Trim('\'', '"'); return true;
            case "debug-mode": DebugMode = value == "yes"; return true;
            case "language": Language = value; return true;
            case "light-theme": LightTheme = value.Trim('\'', '"'); return true;
            case "media-info": MediaInfo = value == "yes"; return true;
            case "menu-syntax": MenuSyntax = value; return true;
            case "minimum-aspect-ratio-audio": MinimumAspectRatioAudio = value.ToFloat(); return true;
            case "minimum-aspect-ratio": MinimumAspectRatio = value.ToFloat(); return true;
            case "process-instance": ProcessInstance = value; return true;
            case "queue": Queue = value == "yes"; return true;
            case "recent-count": RecentCount = value.ToInt(15); return true;
            case "remember-audio-device": RememberAudioDevice = value == "yes"; return true;
            case "remember-volume": RememberVolume = value == "yes"; return true;
            case "remember-window-position": RememberWindowPosition = value == "yes"; return true;
            case "start-size": StartSize = value; return true;
            case "playlist-display": PlaylistDisplay = PlaylistNames.NormalizeMode(value); return true;
            // V0.5.3 问题4/5：播放列表排除扩展名 + 窗口尺寸跟随视频
            case "playlist-exclude-exts": PlaylistExcludeExts = ParseExtensionList(value); return true;
            case "window-follow-video": WindowFollowVideo = value == "yes"; return true;
            case "view-zoom-step": ViewZoomStep = Math.Clamp((double)value.ToFloat(), 0.01, 2); return true;
            case "view-pan-step": ViewPanStep = Math.Clamp((double)value.ToFloat(), 0.001, 0.5); return true;
            case "view-scale-step": ViewScaleStep = Math.Clamp((double)value.ToFloat(), 0.005, 0.5); return true;

            default:
                if (writeError)
                    Terminal.WriteError($"unknown MpvNet.conf property: {name}");

                return false;
        }
    }

    public static (string Title, string Path) GetTitleAndPath(string input)
    {
        if (input.Contains('|'))
        {
            var a = input.Split('|');
            return (a[1], a[0]);
        }

        return (input, input);
    }

    InputConf? _inputConf;

    public InputConf InputConf => _inputConf ??= new InputConf(Player.ConfigFolder + "input.conf");

    public void ApplyShowMenuFix()
    {
        if (Settings.ShowMenuFixApplied)
            return;

        if (File.Exists(InputConf.Path))
        {
            string content = File.ReadAllText(InputConf.Path);

            if (!content.Contains("script-message mpvnet show-menu") &&
                !content.Contains("script-message-to mpvnet show-menu"))

                File.WriteAllText(InputConf.Path, BR + content.Trim() + BR +
                    "MBTN_Right script-message-to mpvnet show-menu" + BR);
        }

        Settings.ShowMenuFixApplied = true;
    }

    public void ApplyInputDefaultBindingsFix()
    {
        if (Settings.InputDefaultBindingsFixApplied)
            return;

        if (File.Exists(Player.ConfPath))
        {
            string content = File.ReadAllText(Player.ConfPath);

            if (content.Contains("input-default-bindings = no"))
                File.WriteAllText(ConfPath, content.Replace("input-default-bindings = no", ""));

            if (content.Contains("input-default-bindings=no"))
                File.WriteAllText(ConfPath, content.Replace("input-default-bindings=no", ""));
        }

        Settings.InputDefaultBindingsFixApplied = true;
    }
}
