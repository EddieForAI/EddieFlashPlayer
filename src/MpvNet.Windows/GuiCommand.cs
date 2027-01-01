// Modified by EddieForAI for EddieFlashPlayer on 2027-01-01.

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows;

using MpvNet.Extensions;
using MpvNet.Windows.WinForms;
using MpvNet.Windows.WPF.Views;
using MpvNet.Windows.WPF;
using MpvNet.Windows.WPF.MsgBox;
using MpvNet.Windows.Help;
using MpvNet.Help;

namespace MpvNet;

public class GuiCommand
{
    Dictionary<string, Action<IList<string>>>? _commands;

    public event Action<float>? ScaleWindow;
    public event Action<string>? MoveWindow;
    public event Action<float>? WindowScaleNet;
    public event Action? ShowMenu;

    public static GuiCommand Current { get; } = new();

    // 左键单击/双击仲裁（任务书 §10.1/§10.5）：
    // 单击延迟执行播放/暂停，双击到来时取消暂停、执行全屏，
    // 保证双击全屏不会额外暂停视频。
    System.Windows.Forms.Timer? _vpClickTimer;
    DateTime _lastDblClickUtc;

    public Dictionary<string, Action<IList<string>>> Commands => _commands ??= new()
    {
        ["add-to-path"] = args => AddToPath(),
        ["edit-conf-file"] = EditCongFile,
        ["load-audio"] = LoadAudio,
        ["load-sub"] = LoadSubtitle,
        ["move-window"] = args => MoveWindow?.Invoke(args[0]),
        ["open-clipboard"] = OpenFromClipboard,
        ["open-files"] = OpenFiles,
        ["open-optical-media"] = Open_DVD_Or_BD_Folder,
        ["reg-file-assoc"] = RegisterFileAssociations,
        ["remove-from-path"] = args => RemoveFromPath(),
        ["scale-window"] = args => ScaleWindow?.Invoke(float.Parse(args[0], CultureInfo.InvariantCulture)),
        ["check-update"] = args => Windows.PlayerUpdates.Check(true),
        ["auto-update"] = args => Windows.PlayerUpdates.Configure(),
        ["show-about"] = args => ShowDialog(typeof(AboutWindow)),
        ["show-bindings"] = args => ShowBindings(),
        ["show-commands"] = args => ShowCommands(),
        ["show-conf-editor"] = args => ShowDialog(typeof(ConfWindow)),
        ["show-decoders"] = args => ShowDecoders(),
        ["show-demuxers"] = args => ShowDemuxers(),
        ["show-info"] = args => ShowMediaInfo(new[] { "osd" }),
        ["show-input-editor"] = args =>
        {
            var editor = new ConfWindow();
            new WindowInteropHelper(editor).Owner = MainForm.Instance!.Handle;
            editor.SelectShortcuts();
            editor.ShowDialog();
        },
        ["show-keys"] = args => ShowKeys(),
        ["show-media-info"] = ShowMediaInfo,
        ["show-menu"] = args => ShowMenu?.Invoke(),
        ["show-profiles"] = args => Msg.ShowInfo(Player.GetProfiles()),
        ["show-properties"] = args => Player.Command("script-binding select2/show-properties"),
        ["show-protocols"] = args => ShowProtocols(),
        ["window-scale"] = args => WindowScaleNet?.Invoke(float.Parse(args[0], CultureInfo.InvariantCulture)),

        // ---- EddieFlashPlayer 产品命令 ----

        // F4 关闭当前视频文件
        ["close-file"] = args => Player.Command("stop"),

        // Alt+K 顺时针旋转 90°（0→90→180→270→0，OSD 提示，跨文件继承）
        ["rotate-video"] = args => Player.VideoView.RotateClockwise(),

        // AB 区段循环（[ ] \）
        ["ab-set-a"] = args => Player.AbLoop.SetA(),
        ["ab-set-b"] = args => Player.AbLoop.SetB(),
        ["ab-clear"] = args => Player.AbLoop.Clear(),

        // 数字小键盘画面控制（步长集中配置）
        ["view-pixel"] = args => Player.VideoView.TogglePixel(),
        ["view-zoom-in"] = args => Player.VideoView.ZoomIn(),
        ["view-zoom-out"] = args => Player.VideoView.ZoomOut(),
        ["view-width-in"] = args => Player.VideoView.StretchWidthIn(),
        ["view-width-out"] = args => Player.VideoView.StretchWidthOut(),
        ["view-height-in"] = args => Player.VideoView.StretchHeightIn(),
        ["view-height-out"] = args => Player.VideoView.StretchHeightOut(),
        ["view-reset"] = args => Player.VideoView.Reset(),
        ["view-center"] = args => Player.VideoView.Center(),
        ["view-move"] = args => Player.VideoView.Move(args.Count > 0 ? args[0] : ""),
        ["view-preset-cycle"] = args => Player.VideoView.CyclePreset(),
        ["view-preset-apply"] = args =>
        {
            if (args.Count > 0 && int.TryParse(args[0], out int index))
                Player.VideoView.ApplyPreset(index);
        },
        ["edit-view-presets"] = args => ShowViewPresets(),

        // 主键盘 1~6 窗口尺寸（V0.5.2-R1 需求3）
        ["window-size"] = args =>
        {
            if (args.Count > 0 && int.TryParse(args[0], out int mode))
                MainForm.Instance?.ApplyWindowSize(mode);
        },

        // 右侧停靠播放列表开关（V0.5.2-R1 需求6）
        ["toggle-playlist"] = args => MainForm.Instance?.TogglePlaylist(),

        // 播放列表显示名称切换（V0.5.2-R1 需求5）：持久化 + 即时刷新
        ["playlist-display"] = args =>
        {
            string mode = args.Count > 0
                ? PlaylistNames.NormalizeMode(args[0])
                : PlaylistNames.ModeFilename;

            App.PlaylistDisplay = mode;
            App.WriteConfValue("playlist-display", mode);

            Player.SetPropertyString("user-data/videoplayer/playlist-display", mode);

            Player.VideoView.ShowOsd(mode == PlaylistNames.ModeTitle
                ? "播放列表显示名称：媒体内嵌标题"
                : "播放列表显示名称：原始文件名");
        },

        // 左键单击/双击仲裁
        ["vp-click"] = args => VpClick(),
        ["vp-dblclick"] = args => VpDblClick(),


        // deprecated
        ["show-recent"] = args => ShowRemoved(), // deprecated
        ["quick-bookmark"] = args => QuickBookmark(), // deprecated
        ["show-history"] = args => ShowHistory(), // deprecated
        ["show-playlist"] = args => Player.Command("script-binding select2/select-playlist"), // deprecated
        ["show-command-palette"] = args => Player.Command("script-binding select2/select-binding"), // deprecated
        ["show-audio-tracks"] = args => Player.Command("script-binding select2/select-aid"), // deprecated
        ["show-subtitle-tracks"] = args => Player.Command("script-binding select2/select-sid"), // deprecated
        ["show-audio-devices"] = args => Player.Command("script-binding select2/select-audio-device"), // deprecated
    };

    void ShowDialog(Type winType)
    {
        Window? win = Activator.CreateInstance(winType) as Window;
        new WindowInteropHelper(win).Owner = MainForm.Instance!.Handle;
        win?.ShowDialog();
    }

    // ------------------------------------------------------------------
    // EddieFlashPlayer 产品命令实现
    // ------------------------------------------------------------------

    /// <summary>左键单击：延迟 380ms 播放/暂停；若双击到来则取消（见 VpDblClick）。</summary>
    void VpClick()
    {
        if (_vpClickTimer == null)
        {
            _vpClickTimer = new System.Windows.Forms.Timer();
            _vpClickTimer.Interval = 380;
            _vpClickTimer.Tick += (sender, e) =>
            {
                _vpClickTimer!.Stop();

                // 双击刚发生过则不再暂停（防止杂散事件）
                if ((DateTime.UtcNow - _lastDblClickUtc).TotalMilliseconds < 450)
                    return;

                Player.Command("cycle pause");
            };
        }

        _vpClickTimer.Stop();
        _vpClickTimer.Start();
    }

    /// <summary>左键双击：取消待执行的暂停，切换全屏。</summary>
    void VpDblClick()
    {
        _lastDblClickUtc = DateTime.UtcNow;
        _vpClickTimer?.Stop();
        Player.Command("cycle fullscreen");
    }

    /// <summary>画面预设编辑器。</summary>
    void ShowViewPresets()
    {
        using var window = new MpvNet.Windows.WinForms.PresetWindow();
        window.ShowDialog(MainForm.Instance);
    }

    void LoadSubtitle(IList<string> args)
    {
        using var dialog = new OpenFileDialog();
        string path = Player.GetPropertyString("path");

        if (File.Exists(path))
            dialog.InitialDirectory = Path.GetDirectoryName(path);

        dialog.Multiselect = true;

        if (dialog.ShowDialog() == DialogResult.OK)
            foreach (string filename in dialog.FileNames)
                Player.CommandV("sub-add", filename);
    }

    void OpenFiles(IList<string> args)
    {
        bool append = false;

        foreach (string arg in args)
            if (arg == "append")
                append = true;

        using var dialog = new OpenFileDialog() { Multiselect = true };

        if (dialog.ShowDialog() == DialogResult.OK)
            Player.LoadFiles(dialog.FileNames, true, append);
    }

    void Open_DVD_Or_BD_Folder(IList<string> args)
    {
        var dialog = new FolderBrowserDialog();

        if (dialog.ShowDialog() == DialogResult.OK)
            Player.LoadDiskFolder(dialog.SelectedPath);
    }

    void EditCongFile(IList<string> args)
    {
        string file = Player.ConfigFolder + args[0];

        if (!File.Exists(file))
        {
            string msg = $"{args[0]} does not exist. Would you like to create it?";

            if (Msg.ShowQuestion(msg) == MessageBoxResult.OK)
                File.WriteAllText(file, "");
        }
        
        if (File.Exists(file))
            ProcessHelp.ShellExecute(WinApiHelp.GetAppPathForExtension("txt"), "\"" + file + "\"");
    }

    void ShowTextWithEditor(string name, string text)
    {
        string file = Path.Combine(Path.GetTempPath(), name + ".txt");
        App.TempFiles.Add(file);
        File.WriteAllText(file, BR + text.Trim() + BR);
        ProcessHelp.ShellExecute(WinApiHelp.GetAppPathForExtension("txt"), "\"" + file + "\"");
    }

    void ShowCommands()
    {
        string json = Core.GetPropertyString("command-list");
        var enumerator = JsonDocument.Parse(json).RootElement.EnumerateArray();
        var commands = enumerator.OrderBy(it => it.GetProperty("name").GetString());
        StringBuilder sb = new StringBuilder();

        foreach (var cmd in commands)
        {
            sb.AppendLine();
            sb.AppendLine(cmd.GetProperty("name").GetString());

            foreach (var args in cmd.GetProperty("args").EnumerateArray())
            {
                string value = args.GetProperty("name").GetString() + " <" +
                    args.GetProperty("type").GetString()!.ToLower() + ">";

                if (args.GetProperty("optional").GetBoolean())
                    value = "[" + value + "]";

                sb.AppendLine("    " + value);
            }
        }

        string header = BR +
            "https://mpv.io/manual/master/#list-of-input-commands" + BR;

        ShowTextWithEditor("Input Commands", header + sb.ToString());
    }

    void ShowKeys() =>
        ShowTextWithEditor("Keys", Core.GetPropertyString("input-key-list").Replace(",", BR));

    void ShowProtocols() =>
        ShowTextWithEditor("Protocols", Core.GetPropertyString("protocol-list").Replace(",", BR));

    void ShowDecoders() =>
        ShowTextWithEditor("Decoders", Core.GetPropertyOsdString("decoder-list").Replace(",", BR));

    void ShowDemuxers() =>
        ShowTextWithEditor("Demuxers", Core.GetPropertyOsdString("demuxer-lavf-list").Replace(",", BR));

    void OpenFromClipboard(IList<string> args)
    {
        bool append = args.Count == 1 && args[0] == "append";

        if (System.Windows.Forms.Clipboard.ContainsFileDropList())
        {
            string[] files = System.Windows.Forms.Clipboard.GetFileDropList().Cast<string>().ToArray();
            Player.LoadFiles(files, false, append);

            if (append)
                Player.CommandV("show-text", _("Files/URLs were added to the playlist"));
        }
        else
        {
            string clipboard = System.Windows.Forms.Clipboard.GetText();
            List<string> files = [];

            foreach (string i in clipboard.Split(BR.ToCharArray(), StringSplitOptions.RemoveEmptyEntries))
            {
                if (i.Contains("://") || File.Exists(i))
                    files.Add(i);
            }

            if (files.Count == 0)
            {
                Terminal.WriteError(_("The clipboard does not contain a valid URL or file."));
                return;
            }

            Player.LoadFiles(files.ToArray(), false, append);

            if (append)
                Player.CommandV("show-text", _("Files/URLs were added to the playlist"));
        }
    }

    void LoadAudio(IList<string> args)
    {
        using var dialog = new OpenFileDialog();
        string path = Player.GetPropertyString("path");

        if (File.Exists(path))
            dialog.InitialDirectory = Path.GetDirectoryName(path);

        dialog.Multiselect = true;

        if (dialog.ShowDialog() != DialogResult.OK)
            return;

        foreach (string i in dialog.FileNames)
        {
            Player.CommandV("audio-add", i);
        }
    }

    void RegisterFileAssociations(IList<string> args)
    {
        string perceivedType = args[0];
        string[] extensions = Array.Empty<string>();

        switch (perceivedType)
        {
            case "video": extensions = FileTypes.GetVideoExts(); break;
            case "audio": extensions = FileTypes.GetAudioExts(); break;
            case "image": extensions = FileTypes.GetImgExts(); break;
        }

        try
        {
            using Process proc = new Process();
            proc.StartInfo.FileName = Environment.ProcessPath;
            proc.StartInfo.Arguments = "--register-file-associations " +
                perceivedType + " " + string.Join(" ", extensions);
            proc.StartInfo.Verb = "runas";
            proc.StartInfo.UseShellExecute = true;
            proc.Start();
            proc.WaitForExit();

            if (proc.ExitCode == 0)
            {
                string msgRestart = _("File Explorer icons will refresh after process restart.");

                if (perceivedType == "unreg")
                    Msg.ShowInfo(_("File associations were successfully removed.") + BR2 + msgRestart);
                else
                    Msg.ShowInfo(_("File associations were successfully created.") + BR2 + msgRestart);
            }
            else
                Msg.ShowError(_("Error creating file associations."));
        }
        catch { }
    }

    class Obj
    {
        public string title { get; set; } = "";
        public int selected_index { get; set; } = 0;
        public Item[] items { get; set; } = [];
    }

    class Item
    {
        public string[] value  { get; set; } = [];
        public string title { get; set; } = "";
        public string hint { get; set; } = "";
    }

    void ShowMediaInfo(IList<string> args)
    {
        if (Player.PlaylistPos == -1)
            return;

        bool full = args.Contains("full");
        bool raw = args.Contains("raw");
        bool editor = args.Contains("editor");
        bool osd = args.Contains("osd") || args == null || args.Count == 0;

        long fileSize = 0;

        string text = "";
        string path = Player.GetPropertyString("path");

        if (File.Exists(path) && osd)
        {
            if (FileTypes.IsAudio(path.Ext))
            {
                text = Player.GetPropertyOsdString("filtered-metadata");
                Player.CommandV("show-text", text, "5000");
                return;
            }
            else if (FileTypes.IsImage(path.Ext))
            {
                fileSize = new FileInfo(path).Length;

                // V0.5.2-R1 需求2：文件信息标签中文化
                text = _("Width: ") + Player.GetPropertyInt("width") + "\n" +
                       _("Height: ") + Player.GetPropertyInt("height") + "\n" +
                       _("Size: ") + Convert.ToInt32(fileSize / 1024.0) + " KB\n" +
                       _("Type: ") + path.Ext.ToUpper();

                Player.CommandV("show-text", text, "5000");
                return;
            }
        }

        if (path.Contains("://"))
        {
            if (path.Contains("://"))
                path = Player.GetPropertyString("media-title");
            string videoFormat = Player.GetPropertyString("video-format").ToUpper();
            string audioCodec = Player.GetPropertyString("audio-codec-name").ToUpper();
            int width = Player.GetPropertyInt("video-params/w");
            int height = Player.GetPropertyInt("video-params/h");
            TimeSpan len = TimeSpan.FromSeconds(Player.GetPropertyDouble("duration"));
            text = path.FileName + "\n";
            text += FormatTime(len.TotalMinutes) + ":" + FormatTime(len.Seconds) + "\n";
            if (fileSize > 0)
                text += Convert.ToInt32(fileSize / 1024.0 / 1024.0) + " MB\n";
            text += $"{width} x {height}\n";
            text += $"{videoFormat}\n{audioCodec}";
            Player.CommandV("show-text", text, "5000");
            return;
        }

        if (App.MediaInfo && !osd && File.Exists(path) && !path.Contains(@"\\.\pipe\"))
        {
            using MediaInfo mediaInfo = new MediaInfo(path);
            text = Regex.Replace(mediaInfo.GetSummary(full, raw), "Unique ID.+", "");
        }
        else
        {
            Player.UpdateExternalTracks();
            // V0.5.2-R1 需求2：文件信息标签中文化
            text = _("N: ") + Player.GetPropertyString("filename") + BR;
            lock (Player.MediaTracksLock)
            {
                foreach (MediaTrack track in Player.MediaTracks)
                {
                    text += track.Text + BR;
                }
            }
        }

        text = text.TrimEx();

        if (editor)
            ShowTextWithEditor("media-info", text);
        else if (osd)
            Command.ShowText(text.Replace("\r", ""), 5000, 16);
        else
        {
            MessageBoxEx.SetFont("Consolas");
            Msg.ShowInfo(text);
            MessageBoxEx.SetFont("Segoe UI");
        }
    }

    string FormatTime(double value) => ((int)value).ToString("00");

    void ShowBindings() => ShowTextWithEditor("Bindings", Player.UsedInputConfContent);

    void AddToPath()
    {
        string path = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User)!;

        if (path.Contains(Folder.Startup.TrimEnd(Path.DirectorySeparatorChar), StringComparison.CurrentCultureIgnoreCase))
        {
            Msg.ShowWarning(_("EddieFlashPlayer is already in the Path environment variable."));
            return;
        }

        Environment.SetEnvironmentVariable("Path",
            Folder.Startup.TrimEnd(Path.DirectorySeparatorChar) + ";" + path,
            EnvironmentVariableTarget.User);

        Msg.ShowInfo(_("EddieFlashPlayer was successfully added to the Path environment variable."));
    }

    void RemoveFromPath()
    {
        string path = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User)!;

        if (!path.Contains(Folder.Startup.TrimEnd(Path.DirectorySeparatorChar)))
        {
            Msg.ShowWarning(_("EddieFlashPlayer was not found in the Path environment variable."));
            return;
        }

        path = path.Replace(Folder.Startup.TrimEnd(Path.DirectorySeparatorChar), "");
        path = path.Replace(";;", ";").Trim(';');

        Environment.SetEnvironmentVariable("Path", path, EnvironmentVariableTarget.User);

        Msg.ShowInfo(_("EddieFlashPlayer was successfully removed from the Path environment variable."));
    }

    // deprecated
    void QuickBookmark() =>
        Msg.ShowInfo(_("This feature was removed, but there are user scripts:") + BR2 +
            "https://github.com/stax76/mpv-scripts/blob/main/misc.lua");

    // deprecated
    void ShowHistory() =>
        Msg.ShowInfo(_("This feature was removed, but there are user scripts:") + BR2 +
            "https://github.com/stax76/mpv-scripts/blob/main/history.lua");

    // deprecated
    void ShowRemoved() => Msg.ShowInfo(_("This feature was removed."));
}
