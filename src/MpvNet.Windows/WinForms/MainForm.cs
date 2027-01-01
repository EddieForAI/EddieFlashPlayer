// Modified by EddieForAI for EddieFlashPlayer on 2027-01-01.

using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Threading;
using System.Text.RegularExpressions;

using MpvNet.Windows.WPF;
using MpvNet.Windows.UI;
using MpvNet.Help;
using MpvNet.Extensions;
using MpvNet.MVVM;
using MpvNet.Windows.WPF.MsgBox;

using WpfControls = System.Windows.Controls;
using CommunityToolkit.Mvvm.Messaging;

using static MpvNet.Windows.Native.WinApi;
using static MpvNet.Windows.Help.WinApiHelp;

namespace MpvNet.Windows.WinForms;

public partial class MainForm : Form, IMessageFilter
{
    public SnapManager SnapManager = new SnapManager();
    public IntPtr MpvWindowHandle { get; set; }
    public bool WasShown { get; set; }
    public static MainForm? Instance { get; set; }
    WpfControls.ContextMenu ContextMenu { get; } = new WpfControls.ContextMenu();
    AutoResetEvent MenuAutoResetEvent { get; } = new AutoResetEvent(false);
    Point _lastCursorPosition;
    Taskbar? _taskbar;
    Point _mouseDownLocation;
    List<Binding>? _confBindings;

    int _lastCursorChanged;
    int _lastCycleFullscreen;
    int _taskbarButtonCreatedMessage;
    int _cursorAutohide = 1000;

    bool _contextMenuIsReady;
    bool _wasMaximized;
    bool _maxSizeSet;
    bool _isCursorVisible = true;

    // ------------------------------------------------------------------
    // 画面交互层（任务书 §10：Ctrl+框选放大、Alt+拖动画面、单击/双击仲裁）
    //
    // mpv 视频子窗口（类名 "mpv"）覆盖整个客户区并直接接收鼠标消息，
    // 因此通过子类化该子窗口的窗口过程实现拦截：
    // - Ctrl+左键按下 → 框选模式（吞没消息，覆盖层实时绘制，松开执行放大）；
    // - Alt+左键按下 → 平移模式（吞没消息，画面跟随鼠标）；
    // - 其余消息照常交给 mpv（OSC、滚轮、右键菜单等上游行为不变）；
    // - 左键单击/双击的播放暂停/全屏仲裁由 input.conf 的 vp-click /
    //   vp-dblclick 命令在 GuiCommand 中完成（mpv 原生拖拽抑制保证拖动不误触）。
    // ------------------------------------------------------------------

    enum MouseInteraction
    {
        None,
        RubberBand,
        PanDrag,
    }

    MouseInteraction _interaction = MouseInteraction.None;
    Point _interactionStart;
    double _panBaseX;
    double _panBaseY;
    SelectionOverlay? _selectionOverlay;
    bool _subclassed;
    IntPtr _mpvOrigWndProc;

    // ------------------------------------------------------------------
    // 可视反馈通道（V0.5.2-R1 R7）：mpv osd overlay（vp-feedback.lua）。
    //
    // V0.4.1 的 SelectionOverlay 为 WS_EX_LAYERED 子窗口，本环境
    // CreateWindowEx 返回 0（err 87）→ 从未可见（docs/14 §1.1）；
    // V0.5.1 的顶层覆盖窗口违反"不新建独立顶层窗口"约束。
    // 本通道：UI 线程只入队 JSON，工作线程写 user-data/vp/fb
    // （避免 30Hz 同步 mpv 调用与核心形成等待环——V0.5.0 教训）。
    // ------------------------------------------------------------------

    const string FbClear = "{\"t\":\"clear\"}";

    System.Collections.Concurrent.ConcurrentQueue<string>? _fbQueue;
    Task? _fbWorker;
    volatile bool _fbStopping;

    void EnqueueFeedback(string json)
    {
        if (_fbQueue == null)
        {
            _fbQueue = new System.Collections.Concurrent.ConcurrentQueue<string>();

            _fbWorker = Task.Run(() => FeedbackWorkerLoop());
        }

        _fbQueue.Enqueue(json);
    }

    void FeedbackWorkerLoop()
    {
        while (!_fbStopping)
        {
            string? item;

            while (_fbQueue != null && _fbQueue.TryDequeue(out item))
            {
                try
                {
                    if (item != null && item.StartsWith("{\"t\":\"panreq\""))
                    {
                        string json = BuildPanFeedbackJson(item);
                        DragDiag("panfb " + json);
                        Player.SetPropertyString("user-data/vp/fb", json);
                    }
                    else
                        Player.SetPropertyString("user-data/vp/fb", item);
                }
                catch (Exception ex)
                {
                    DragDiag("fb EX " + ex.GetType().Name + " " + ex.Message);
                }
            }

            Thread.Sleep(16);
        }
    }

    /// <summary>
    /// 在工作线程计算 Alt 拖移的可视范围反馈：当前可见矩形（显示矩形
    /// 与客户区交集）+ 画面超出视口时的全画面示意框。
    /// 稳定几何的 reconfig 窗口回退由 BuildGeometryInput 内部缓存完成。
    /// </summary>
    string BuildPanFeedbackJson(string panreq)
    {
        var match = System.Text.RegularExpressions.Regex.Match(panreq,
            "\"dx\":(-?\\d+\\.?\\d*),\"dy\":(-?\\d+\\.?\\d*),\"cw\":(\\d+),\"ch\":(\\d+)");

        if (!match.Success)
            return FbClear;

        int cw = int.Parse(match.Groups[3].Value);
        int ch = int.Parse(match.Groups[4].Value);

        var input = Player.VideoView.BuildGeometryInput(cw, ch);
        var geo = VideoGeometry.Compute(input);

        DragDiag($"panreq geo valid={geo.IsValid} disp={geo.DisplayW}x{geo.DisplayH} dw={input.DispW} dh={input.DispH} rot={input.Rotate}");

        if (!geo.IsValid)
            return FbClear;

        // 可见矩形 = 显示矩形 ∩ 客户区
        double vx0 = Math.Max(0, geo.Display.X0);
        double vy0 = Math.Max(0, geo.Display.Y0);
        double vx1 = Math.Min(cw, geo.Display.X1);
        double vy1 = Math.Min(ch, geo.Display.Y1);

        // 画面超出视口 → 附全画面范围示意
        bool overflow = geo.Display.X0 < -0.5 || geo.Display.Y0 < -0.5 ||
                        geo.Display.X1 > cw + 0.5 || geo.Display.Y1 > ch + 0.5;

        return "{\"t\":\"pan\",\"vx0\":" + vx0.ToString("0.##", CultureInfo.InvariantCulture) +
               ",\"vy0\":" + vy0.ToString("0.##", CultureInfo.InvariantCulture) +
               ",\"vx1\":" + vx1.ToString("0.##", CultureInfo.InvariantCulture) +
               ",\"vy1\":" + vy1.ToString("0.##", CultureInfo.InvariantCulture) +
               ",\"fx0\":" + geo.Display.X0.ToString("0.##", CultureInfo.InvariantCulture) +
               ",\"fy0\":" + geo.Display.Y0.ToString("0.##", CultureInfo.InvariantCulture) +
               ",\"fx1\":" + geo.Display.X1.ToString("0.##", CultureInfo.InvariantCulture) +
               ",\"fy1\":" + geo.Display.Y1.ToString("0.##", CultureInfo.InvariantCulture) +
               ",\"of\":" + (overflow ? "1" : "0") +
               ",\"cw\":" + cw + ",\"ch\":" + ch + "}";
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate IntPtr RawWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    RawWndProc? _mpvWndProcSubclass;
    System.Windows.Forms.Timer? _subclassTimer;

    public MainForm()
    {
        InitializeComponent();

        // [V0.5.2-R2/P1] 播放列表键盘路由层注册（见 PreFilterMessage）
        Application.AddMessageFilter(this);

        UpdateDarkMode();

        try
        {
            Instance = this;

            Player.FileLoaded += Player_FileLoaded;
            Player.Pause += Player_Pause;
            Player.PlaylistPosChanged += Player_PlaylistPosChanged;
            Player.Seek += UpdateProgressBar;
            Player.Shutdown += Player_Shutdown;
            Player.VideoSizeChanged += Player_VideoSizeChanged;
            Player.ClientMessage += Player_ClientMessage;

            // V0.5.2-R1 R7.4：切换文件时清理交互状态（捕获/反馈/轮询）
            Player.StartFile += () =>
            {
                if (_interaction != MouseInteraction.None)
                    BeginInvoke(CancelInteraction);

                // [V0.5.2-R3] 文件启动后读一次 PHY 自然显示尺寸
                // （dwidth/dheight 启动瞬间为 PHY 自然尺寸；重配置后
                // 变为 P 拟合值，故只在此处采样）
                // [V0.5.3 问题5] 采样改为有界重试（最多 3 次、间隔
                // 600ms）：慢打开片源首读可能未就绪（0x0），单次采样
                // 失败会使跟随尺寸一直跳过到下一个文件
                TaskHelp.Run(() =>
                {
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        Thread.Sleep(600);

                        if (IsDisposed || Disposing)
                            return;

                        var done = new ManualResetEventSlim(false);

                        BeginInvoke(() =>
                        {
                            try
                            {
                                if (IsDisposed || Disposing)
                                    return;

                                RefreshNaturalNoSwap();

                                // 自然尺寸采样就绪后补触发窗口跟随尺寸：
                                // 此前的尺寸尝试可能早于采样（使用旧自然
                                // 尺寸而被跳过），采样就绪后重排去抖定时器。
                                // [反馈修复] 不要求 WindowState==Normal：
                                // 自动最大化态（_followAutoMax）的还原路径
                                // 同样依赖本补触发（状态守卫在
                                // TryApplyVideoFollowSize 内部）
                                if (App.WindowFollowVideo &&
                                    !Player.Fullscreen &&
                                    _naturalPath == Player.Path)
                                    ScheduleVideoSizeUpdate();
                            }
                            finally
                            {
                                done.Set();
                            }
                        });

                        bool sampled = done.Wait(2000) && _naturalPath == Player.Path;

                        if (sampled)
                            return;
                    }
                });
            };

            GuiCommand.Current.ScaleWindow += GuiCommand_ScaleWindow;
            GuiCommand.Current.MoveWindow += GuiCommand_MoveWindow;
            GuiCommand.Current.WindowScaleNet += GuiCommand_WindowScaleNet;
            GuiCommand.Current.ShowMenu += GuiCommand_ShowMenu;

            // mpv 会将视频子窗铺满直接父窗。隔离播放列表，避免移动时反复伸缩。
            Controls.Add(_videoHost);
            ApplyVideoViewport();
            Player.Init(_videoHost.Handle, true);

            // V0.5.2-R1 需求6：播放列表内容同步（Init 之后句柄已建立）
            Player.ObservePropertyInt("playlist-count",
                value => _playlist?.ScheduleRefresh());

            Player.ObserveProperty("window-maximized", PropChangeWindowMaximized); // bool methods not working correctly
            Player.ObserveProperty("window-minimized", PropChangeWindowMinimized); // bool methods not working correctly
            Player.ObserveProperty("cursor-autohide", PropChangeCursorAutohide);

            Player.ObservePropertyBool("border", PropChangeBorder);
            Player.ObservePropertyBool("fullscreen", PropChangeFullscreen);
            Player.ObservePropertyBool("keepaspect-window", value => Player.KeepaspectWindow = value);
            Player.ObservePropertyBool("ontop", PropChangeOnTop);
            Player.ObservePropertyBool("title-bar", PropChangeTitleBar);

            Player.ObservePropertyString("sid", PropChangeSid);
            Player.ObservePropertyString("aid", PropChangeAid);
            Player.ObservePropertyString("vid", PropChangeVid);

            Player.ObservePropertyString("title", PropChangeTitle);

            Player.ObservePropertyInt("edition", PropChangeEdition);

            Player.ObservePropertyDouble("window-scale", PropChangeWindowScale);

            CommandLine.ProcessCommandLineArgsPostInit();
            PlaybackOptions.Start();
            MultiAudio.Start();
            CommandLine.ProcessCommandLineFiles();

            _taskbarButtonCreatedMessage = RegisterWindowMessage("TaskbarButtonCreated");

            if (Player.Screen > -1)
            {
                int targetIndex = Player.Screen;
                Screen[] screens = Screen.AllScreens;

                if (targetIndex < 0)
                    targetIndex = 0;

                if (targetIndex > screens.Length - 1)
                    targetIndex = screens.Length - 1;

                Screen screen = screens[Array.IndexOf(screens, screens[targetIndex])];
                Rectangle target = screen.Bounds;
                Left = target.X + (target.Width - Width) / 2;
                Top = target.Y + (target.Height - Height) / 2;
            }

            if (!Player.Border)
                FormBorderStyle = FormBorderStyle.None;

            Point pos = App.Settings.WindowPosition;

            if ((pos.X != 0 || pos.Y != 0) && App.RememberWindowPosition)
            {
                Left = pos.X - Width / 2;
                Top = pos.Y - Height / 2;

                Point location = App.Settings.WindowLocation;

                if (location.X == -1) Left = pos.X;
                if (location.X ==  1) Left = pos.X - Width;
                if (location.Y == -1) Top = pos.Y;
                if (location.Y ==  1) Top = pos.Y - Height;
            }

            if (Player.WindowMaximized)
            {
                SetFormPosAndSize(true);
                WindowState = FormWindowState.Maximized;
            }

            if (Player.WindowMinimized)
            {
                SetFormPosAndSize(true);
                WindowState = FormWindowState.Minimized;
            }

            // mpv 视频子窗口由 mpv 线程异步创建，且可能在 vo 重初始化时重建；
            // 定时轮询维护子类化安装（不依赖窗体消息触发）
            _subclassTimer = new System.Windows.Forms.Timer();
            _subclassTimer.Interval = 250;
            _subclassTimer.Tick += (sender, args) =>
            {
                if (MpvWindowHandle == IntPtr.Zero || !IsWindow(MpvWindowHandle))
                {
                    MpvWindowHandle = FindVideoWindow();
                    _subclassed = false;

                    // [V0.5.3-R1] 播放列表打开期间新发现 mpv 子窗（启动时
                    // mpv 异步建窗晚于面板打开、vo 重初始化、空列表加入
                    // 文件后建窗）：重放布局收回视频视口，否则子窗覆盖
                    // 全客户区（条带区域被视频画面占据）。事件驱动一次，
                    // 句柄有效后不再重复。
                    if (MpvWindowHandle != IntPtr.Zero && _playlistOpen &&
                        _playlist != null && _playlist.Visible)
                        ApplyPlaylistLayout();
                }

                if (MpvWindowHandle != IntPtr.Zero)
                    EnsureMpvSubclass();

                // [DIAG4] 维护心跳
                if (DiagEnabled)
                try
                {
                    WriteDiagnostic(
                        $"{DateTime.Now:HH:mm:ss.fff} maint hwnd=0x{MpvWindowHandle.ToInt64():X} sub={( _subclassed ? GetWindowLongPtr(MpvWindowHandle, GWLP_WNDPROC) == _mpvSubclassPtr : false )} async={(GetAsyncKeyState(0x11) & 0x8000) != 0} sync={(GetKeyState(0x11) & 0x8000) != 0}{Environment.NewLine}");
                }
                catch { }
            };
            _subclassTimer.Start();
        }
        catch (Exception ex)
        {
            Msg.ShowException(ex);
        }
    }

    void UpdateDarkMode() => ApplyCaption(ActiveForm == this);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateDarkMode();
    }

    void ApplyCaption(bool active)
    {
        if (IsHandleCreated)
            ApplyCaption(Handle, active);
    }

    internal static void ApplyCaption(IntPtr window, bool active)
    {
        if (window == IntPtr.Zero || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18985))
            return;

        // 系统强调色可覆盖深色模式，因此单独指定本窗口的边框、标题栏、文字颜色。
        void Set(int attribute, int value) =>
            DwmSetWindowAttribute(window, attribute, new[] { value }, sizeof(int));

        Set(20, 1);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            return;
        Set(34, active ? 0x404040 : 0x282828);
        Set(35, active ? 0x282828 : 0x1B1B1B);
        Set(36, active ? 0xEEEEEE : 0x999999);
    }

    void Player_ClientMessage(string[] args)
    {
        // V0.5.2-R1 R4：反馈类 script-message 在 mpv 事件线程同步处理
        // （与 seek/切换文件命令同线程顺序消费，无跨线程竞态；
        //   失败仅丢失反馈，不影响播放操作与焦点）
        switch (args[0])
        {
            case "toggle-start":
                BeginInvoke(PlaybackOptions.Toggle);
                return;
            case "span":
                if (args.Length > 1 && int.TryParse(args[1], out var step)) PlaybackOptions.Seek(step);
                return;
            case "probe-start":
                if (args.Length == 3) PlaybackOptions.Probe(args[1], args[2]);
                return;
            case "seek-hint":
                Player.SeekHint?.Request(args.Skip(1).ToList());
                return;

            case "file-hint":
                Player.FileHint?.Request(args.Skip(1).ToList());
                return;

            case "volume-hint":
                Osd.Show("音量 " + Player.GetPropertyInt("volume"));
                return;

            case "mute-hint":
                Osd.Show(Player.GetPropertyBool("mute") ? "已静音" : "取消静音");
                return;

            case "speed-hint":
                Osd.Show("倍速 " + Player.GetPropertyDouble("speed", false)
                    .ToString("0.##", CultureInfo.InvariantCulture) + "x");
                return;
        }

        if (Command.Current.Commands.ContainsKey(args[0]))
            Command.Current.Commands[args[0]].Invoke(new ArraySegment<string>(args, 1, args.Length - 1));
        else if (GuiCommand.Current.Commands.ContainsKey(args[0]))
            BeginInvoke(() => GuiCommand.Current.Commands[args[0]].Invoke(new ArraySegment<string>(args, 1, args.Length - 1)));
    }

    void Player_PlaylistPosChanged(int pos)
    {
        if (pos == -1)
            SetTitle();

        // V0.5.2-R1 需求6：播放列表高亮同步
        _playlist?.ScheduleRefresh();
    }

    void PropChangeWindowScale(double scale)
    {
        if (!WasShown)
            return;

        BeginInvoke(() => {
            SetSize(
                (int)(Player.VideoSize.Width * scale),
                (int)Math.Floor(Player.VideoSize.Height * scale),
                Screen.FromControl(this), false);
        });
    }

    void Player_Shutdown() => BeginInvoke(Close);

    // [V0.5.2-R3] 延迟重适配门控键：文件路径 + 总旋转角。
    // dwidth/dheight 不仅随文件变化，也随自身视口重配置变化（reconfig），
    // 旧实现对每次变化都排 300ms 延迟 SetFormPosAndSize——拖动窗口期间
    // 定时器触发、以混合坐标输入重算窗口尺寸，是移动尺寸漂移的真凶之一
    string _lastFitKey = "";

    void Player_VideoSizeChanged(Size value) => BeginInvoke(() =>
    {
        // [V0.5.3 问题5] window-follow-video 开启时跟随逻辑优先于
        // KeepSize（start-size session/always 的记忆语义）——跟随的
        // 守卫（普通窗口/非全屏/自然尺寸就绪）在 SetFormPosAndSize
        // 入口与 TryApplyVideoFollowSize 内部实施
        if (KeepSize() && !App.WindowFollowVideo)
            return;

        string key = Player.Path + "|" + Player.TotalRotate;

        if (key == _lastFitKey)
            return;

        _lastFitKey = key;
        ScheduleVideoSizeUpdate();
    });

    void GuiCommand_ScaleWindow(float scale)
    {
        BeginInvoke(() => {
            int w, h;

            if (KeepSize())
            {
                w = (int)(ClientSize.Width * scale);
                h = (int)(ClientSize.Height * scale);
            }
            else
            {
                w = (int)(ClientSize.Width * scale);
                h = (int)Math.Floor(w * Player.VideoSize.Height / (double)Player.VideoSize.Width);
            }

            SetSize(w, h, Screen.FromControl(this), false);
        });
    }

    void GuiCommand_MoveWindow(string direction)
    {
        BeginInvoke(() => {
            Screen screen = Screen.FromControl(this);
            Rectangle workingArea = GetWorkingArea(Handle, screen.WorkingArea);

            switch (direction)
            {
                case "left":
                    Left = workingArea.Left;
                    break;
                case "top":
                    Top = 0;
                    break;
                case "right":
                    Left = workingArea.Width - Width + workingArea.Left;
                    break;
                case "bottom":
                    Top = workingArea.Height - Height;
                    break;
                case "center":
                    Left = (screen.Bounds.Width - Width) / 2;
                    Top = (screen.Bounds.Height - Height) / 2;
                    break;
            }
        });
    }

    void GuiCommand_WindowScaleNet(float scale)
    {
        BeginInvoke(() => {
            SetSize(
                (int)(Player.VideoSize.Width * scale),
                (int)Math.Floor(Player.VideoSize.Height * scale),
                Screen.FromControl(this), false);
            Player.Command($"show-text \"window-scale {scale.ToString(CultureInfo.InvariantCulture)}\"");
        });
    }

    void GuiCommand_ShowMenu()
    {
        BeginInvoke(() => {
            if (IsMouseInOsc())
                return;

            ShowCursor();
            UpdateMenu();
            ContextMenu.IsOpen = true;
        });
    }

    void PropChangeFullscreen(bool value) => BeginInvoke(() => CycleFullscreen(value));

    bool IsFullscreen => WindowState == FormWindowState.Maximized && FormBorderStyle == FormBorderStyle.None;

    bool KeepSize() => App.StartSize == "session" || App.StartSize == "always";

    bool IsMouseInOsc()
    {
        Point pos = PointToClient(MousePosition);
        float top = 0;

        if (!Player.Border)
            top = ClientSize.Height * 0.1f;

        return pos.X < ClientSize.Width * 0.1 ||
               pos.X > ClientSize.Width * 0.9 ||
               pos.Y < top ||
               pos.Y > ClientSize.Height * 0.78;
    }

    void UpdateMenu()
    {
        Player.UpdateExternalTracks();

        lock (Player.MediaTracksLock)
        {
            var trackMenuItem = FindMenuItem(_("Track"), "Track");

            if (trackMenuItem != null)
            {
                trackMenuItem.Items.Clear();

                var audTracks = Player.MediaTracks.Where(track => track.Type == "a");
                var subTracks = Player.MediaTracks.Where(track => track.Type == "s");
                var vidTracks = Player.MediaTracks.Where(track => track.Type == "v");
                var ediTracks = Player.MediaTracks.Where(track => track.Type == "e");

                foreach (MediaTrack track in vidTracks)
                {
                    var menuItem = new WpfControls.MenuItem() { Header = track.Text.Replace("_", "__") };
                    menuItem.Click += (sender, args) => Player.CommandV("set", "vid", track.ID.ToString());
                    menuItem.IsChecked = Player.VID == track.ID.ToString();
                    trackMenuItem.Items.Add(menuItem);
                }

                if (vidTracks.Any())
                    trackMenuItem.Items.Add(new WpfControls.Separator());

                foreach (MediaTrack track in audTracks)
                {
                    var menuItem = new WpfControls.MenuItem() { Header = track.Text.Replace("_", "__") };
                    menuItem.Click += (sender, args) => Player.CommandV("set", "aid", track.ID.ToString());
                    menuItem.IsChecked = Player.AID == track.ID.ToString();
                    trackMenuItem.Items.Add(menuItem);
                }

                if (subTracks.Any())
                    trackMenuItem.Items.Add(new WpfControls.Separator());

                foreach (MediaTrack track in subTracks)
                {
                    var menuItem = new WpfControls.MenuItem() { Header = track.Text.Replace("_", "__") };
                    menuItem.Click += (sender, args) => Player.CommandV("set", "sid", track.ID.ToString());
                    menuItem.IsChecked = Player.SID == track.ID.ToString();
                    trackMenuItem.Items.Add(menuItem);
                }

                if (subTracks.Any())
                {
                    // V0.5.2-R1 需求2：无字幕项中文
                    var menuItem = new WpfControls.MenuItem() { Header = _("S: No subtitles") };
                    menuItem.Click += (sender, args) => Player.CommandV("set", "sid", "no");
                    menuItem.IsChecked = Player.SID == "no";
                    trackMenuItem.Items.Add(menuItem);
                }

                if (ediTracks.Any())
                    trackMenuItem.Items.Add(new WpfControls.Separator());

                foreach (MediaTrack track in ediTracks)
                {
                    var menuItem = new WpfControls.MenuItem() { Header = track.Text.Replace("_", "__") };
                    menuItem.Click += (sender, args) => Player.CommandV("set", "edition", track.ID.ToString());
                    menuItem.IsChecked = Player.Edition == track.ID;
                    trackMenuItem.Items.Add(menuItem);
                }
            }
        }

        var chaptersMenuItem = FindMenuItem(_("Chapter"), "Chapters");

        if (chaptersMenuItem != null)
        {
            chaptersMenuItem.Items.Clear();

            foreach (Chapter chapter in Player.GetChapters())
            {
                var menuItem = new WpfControls.MenuItem
                {
                    Header = chapter.Title,
                    InputGestureText = chapter.TimeDisplay
                };
                
                menuItem.Click += (sender, args) =>
                    Player.CommandV("seek", chapter.Time.ToString(CultureInfo.InvariantCulture), "absolute");

                chaptersMenuItem.Items.Add(menuItem);
            }
        }

        var recentMenuItem = FindMenuItem(_("Recent Files"), "Recent");

        if (recentMenuItem != null)
        {
            recentMenuItem.Items.Clear();

            foreach (string path in App.Settings.RecentFiles)
            {
                var file = AppClass.GetTitleAndPath(path);
                var menuItem = MenuHelp.Add(recentMenuItem.Items, file.Title.ShortPath(100));

                if (menuItem != null)
                    menuItem.Click += (sender, args) => Player.LoadFiles(new[] { file.Path }, true, false);
            }

            recentMenuItem.Items.Add(new WpfControls.Separator());
            var clearMenuItem = new WpfControls.MenuItem() { Header = _("Clear List") };
            clearMenuItem.Click += (sender, args) => App.Settings.RecentFiles.Clear();
            recentMenuItem.Items.Add(clearMenuItem);
        }

        var titlesMenuItem = FindMenuItem(_("Title"), "Titles");

        if (titlesMenuItem != null)
        {
            titlesMenuItem.Items.Clear();

            lock (Player.BluRayTitles)
            {
                List<(int Index, TimeSpan Length)> items = new List<(int, TimeSpan)>(); 

                for (int i = 0; i < Player.BluRayTitles.Count; i++)
                    items.Add((i, Player.BluRayTitles[i]));

                var titleItems = items.OrderByDescending(item => item.Length)
                                      .Take(20)
                                      .OrderBy(item => item.Index);

                foreach (var item in titleItems)
                {
                    if (item.Length != TimeSpan.Zero)
                    {
                        // V0.5.2-R1 需求2：蓝光标题项中文
                        var menuItem = MenuHelp.Add(titlesMenuItem.Items,
                            _("Title") + " " + (item.Index + 1));

                        if (menuItem != null)
                        {
                            menuItem.InputGestureText = item.Length.ToString();
                            menuItem.Click += (sender, args) => Player.SetBluRayTitle(item.Index);
                        }
                    }
                }
            }
        }

        var profilesMenuItem = FindMenuItem(_("Profile"), "Profile");

        if (profilesMenuItem != null && !profilesMenuItem.HasItems)
        {
            foreach (string profile in Player.ProfileNames)
            {
                if (!profile.StartsWith("extension."))
                {
                    var menuItem = MenuHelp.Add(profilesMenuItem.Items, profile);

                    if (menuItem != null)
                    {
                        menuItem.Click += (sender, args) =>
                        {
                            Player.CommandV("show-text", profile);
                            Player.CommandV("apply-profile", profile);
                        };
                    }
                }
            }

            profilesMenuItem.Items.Add(new WpfControls.Separator());
            var showProfilesMenuItem = new WpfControls.MenuItem() { Header = _("Show Profiles") };
            showProfilesMenuItem.Click += (sender, args) => Player.Command("script-message-to mpvnet show-profiles");
            profilesMenuItem.Items.Add(showProfilesMenuItem);
        }

        var audioDevicesMenuItem = FindMenuItem(_("Audio Device"), "Audio Device");

        if (audioDevicesMenuItem != null)
        {
            audioDevicesMenuItem.Items.Clear();

            foreach (var pair in Player.AudioDevices)
            {
                var menuItem = MenuHelp.Add(audioDevicesMenuItem.Items, pair.Value);

                if (menuItem != null)
                {
                    menuItem.IsChecked = pair.Name == Player.GetPropertyString("audio-device");

                    menuItem.Click += (sender, args) =>
                    {
                        Player.SetPropertyString("audio-device", pair.Name);
                        Player.CommandV("show-text", pair.Value);
                        App.Settings.AudioDevice = pair.Name;
                    };
                }
            }
        }

        // 画面预设子菜单：按用户当前预设表动态生成（任务书 §9.7）
        var presetMenuItem = FindMenuItem("画面预设");

        if (presetMenuItem != null)
        {
            presetMenuItem.Items.Clear();

            List<ViewPreset> presets = App.ViewPresets;

            for (int i = 0; i < presets.Count; i++)
            {
                int index = i;
                var menuItem = MenuHelp.Add(presetMenuItem.Items, presets[index].Name);

                if (menuItem != null)
                {
                    menuItem.Click += (sender, args) => Player.VideoView.ApplyPreset(index);
                    menuItem.IsChecked = Player.VideoView.CurrentPresetIndex == index;
                }
            }

            presetMenuItem.Items.Add(new WpfControls.Separator());

            var editPresetMenuItem = new WpfControls.MenuItem() { Header = "编辑画面预设…" };
            editPresetMenuItem.Click += (sender, args) =>
                Player.Command("script-message-to mpvnet edit-view-presets");
            presetMenuItem.Items.Add(editPresetMenuItem);
        }

        var customMenuItem = FindMenuItem(_("Custom"), "Custom");

        if (customMenuItem != null && !customMenuItem.HasItems)
        {
            var customBindings = _confBindings!.Where(it => it.IsCustomMenu);

            if (customBindings.Any())
            {
                foreach (Binding binding in customBindings)
                {
                    var menuItem = MenuHelp.Add(customMenuItem.Items, binding.Comment);

                    if (menuItem != null)
                    {
                        menuItem.Click += (sender, args) => Player.Command(binding.Command);
                        menuItem.InputGestureText = binding.Input;
                    }
                }
            }
            else
            {
                if (ContextMenu.Items.Contains(customMenuItem))
                    ContextMenu.Items.Remove(customMenuItem);
            }
        }
    }

    public WpfControls.MenuItem? FindMenuItem(string text, string text2 = "") {
        var ret = FindMenuItem(text, ContextMenu.Items);

        if (ret == null && text2 != "")
            return FindMenuItem(text2, ContextMenu.Items);

        return ret;
    }

    WpfControls.MenuItem? FindMenuItem(string text, WpfControls.ItemCollection? items)
    {
        foreach (object item in items!)
        {
            if (item is WpfControls.MenuItem mi)
            {
                if (mi.Header.ToString().StartsWithEx(text) && mi.Header.ToString().TrimEx() == text)
                    return mi;

                if (mi.Items.Count > 0)
                {
                    WpfControls.MenuItem? val = FindMenuItem(text, mi.Items);

                    if (val != null)
                        return val;
                }
            }
        }

        return null;
    }

    void SetFormPosAndSize(bool force = false, bool checkAutofit = true, bool load = false)
    {
        // [V0.5.3 问题5] 窗口尺寸跟随视频（window-follow-video，默认开）：
        // 切换文件时把视频显示区域设为视频自然尺寸（100%），工作区容纳
        // 不下时最大化；自动最大化态下新视频放得下时还原普通态
        // （TryApplyVideoFollowSize 内部守卫）。先于 !force 块执行，
        // 否则最大化早退会跳过"自动最大化还原"路径。
        // 自然尺寸未就绪（_naturalPath 与当前文件不一致）时跳过本轮，
        // 由 StartFile 采样完成回调补触发（见 Player.StartFile 处理器）。
        if (!force && App.WindowFollowVideo && TryApplyVideoFollowSize())
            return;

        if (!force)
        {
            if (WindowState != FormWindowState.Normal)
                return;

            if (Player.Fullscreen)
            {
                CycleFullscreen(true);
                return;
            }
        }

        Screen screen = Screen.FromControl(this);
        Rectangle workingArea = GetWorkingArea(Handle, screen.WorkingArea);
        int autoFitHeight = Convert.ToInt32(workingArea.Height * Player.Autofit);

        if (App.AutofitAudio > 1)
            App.AutofitAudio = 1;

        if (App.AutofitImage > 1)
            App.AutofitImage = 1;

        bool isAudio = FileTypes.IsAudio(Player.Path.Ext);
        
        if (isAudio)
            autoFitHeight = Convert.ToInt32(workingArea.Height * App.AutofitAudio);

        if (FileTypes.IsImage(Player.Path.Ext))
            autoFitHeight = Convert.ToInt32(workingArea.Height * App.AutofitImage);

        if (Player.VideoSize.Height == 0 || Player.VideoSize.Width == 0)
            Player.VideoSize = new Size((int)(autoFitHeight * (16 / 9f)), autoFitHeight);

        float minAspectRatio = isAudio ? App.MinimumAspectRatioAudio : App.MinimumAspectRatio;

        if (minAspectRatio != 0 && Player.VideoSize.Width / (float)Player.VideoSize.Height < minAspectRatio)
            Player.VideoSize = new Size((int)(autoFitHeight * minAspectRatio), autoFitHeight);

        Size videoSize = Player.VideoSize;

        int height = videoSize.Height;
        int width  = videoSize.Width;

        if (App.StartSize == "previous")
            App.StartSize = "height-session";

        if (Player.WasInitialSizeSet)
        {
            if (KeepSize())
            {
                width = ClientSize.Width;
                height = ClientSize.Height;
            }
            else if (App.StartSize == "height-always" || App.StartSize == "height-session")
            {
                height = ClientSize.Height;
                width = (int)Math.Ceiling(height * videoSize.Width / (double)videoSize.Height);
            }
            else if (App.StartSize == "width-always" || App.StartSize == "width-session")
            {
                width = ClientSize.Width;
                height = (int)Math.Floor(width * videoSize.Height / (double)videoSize.Width);
            }
        }
        else
        {
            Size windowSize = App.Settings.WindowSize;

            if (App.StartSize == "height-always" && windowSize.Height != 0)
            {
                height = windowSize.Height;
                width = (int)Math.Ceiling(height * videoSize.Width / (double)videoSize.Height);
            }
            else if (App.StartSize == "height-session" || App.StartSize == "session")
            {
                height = autoFitHeight;
                width = (int)Math.Ceiling(height * videoSize.Width / (double)videoSize.Height);
            }
            else if(App.StartSize == "width-always" && windowSize.Height != 0)
            {
                width = windowSize.Width;
                height = (int)Math.Floor(width * videoSize.Height / (double)videoSize.Width);
            }
            else if (App.StartSize == "width-session")
            {
                width = autoFitHeight / 9 * 16;
                height = (int)Math.Floor(width * videoSize.Height / (double)videoSize.Width);
            }
            else if (App.StartSize == "always" && windowSize.Height != 0)
            {
                height = windowSize.Height;
                width = windowSize.Width;
            }
            
            Player.WasInitialSizeSet = true;
        }

        SetSize(width, height, screen, checkAutofit, load);
    }

    void SetSize(int width, int height, Screen screen, bool checkAutofit = true, bool load = false)
    {
        Rectangle workingArea = GetWorkingArea(Handle, screen.WorkingArea);

        int maxHeight = workingArea.Height - (Height - ClientSize.Height) - 2;
        int maxWidth = workingArea.Width - (Width - ClientSize.Width);

        int startWidth = width;
        int startHeight = height;

        if (checkAutofit)
        {
            if (height < maxHeight * Player.AutofitSmaller)
            {
                height = (int)(maxHeight * Player.AutofitSmaller);
                width = (int)Math.Ceiling(height * startWidth / (double)startHeight);
            }

            if (height > maxHeight * Player.AutofitLarger)
            {
                height = (int)(maxHeight * Player.AutofitLarger);
                width = (int)Math.Ceiling(height * startWidth / (double)startHeight);
            }
        }

        if (width > maxWidth)
        {
            width = maxWidth;
            height = (int)Math.Floor(width * startHeight / (double)startWidth);
        }

        if (height > maxHeight)
        {
            height = maxHeight;
            width = (int)Math.Ceiling(height * startWidth / (double)startHeight);
        }

        if (height < maxHeight * 0.1)
        {
            height = (int)(maxHeight * 0.1);
            width = (int)Math.Ceiling(height * startWidth / (double)startHeight);
        }

        Point middlePos = new Point(Left + Width / 2, Top + Height / 2);
        var rect = new RECT(new Rectangle(screen.Bounds.X, screen.Bounds.Y, width, height));

        AddWindowBorders(Handle, ref rect, GetDpi(Handle), !Player.TitleBar);

        width = rect.Width;
        height = rect.Height;

        int left = Convert.ToInt32(middlePos.X - width / 2.0);
        int top = Convert.ToInt32(middlePos.Y - height / 2.0);

        if (!Player.TitleBar)
            top -= Convert.ToInt32(GetTitleBarHeight(Handle, GetDpi(Handle)) / 2.0);

        Rectangle currentRect = new Rectangle(Left, Top, Width, Height);

        if (GetHorizontalLocation(screen) == -1) left = Left;
        if (GetHorizontalLocation(screen) ==  1) left = currentRect.Right - width;

        if (GetVerticalLocation(screen) == -1) top = Top;
        if (GetVerticalLocation(screen) ==  1) top = currentRect.Bottom - height;

        Screen[] screens = Screen.AllScreens;

        int minLeft   = screens.Select(val => GetWorkingArea(Handle, val.WorkingArea).X).Min();
        int maxRight  = screens.Select(val => GetWorkingArea(Handle, val.WorkingArea).Right).Max();
        int minTop    = screens.Select(val => GetWorkingArea(Handle, val.WorkingArea).Y).Min();
        int maxBottom = screens.Select(val => GetWorkingArea(Handle, val.WorkingArea).Bottom).Max();

        if (load)
        {
            string geometryString = Player.GetPropertyString("geometry");

            if (!string.IsNullOrEmpty(geometryString))
            {
                var pos = ParseGeometry(geometryString, width, height);

                if (pos.X != int.MaxValue)
                    left = pos.X;

                if (pos.Y != int.MaxValue)
                    top = pos.Y;
            }
        }

        if (left < minLeft)
            left = minLeft;

        if (left + width > maxRight)
            left = maxRight - width;

        if (top < minTop)
            top = minTop;

        if (top + height > maxBottom)
            top = maxBottom - height;

        uint SWP_NOACTIVATE = 0x0010;
        SetWindowPos(Handle, IntPtr.Zero, left, top, width, height, SWP_NOACTIVATE);
    }

    // ------------------------------------------------------------------
    // 右侧停靠播放列表布局（V0.5.2-R1 需求6）——唯一布局管理逻辑
    //
    // 单一来源：外窗矩形（GetWindowRect/SetWindowPos，物理像素）与
    // 客户区矩形（GetClientRect）派生视频视口与面板条带；
    // 事件驱动（WM_SIZE/开关/拖宽），无定时器修尺寸。
    // mpv 子窗口 = 视频视口；面板 = 右侧条带；打开窗口右扩、关闭还原。
    // ------------------------------------------------------------------

    PlaylistPanel? _playlist;
    bool _playlistOpen;
    Rectangle _preOpenBounds = Rectangle.Empty;   // 打开前外窗矩形（物理像素）

    const uint SWP_LAYOUT = 0x0010 | 0x0004;      // NOACTIVATE | NOZORDER
    const int SplitterZone = 5;                   // 面板左缘拖宽区
    const int MinPlaylistWidth = 180;
    const int MinVideoWidth = 320;

    public void TogglePlaylist()
    {
        KDiag($"TogglePlaylist open={_playlistOpen}");

        if (_playlistOpen)
            ClosePlaylist();
        else
            OpenPlaylist();
    }

    /// <param name="announce">是否显示 OSD 提示（启动默认打开时静默）。</param>
    void OpenPlaylist(bool announce = true)
    {
        FocusDiag("OpenPlaylist:enter");

        try
        {
            GetClientRect(Handle, out RECT cr);
            int clientW = cr.Right - cr.Left;

            int available = clientW - SplitterZone - MinVideoWidth;

            KDiag($"OpenPlaylist:values clientW={clientW} available={available} " +
                  $"settingsWidth={App.Settings.PlaylistWidth} state={WindowState}");

            // 普通窗口右侧空间不足：先减面板宽度；仍不足则保留播放画面并提示
            if (available < MinPlaylistWidth)
            {
                KDiag("OpenPlaylist:EARLY-RETURN 空间不足");

                if (announce)
                    Player.VideoView.ShowOsd("空间不足：无法打开播放列表");

                return;
            }

            int width = Math.Clamp(App.Settings.PlaylistWidth, MinPlaylistWidth, available);

            bool wasMaximized = WindowState == FormWindowState.Maximized;

            GetWindowRect(Handle, out RECT wr);
            _preOpenBounds = wasMaximized
                ? Rectangle.Empty
                : new Rectangle(wr.Left, wr.Top, wr.Right - wr.Left, wr.Bottom - wr.Top);

            // [V0.5.2-R3] 条带宽度稳定来源（含分隔线，P 空间）
            _playlistStripWidth = width + SplitterZone;

            KDiag($"OpenPlaylist:beforeCreate width={width} wasMax={wasMaximized} " +
                  $"hasPanel={_playlist != null}");

            if (_playlist == null)
            {
                _playlist = new PlaylistPanel(this);
                Controls.Add(_playlist);   // 主窗体内部右侧停靠控件（非独立顶层窗口）
                FocusDiag("OpenPlaylist:afterControlsAdd");
            }

            _playlistOpen = true;


            // 右扩：左上角与高度不变（最大化时保持最大化，面板取自客户区）
            if (!wasMaximized)
            {
                int newW = _preOpenBounds.Width + width + SplitterZone;
                int newH = _preOpenBounds.Height;

                Screen screen = Screen.FromHandle(Handle);
                Rectangle wa = GetWorkingArea(Handle, screen.WorkingArea);

                KDiag($"OpenPlaylist:expand newW={newW} newH={newH} " +
                      $"waP={wa.Width}x{wa.Height}@({wa.X},{wa.Y})");

                if (newW <= wa.Width && newH <= wa.Height)
                {
                    // §6.1 空间充足：右扩；当前位置不足时最小必要位置调整
                    int x = _preOpenBounds.Left;
                    int y = _preOpenBounds.Top;

                    if (x < wa.Left) x = wa.Left;
                    if (x + newW > wa.Right) x = wa.Right - newW;
                    if (y < wa.Top) y = wa.Top;
                    if (y + newH > wa.Bottom) y = wa.Bottom - newH;

                    SetWindowPos(Handle, IntPtr.Zero, x, y, newW, newH, SWP_LAYOUT);
                }
                else
                {
                    // §6.2 工作区整体无法容纳：普通窗口最大化 + 记录
                    // （保留标题栏与任务栏；用户主动改变状态即清除标记）
                    _preAutoMaxBounds = _preOpenBounds;
                    _autoMaximizedByOpen = true;
                    _openedViaAutoMax = true;
                    WindowState = FormWindowState.Maximized;

                    KDiag("OpenPlaylist:auto-maximize（工作区无法容纳）");
                }
            }

            _playlist.Visible = true;
            FocusDiag("OpenPlaylist:afterVisible");
            ApplyPlaylistLayout(width);
            FocusDiag("OpenPlaylist:afterLayout");

            _playlist.ScheduleRefresh(force: true);

            if (announce)
                Player.VideoView.ShowOsd("播放列表已显示");

            FocusDiag("OpenPlaylist:exit");
        }
        catch (Exception ex)
        {
            KDiag("OpenPlaylist:EXCEPTION " + ex.GetType().Name + " " + ex.Message +
                  Environment.NewLine + ex.StackTrace);
            throw;
        }
    }

    void ClosePlaylist()
    {
        FocusDiag("ClosePlaylist:enter");

        try
        {
            _playlistOpen = false;

            if (_playlist != null)
                _playlist.Visible = false;


            // [V0.5.2-R3/§6.2] 打开时因空间不足自动最大化：
            // 用户期间未主动改变窗口状态（_autoMaximizedByOpen 未被清除）
            // → 还原打开前的普通窗口尺寸与状态；用户已改动 → 保持现状，
            // 不得累计增减尺寸，也不重放打开前位置
            if (_openedViaAutoMax)
            {
                if (_autoMaximizedByOpen && _preAutoMaxBounds != Rectangle.Empty)
                {
                    WindowState = FormWindowState.Normal;
                    SetWindowPos(Handle, IntPtr.Zero, _preAutoMaxBounds.Left,
                        _preAutoMaxBounds.Top, _preAutoMaxBounds.Width,
                        _preAutoMaxBounds.Height, SWP_LAYOUT);

                    KDiag($"ClosePlaylist:还原自动最大化前窗口 " +
                          $"({_preAutoMaxBounds.Left},{_preAutoMaxBounds.Top}," +
                          $"{_preAutoMaxBounds.Width}x{_preAutoMaxBounds.Height})");
                }
                else
                {
                    KDiag("ClosePlaylist:用户期间已改动窗口状态，保持现状不还原");
                }

                _autoMaximizedByOpen = false;
                _preAutoMaxBounds = Rectangle.Empty;
                _openedViaAutoMax = false;
            }

            // §6.1 普通右扩打开：关闭恢复原始宽度与位置
            //（当前仍最大化时保持最大化）
            else if (_preOpenBounds != Rectangle.Empty &&
                WindowState != FormWindowState.Maximized)
                SetWindowPos(Handle, IntPtr.Zero, _preOpenBounds.Left, _preOpenBounds.Top,
                    _preOpenBounds.Width, _preOpenBounds.Height, SWP_LAYOUT);

            _preOpenBounds = Rectangle.Empty;
            ApplyVideoViewport();

            // [V0.5.2-R2/P1] 焦点残留恢复：面板隐藏后焦点可能仍停留在
            // 面板子控件上（隐藏控件保持焦点，按键被其吞没且路由层已停用），
            // 此时一次性交还主窗体，播放快捷键链路（WndProc 转发）立即恢复。
            if (_playlist != null)
            {
                IntPtr focus = GetFocus();

                if (focus != IntPtr.Zero &&
                    (focus == _playlist.Handle || IsChild(_playlist.Handle, focus)))
                {
                    KDiag("ClosePlaylist:焦点残留 → 交还主窗体");
                    ReturnFocusToForm();
                }
            }

            Player.VideoView.ShowOsd("播放列表已隐藏");
            FocusDiag("ClosePlaylist:exit");
        }
        catch (Exception ex)
        {
            KDiag("ClosePlaylist:EXCEPTION " + ex.GetType().Name + " " + ex.Message +
                  Environment.NewLine + ex.StackTrace);
            throw;
        }
    }

    /// <summary>面板定位 + 视频视口收缩（打开/拖宽/关闭/移动共用）。</summary>
    void ApplyPlaylistLayout(int? playlistWidth = null)
    {
        if (_playlist == null)
            return;

        GetClientRect(Handle, out RECT cr);
        int clientW = cr.Right - cr.Left;
        int clientH = cr.Bottom - cr.Top;

        // [V0.5.2-R3] 条带宽度稳定来源 _playlistStripWidth（打开/拖宽时
        // 设定）；不再回读 _playlist.Width——旧实现 strip = Width + 5 的
        // 反馈环使每次 WM_WINDOWPOSCHANGED 重放时条带增长 5px（移动窗口
        // 时列表/视频尺寸漂移的根因之一）
        int width = playlistWidth ?? Math.Clamp(_playlistStripWidth - SplitterZone,
            MinPlaylistWidth, Math.Max(MinPlaylistWidth, clientW - SplitterZone));

        // 面板条带 = 面板宽度 + 左缘分隔区（视频区保持原尺寸的关键）
        int strip = width + SplitterZone;
        _playlistStripWidth = strip;

        _playlist.SetBounds(clientW - strip, 0, strip, clientH);

        if (DiagEnabled)
            KDiag($"LAYOUT clientW={clientW} clientH={clientH} strip={strip} " +
                  $"panelBounds=({clientW - strip},0,{strip},{clientH}) " +
                  $"arg={(playlistWidth.HasValue ? playlistWidth.Value.ToString() : "null")}");

        // Z 序：mpv 视频子窗口覆盖整个客户区且后创建，面板需置于其上，
        // 否则面板被视频画面盖住（V0.5.1 同类教训）
        _playlist.BringToFront();

        ApplyVideoViewport();
    }

    // 嵌入式 mpv 禁用子窗鼠标命中，宿主也须跳过，让主窗继续接收并转发输入。
    readonly Panel _videoHost = new() { Enabled = false, TabStop = false, BackColor = Color.Black };

    IntPtr FindVideoWindow() => _videoHost.IsHandleCreated
        ? FindWindowEx(_videoHost.Handle, IntPtr.Zero, "mpv", null)
        : IntPtr.Zero;

    void ApplyVideoViewport()
    {
        if (!_videoHost.IsHandleCreated || WindowState == FormWindowState.Minimized)
            return;

        GetClientRect(Handle, out RECT cr);
        int clientW = cr.Right - cr.Left;
        int clientH = cr.Bottom - cr.Top;

        int vpW = clientW;

        if (_playlistOpen && _playlist != null && _playlist.Visible)
            // 条带宽度含左缘分隔区（稳定来源，只扣一次）
            vpW = Math.Max(MinVideoWidth, clientW - _playlistStripWidth);

        _videoHost.SetBounds(0, 0, vpW, clientH);
    }

    /// <summary>拖宽面板（面板左缘 5px 区域触发）。</summary>
    public void AdjustPlaylistWidth(int newWidth)
    {
        if (_playlist == null || !_playlistOpen)
            return;

        GetClientRect(Handle, out RECT cr);
        int clientW = cr.Right - cr.Left;

        int oldWidth = _playlistStripWidth - SplitterZone;

        int width = Math.Clamp(newWidth, MinPlaylistWidth,
            Math.Max(MinPlaylistWidth, clientW - SplitterZone - MinVideoWidth));

        if (width == oldWidth)
            return;

        App.Settings.PlaylistWidth = width;
        _playlistStripWidth = width + SplitterZone;

        // 视频区不变：窗口宽度随面板宽度同步变化（左上角固定）
        if (WindowState != FormWindowState.Maximized)
        {
            GetWindowRect(Handle, out RECT wr);
            SetWindowPos(Handle, IntPtr.Zero, wr.Left, wr.Top,
                wr.Right - wr.Left + (width - oldWidth), wr.Bottom - wr.Top,
                SWP_LAYOUT);
        }

        ApplyPlaylistLayout(width);
    }

    /// <summary>拖宽结束：持久化面板宽度。</summary>
    public void CommitPlaylistWidth()
    {
        if (_playlist != null && _playlistOpen)
            App.Settings.PlaylistWidth = _playlistStripWidth - SplitterZone;

        App.SaveSettings();
    }

    // ------------------------------------------------------------------
    // 主键盘 1~6 窗口尺寸（V0.5.2-R1 需求3；V0.5.2-R4 修复）
    //
    // 1~4：以视频自然显示尺寸（NaturalPhysical：dwidth/dheight 启动采样，
    //      PAR 校正且按总旋转交换）为基准乘 0.5/1/1.5/2 得目标视频区域
    //      （物理像素）。绝对倍率，不基于上次结果继续相乘。
    //      窗口左上角不动、随客户区等比扩缩；超出工作区时进入最大化。
    // 5：普通窗口最大化；6：最大化/还原切换（记忆正常窗口边界）。
    //
    // [V0.5.2-R4] 坐标体系（docs/19 实测）：
    // R3 及以前：app.manifest 未嵌入产物（csproj 缺 ApplicationManifest），
    //   进程实际为 SYSTEM-DPI-Aware。在系统 DPI 显示器（150% 主屏）上
    //   进程空间 = 物理空间，验收全部通过；但在非系统 DPI 显示器
    //   （100% 副屏）上进程空间 = 物理 ×(144/96)=1.5，而 DWM 矩形、
    //   mpv 子窗物理尺寸为物理空间——GetWorkingArea 跨空间相减得到
    //   位置相关的假工作区，造成：
    //   Bug A：目标尺寸按 1.5 倍空间计算/设置，实际物理尺寸 = 目标×2/3
    //          （2 倍屏实际仅 1.33 倍，窗口占屏 67%）；
    //   Bug B：钳制把窗口推向随位置移动的假工作区左缘，右移量逐次
    //          收敛（比例 1/3），左边缘趋近屏幕垂直中线。
    // R4：csproj 嵌入 app.manifest（PerMonitorV2），全显示器进程空间 =
    //   物理空间；数字键路径改用 Screen.WorkingArea 原值（状态无关、
    //   确定性）+ WindowSizeLayout 纯函数（单元测试覆盖）+ 幂等跳过。
    // ------------------------------------------------------------------

    Size _naturalNoSwap = Size.Empty;

    // [V0.5.3 问题5] _naturalNoSwap 采样对应的文件路径：窗口跟随尺寸
    // 仅在采样与当前文件一致时生效（防止切换文件瞬间使用旧尺寸）
    string _naturalPath = "";

    // [V0.5.3 问题5 反馈修复] 本跟随情况B 自动最大化标记：用户未改动
    // 窗口状态前，新视频放得下 100% 时还原普通态并设跟随尺寸；用户主动
    // 改动窗口状态（拖动/缩放/最大化键/还原键/全屏/数字键）即清除
    // （与 _autoMaximizedByOpen 同机制，清除点见 WndProc /
    // ApplyWindowSizeCore / CycleFullscreen）
    bool _followAutoMax;

    void RefreshNaturalNoSwap()
    {
        try
        {
            int w = Player.GetPropertyInt("dwidth");
            int h = Player.GetPropertyInt("dheight");

            if (w > 0 && h > 0)
            {
                _naturalNoSwap = new Size(w, h);
                _naturalPath = Player.Path;
            }
        }
        catch { }
    }

    /// <summary>当前自然显示尺寸（物理像素，按总旋转交换）。</summary>
    Size NaturalPhysical()
    {
        Size s = _naturalNoSwap;

        if (s.Width <= 0 || s.Height <= 0)
            return s;

        if (Player.TotalRotate % 180 == 90)
            s = new Size(s.Height, s.Width);

        return s;
    }

    /// <summary>[V0.5.3 问题5] 窗口尺寸跟随视频（factor=1.0 复用
    /// WindowSizeLayout，与数字键 1~4 同一布局纯函数）：
    /// - 目标视频区域 = 自然显示尺寸（物理像素，总旋转交换后）；
    /// - 外窗 = 目标 + 播放列表条带 + 非客户区占用；
    /// - 情况A：工作区可容纳 → 精确设置外窗（左上角不动；幂等跳过）；
    /// - 情况B：工作区放不下 → 普通窗口最大化（视频随后自适应）；
    /// - 最大化态区分来源（用户实机反馈修复）：本跟随情况B 自动最大化且
    ///   用户未改动窗口状态（_followAutoMax）→ 新视频放得下时还原普通态
    ///   并设跟随尺寸；用户主动最大化 → 保持（视频适应窗口）；
    /// - 全屏/自然尺寸未就绪 → 返回 false（调用方走原路径）。
    /// 返回 true 表示本轮已由跟随逻辑处理（含幂等跳过、最大化与还原）。</summary>
    bool TryApplyVideoFollowSize()
    {
        if (Player.Fullscreen)
            return false;

        // 最大化态仅在本跟随自动最大化（_followAutoMax）时参与跟随；
        // 用户主动最大化保持现状（视频适应窗口大小）
        if (WindowState != FormWindowState.Normal &&
            !(WindowState == FormWindowState.Maximized && _followAutoMax))
            return false;

        Size nat = NaturalPhysical();

        if (nat.Width <= 0 || nat.Height <= 0)
            return false;   // 自然尺寸未知（纯音频/未加载）：原路径处理

        // 采样与当前文件不一致 → 本轮跳过（StartFile 采样回调补触发）
        if (_naturalPath != Player.Path)
            return false;

        int stripP = _playlistOpen && _playlist != null && _playlist.Visible
            ? _playlistStripWidth : 0;

        // 与数字键路径同口径：Screen.WorkingArea 原值（PerMonitorV2 物理
        // 空间，状态无关、确定性；docs/19 §2）
        Screen screen = Screen.FromHandle(Handle);
        Rectangle wa = screen.WorkingArea;

        bool wasMaximized = WindowState == FormWindowState.Maximized;

        WindowSizeLayout.Result layout = ComputeFollowLayout(
            nat, stripP, wa, wasMaximized);

        KDiag($"FOLLOWSIZE path={Player.Path} nat={nat.Width}x{nat.Height} " +
              $"strip={stripP} max={(wasMaximized ? "Y" : "N")} " +
              $"case={(layout.CaseA ? "A" : "B")} " +
              $"skip={(layout.SkipSet ? "Y" : "N")} " +
              $"win={layout.WinW}x{layout.WinH}@({layout.X},{layout.Y}) " +
              $"wa={wa.Width}x{wa.Height}");

        if (!layout.CaseA)
        {
            // 工作区放不下 100%：普通窗口最大化（保留标题栏与任务栏）；
            // 已是自动最大化态则保持（新视频同样放不下）
            if (!wasMaximized)
            {
                GetWindowRect(Handle, out RECT wr);
                _preAutoMaxBounds = new Rectangle(wr.Left, wr.Top,
                    wr.Right - wr.Left, wr.Bottom - wr.Top);
            }

            _autoMaximizedByOpen = false;
            _followAutoMax = true;
            WindowState = FormWindowState.Maximized;
            return true;
        }

        // 情况A：自动最大化态且新视频放得下 → 先还原普通态再设跟随尺寸
        // （WinForms 状态切换同步生效，还原边界 = 最大化前边界）
        if (wasMaximized)
        {
            WindowState = FormWindowState.Normal;
            layout = ComputeFollowLayout(nat, stripP, wa, false);
        }

        _followAutoMax = false;

        if (layout.SkipSet)
            return true;   // 已满足目标：幂等跳过

        SetWindowPos(Handle, IntPtr.Zero, layout.X, layout.Y,
            layout.WinW, layout.WinH, SWP_LAYOUT);

        return true;
    }

    /// <summary>跟随布局计算（当前窗口状态下的非客户区占用实测）。</summary>
    WindowSizeLayout.Result ComputeFollowLayout(Size nat, int stripP,
        Rectangle wa, bool maximized)
    {
        GetClientRect(Handle, out RECT clientRect);
        GetWindowRect(Handle, out RECT windowRect);

        int clientW = clientRect.Right - clientRect.Left;
        int clientH = clientRect.Bottom - clientRect.Top;
        int borderW = (windowRect.Right - windowRect.Left) - clientW;
        int borderH = (windowRect.Bottom - windowRect.Top) - clientH;

        Rectangle cur = new Rectangle(windowRect.Left, windowRect.Top,
            windowRect.Right - windowRect.Left,
            windowRect.Bottom - windowRect.Top);

        return WindowSizeLayout.Compute(nat.Width, nat.Height, 1.0, stripP,
            borderW, borderH, wa, cur, maximized);
    }

    Rectangle _restoreBounds = Rectangle.Empty;

    // 播放列表条带宽度（P 空间，含分隔线）——稳定数据来源：
    // 打开/拖宽时设定，布局重放不再回读 _playlist.Width（消除 +5 反馈环）
    int _playlistStripWidth;

    // §6.2：打开列表因空间不足自动最大化时记录；用户随后主动改变窗口
    // 状态（移动/缩放/最大化键/全屏）即清除；关闭列表时据此还原
    bool _autoMaximizedByOpen;
    Rectangle _preAutoMaxBounds = Rectangle.Empty;

    // §6.2：本次打开是否经由"空间不足自动最大化"路径（用户改动不清除；
    // 关闭时据此决定还原与否——用户未改才还原，改过则保持现状不累计增减）
    bool _openedViaAutoMax;

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public IntPtr hWnd;
        public IntPtr hWndInsertAfter;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public uint flags;
    }

    [DllImport("user32")]
    static extern bool GetClientRect(IntPtr hWnd, out RECT rect);

    public void ApplyWindowSize(int mode)
    {
        if (!IsDisposed && !Disposing)
            BeginInvoke(() => ApplyWindowSizeCore(mode));
    }

    void ApplyWindowSizeCore(int mode)
    {
        const uint SWP_FLAGS = 0x0010 | 0x0004; // SWP_NOACTIVATE | SWP_NOZORDER

        switch (mode)
        {
            case >= 1 and <= 4:
            {
                double factor = mode == 1 ? 0.5 : mode == 2 ? 1.0 : mode == 3 ? 1.5 : 2.0;
                string name = mode == 1 ? "半倍屏" : mode == 2 ? "1 倍屏" :
                              mode == 3 ? "1.5 倍屏" : "2 倍屏";

                // 自然显示尺寸（物理像素）→ 目标视频区域（物理像素）。
                // [V0.5.2-R4] app.manifest 已嵌入，进程为 PerMonitorV2：
                // 本进程 Win32/WinForms 空间 = 物理空间在全部显示器上成立
                // （R3 之前仅在系统 DPI 显示器上成立——两窗口 Bug 根因，docs/19）。
                Size natPhy = NaturalPhysical();

                if (natPhy.Width <= 0 || natPhy.Height <= 0)
                {
                    Player.VideoView.ShowOsd(name + "：视频尺寸未知");
                    return;
                }

                GetClientRect(Handle, out RECT clientRect);
                GetWindowRect(Handle, out RECT windowRect);

                int clientW = clientRect.Right - clientRect.Left;
                int clientH = clientRect.Bottom - clientRect.Top;
                int borderW = (windowRect.Right - windowRect.Left) - clientW;
                int borderH = (windowRect.Bottom - windowRect.Top) - clientH;

                // 播放列表条带占用（稳定来源，只扣一次）
                int stripP = _playlistOpen && _playlist != null && _playlist.Visible
                    ? _playlistStripWidth : 0;

                // [V0.5.2-R4] 工作区直接使用 Screen.WorkingArea（与窗口矩形同空间，
                // PerMonitorV2 下为物理像素）。不再经 WinApiHelp.GetWorkingArea 的
                // DWM 边框修正——该修正量依赖当前窗口矩形与 DWM 矩形之差，随窗口
                // 位置/状态变化（普通与最大化的修正量不同），跨坐标空间相减时
                // 产生位置相关的假工作区（R3 右移漂移根因之一，docs/19）。
                Screen screen = Screen.FromHandle(Handle);
                Rectangle wa = screen.WorkingArea;
                Rectangle cur = new Rectangle(windowRect.Left, windowRect.Top,
                    windowRect.Right - windowRect.Left,
                    windowRect.Bottom - windowRect.Top);

                WindowSizeLayout.Result layout = WindowSizeLayout.Compute(
                    natPhy.Width, natPhy.Height, factor, stripP,
                    borderW, borderH, wa, cur,
                    WindowState == FormWindowState.Maximized);

                KDiag($"SIZEDIAG mode={mode} natPhy={natPhy.Width}x{natPhy.Height} " +
                      $"factor={factor} target={layout.TargetW}x{layout.TargetH} " +
                      $"strip={stripP} border={borderW}x{borderH} " +
                      $"winTarget={layout.WinW}x{layout.WinH} " +
                      $"wa={wa.Width}x{wa.Height}@({wa.X},{wa.Y}) " +
                      $"client={clientW}x{clientH} " +
                      $"window={cur.Width}x{cur.Height}@({cur.X},{cur.Y}) " +
                      $"case={(layout.CaseA ? "A" : "B")} " +
                      $"skip={(layout.SkipSet ? "Y" : "N")} " +
                      $"dpi={GetDpi(Handle)}");

                if (layout.CaseA)
                {
                    if (layout.SkipSet)
                    {
                        // 已满足目标（尺寸与位置均一致）：跳过窗口重设（幂等，
                        // 避免重复按键引起无谓的 WM_SIZE 链）
                        KDiag($"SIZEDIAG-FINAL mode={mode} case=A skip " +
                              $"win={cur.Width}x{cur.Height}@({cur.X},{cur.Y})");
                        Player.VideoView.ShowOsd($"{name} {layout.TargetW}×{layout.TargetH}");
                        break;
                    }

                    // [V0.5.2-R3] 处于最大化时先回普通态再设精确目标：
                    // 否则 WindowState 停留 Maximized，后续 F6 右扩判断
                    // （wasMax）与拖动还原（记住的 RestoreBounds）都会误判
                    if (WindowState == FormWindowState.Maximized)
                        WindowState = FormWindowState.Normal;

                    KDiag($"SIZEDIAG-SWP mode={mode} x={layout.X} y={layout.Y} " +
                          $"cx={layout.WinW} cy={layout.WinH}");
                    SetWindowPos(Handle, IntPtr.Zero, layout.X, layout.Y,
                        layout.WinW, layout.WinH, SWP_FLAGS);

                    // 回读实际结果（独立于计算值的验证）
                    GetWindowRect(Handle, out RECT afterRect);

                    KDiag($"SIZEDIAG-FINAL mode={mode} case=A " +
                          $"win={afterRect.Right - afterRect.Left}x{afterRect.Bottom - afterRect.Top}" +
                          $"@({afterRect.Left},{afterRect.Top}) " +
                          $"osdPhy={layout.TargetW}x{layout.TargetH}");

                    // OSD 反映实际显示结果（目标本身即物理像素）
                    Player.VideoView.ShowOsd($"{name} {layout.TargetW}×{layout.TargetH}");
                }
                else
                {
                    // 情况B：工作区整体无法容纳——进入普通窗口最大化
                    // （保留标题栏与任务栏，不进全屏），最大化后在
                    // 剩余视频区域最大等比适配（mpv 负责等比渲染）
                    _preAutoMaxBounds = cur;
                    _autoMaximizedByOpen = false;   // 数字键主动最大化，非列表自动
                    _followAutoMax = false;         // 数字键主动最大化（用户意图）
                    WindowState = FormWindowState.Maximized;

                    // 最大化完成后测量实际视频区域并回显实际内容尺寸
                    TaskHelp.Run(() =>
                    {
                        Thread.Sleep(500);

                        if (IsDisposed || Disposing)
                            return;

                        BeginInvoke(() =>
                        {
                            try
                            {
                                int osdW = Player.GetPropertyInt("osd-width");
                                int osdH = Player.GetPropertyInt("osd-height");

                                if (osdW > 0 && osdH > 0)
                                {
                                    // osd-width/height 即物理像素的视频区域；
                                    // 区域内最大等比适配的内容尺寸
                                    double areaW = osdW;
                                    double areaH = osdH;
                                    double scale = Math.Min(
                                        areaW / natPhy.Width, areaH / natPhy.Height);
                                    int cw = (int)Math.Floor(natPhy.Width * scale);
                                    int ch = (int)Math.Floor(natPhy.Height * scale);

                                    KDiag($"SIZEDIAG-FINAL mode={mode} case=B " +
                                          $"osd={osdW}x{osdH} content={cw}x{ch}");

                                    Player.VideoView.ShowOsd(
                                        $"{name}（最大适配） {cw}×{ch}");
                                }
                            }
                            catch { }
                        });
                    });
                }
                break;
            }

            case 5:
            {
                if (WindowState != FormWindowState.Maximized)
                    WindowState = FormWindowState.Maximized;

                // [V0.5.2-R3] 用户主动最大化：清除列表自动最大化标记
                _autoMaximizedByOpen = false;
                // [V0.5.3] 用户主动最大化：清除跟随自动最大化标记
                //（此后切换文件保持最大化，视频适应窗口）
                _followAutoMax = false;
                Player.VideoView.ShowOsd("最大化");
                break;
            }

            case 6:
            {
                if (WindowState == FormWindowState.Maximized)
                {
                    WindowState = FormWindowState.Normal;

                    if (_restoreBounds != Rectangle.Empty)
                        SetWindowPos(Handle, IntPtr.Zero,
                            _restoreBounds.X, _restoreBounds.Y,
                            _restoreBounds.Width, _restoreBounds.Height, SWP_FLAGS);

                    _autoMaximizedByOpen = false;
                    _followAutoMax = false;   // 用户主动还原（V0.5.3）
                    Player.VideoView.ShowOsd("还原");
                }
                else
                {
                    GetWindowRect(Handle, out RECT wr);
                    _restoreBounds = new Rectangle(wr.Left, wr.Top,
                        wr.Right - wr.Left, wr.Bottom - wr.Top);

                    WindowState = FormWindowState.Maximized;
                    _autoMaximizedByOpen = false;
                    _followAutoMax = false;   // 用户主动最大化（V0.5.3）
                    Player.VideoView.ShowOsd("最大化");
                }

                break;
            }
        }
    }

    Point ParseGeometry(string input, int width, int height)
    {
        int x = int.MaxValue;
        int y = int.MaxValue;

        Match match = Regex.Match(input, @"^\+(\d+)%?\+(\d+)%?$");

        if (match.Success)
        {
            Rectangle workingArea = GetWorkingArea(Handle, Screen.FromHandle(Handle).WorkingArea);

            x = int.Parse(match.Groups[1].Value);
            y = int.Parse(match.Groups[2].Value);

            x = workingArea.Left + Convert.ToInt32((workingArea.Width - width) / 100.0 * x);
            y = workingArea.Top + Convert.ToInt32((workingArea.Height - height) / 100.0 * y);
        }

        return new Point(x, y);
    }

    public void CycleFullscreen(bool enabled)
    {
        _lastCycleFullscreen = Environment.TickCount;
        Player.Fullscreen = enabled;

        if (enabled)
        {
            if (WindowState != FormWindowState.Maximized || FormBorderStyle != FormBorderStyle.None)
            {
                FormBorderStyle = FormBorderStyle.None;
                WindowState = FormWindowState.Maximized;

                if (_wasMaximized)
                {
                    Rectangle bounds = Screen.FromControl(this).Bounds;
                    uint SWP_SHOWWINDOW = 0x0040;
                    IntPtr HWND_TOP= IntPtr.Zero;
                    SetWindowPos(Handle, HWND_TOP, bounds.X, bounds.Y, bounds.Width, bounds.Height, SWP_SHOWWINDOW);
                }
            }
        }
        else
        {
            if (WindowState == FormWindowState.Maximized && FormBorderStyle == FormBorderStyle.None)
            {
                if (_wasMaximized)
                    WindowState = FormWindowState.Maximized;
                else
                {
                    WindowState = FormWindowState.Normal;

                    if (!Player.WasInitialSizeSet)
                        SetFormPosAndSize();
                }

                FormBorderStyle = Player.Border ? FormBorderStyle.Sizable : FormBorderStyle.None;

                if (!KeepSize())
                    SetFormPosAndSize();
            }
        }
    }

    public int GetHorizontalLocation(Screen screen)
    {
        Rectangle workingArea = GetWorkingArea(Handle, screen.WorkingArea);
        Rectangle rect = new Rectangle(Left - workingArea.X, Top - workingArea.Y, Width, Height);

        if (workingArea.Width / (float)Width < 1.1)
            return 0;

        if (rect.X * 3 < workingArea.Width - rect.Right)
            return -1;

        if (rect.X > (workingArea.Width - rect.Right) * 3)
            return 1;

        return 0;
    }

    public int GetVerticalLocation(Screen screen)
    {
        Rectangle workingArea = GetWorkingArea(Handle, screen.WorkingArea);
        Rectangle rect = new Rectangle(Left - workingArea.X, Top - workingArea.Y, Width, Height);

        if (workingArea.Height / (float)Height < 1.1)
            return 0;

        if (rect.Y * 3 < workingArea.Height - rect.Bottom)
            return -1;

        if (rect.Y > (workingArea.Height - rect.Bottom) * 3)
            return 1;

        return 0;
    }

    public void InitAndBuildContextMenu()
    {
        ContextMenu.Closed -= ContextMenu_Closed;
        ContextMenu.Items.Clear();
        ContextMenu.Closed += ContextMenu_Closed;
        ContextMenu.UseLayoutRounding = true;

        var (menuBindings, confBindings) = App.InputConf.GetBindings();
        _confBindings = confBindings;
        var activeBindings = InputHelp.GetActiveBindings(menuBindings);
        foreach (var (key, command) in Shortcuts.Overrides)
        {
            foreach (var old in activeBindings.Keys.Where(k => Shortcuts.Normalize(k) == key).ToArray())
                activeBindings.Remove(old);
            if (command != "") activeBindings[key] = new Binding(command: command, input: key);
        }

        foreach (Binding binding in menuBindings)
        {
            Binding tempBinding = binding;

            if (!binding.IsMenu)
                continue;

            var menuItem = MenuHelp.Add(ContextMenu.Items, tempBinding.Comment);

            if (menuItem != null)
            {
                menuItem.Click += (sender, args) => {
                    try {
                        TaskHelp.Run(() => {
                            MenuAutoResetEvent.WaitOne();
                            System.Windows.Application.Current.Dispatcher.Invoke(
                                DispatcherPriority.Background, new Action(delegate { }));
                            if (!string.IsNullOrEmpty(tempBinding.Command))
                                Player.Command(tempBinding.Command);                
                        });
                    }
                    catch (Exception ex) {
                        Msg.ShowException(ex);
                    }
                };

                menuItem.InputGestureText = InputHelp.GetBindingsForCommand(activeBindings, tempBinding.Command);
            }
        }

        _contextMenuIsReady = true;
    }
    
    void Player_FileLoaded()
    {
        // [V0.5.3 问题1] 原实现每个文件切换都强制全量重建播放列表
        // （Items.Clear → 滚动重置顶端）。改为非强制：播放列表内容未变
        // 时走低亮+时长路径（PlaylistPanel.ScheduleRefresh 内部按
        // count 判定），滚动位置保持，跟随滚动由 HighlightCurrent 处理。
        // 内容真正变化（增删/展开）由 playlist-count 观察回调触发重建。
        _playlist?.ScheduleRefresh();

        BeginInvoke(() => {
            SetTitleInternal();

            int interval = (int)(Player.Duration.TotalMilliseconds / 100);

            if (interval < 100)
                interval = 100;

            if (interval > 1000)
                interval = 1000;

            ProgressTimer.Interval = interval;
            UpdateProgressBar();
        });

        string path = Player.GetPropertyString("path");

        path = MainPlayer.ConvertFilePath(path);

        if (path.Contains("://"))
        {
            string title = Player.GetPropertyString("media-title");

            if (!string.IsNullOrEmpty(title) && path != title)
                path = path + "|" + title;
        }

        if (!string.IsNullOrEmpty(path) && path != "-" && path != @"bd://" && path != @"dvd://")
        {
            if (App.Settings.RecentFiles.Contains(path))
                App.Settings.RecentFiles.Remove(path);

            App.Settings.RecentFiles.Insert(0, path);

            while (App.Settings.RecentFiles.Count > App.RecentCount)
                App.Settings.RecentFiles.RemoveAt(App.RecentCount);
        }
    }

    void SetTitle() => BeginInvoke(SetTitleInternal);

    void SetTitleInternal()
    {
        string? title = Title;

        if (title == "${filename}" && Player.Path.ContainsEx("://"))
            title = "${media-title}";

        string text = Player.Expand(title);

        if (text == "(unavailable)" || Player.PlaylistPos == -1)
            text = "EddieFlashPlayer";

        Text = text;
    }

    void SaveWindowProperties()
    {
        if (WindowState == FormWindowState.Normal && WasShown)
        {
            SavePosition();
            App.Settings.WindowSize = ClientSize;
        }
    }

    void SavePosition()
    {
        Point pos = new Point(Left + Width / 2, Top + Height / 2);
        Screen screen = Screen.FromControl(this);

        int x = GetHorizontalLocation(screen);
        int y = GetVerticalLocation(screen);

        if (x == -1) pos.X = Left;
        if (x ==  1) pos.X = Left + Width;
        if (y == -1) pos.Y = Top;
        if (y ==  1) pos.Y = Top + Height;

        App.Settings.WindowPosition = pos;
        App.Settings.WindowLocation = new Point(x, y);
    }

    protected override CreateParams CreateParams {
        get {
            CreateParams cp = base.CreateParams;
            cp.Style |= 0x00020000 /* WS_MINIMIZEBOX */;
            return cp;
        }
    }

    string? _title;

    public string? Title {
        get => _title;
        set {
            if (string.IsNullOrEmpty(value))
                return;

            if (value.EndsWith("} - mpv"))
                value = value.Replace("} - mpv", "} - EddieFlashPlayer");

            _title = value;
        }
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case 0x0007: // WM_SETFOCUS
            case 0x0008: // WM_KILLFOCUS
            case 0x0021: // WM_MOUSEACTIVATE
            case 0x0100: // WM_KEYDOWN
            case 0x0101: // WM_KEYUP
            case 0x0104: // WM_SYSKEYDOWN
            case 0x0105: // WM_SYSKEYUP
            case 0x0201: // WM_LBUTTONDOWN
            case 0x0202: // WM_LBUTTONUP
            case 0x0204: // WM_RBUTTONDOWN
            case 0x0205: // WM_RBUTTONUP
            case 0x0206: // WM_RBUTTONDBLCLK
            case 0x0207: // WM_MBUTTONDOWN
            case 0x0208: // WM_MBUTTONUP
            case 0x0209: // WM_MBUTTONDBLCLK
            case 0x020a: // WM_MOUSEWHEEL
            case 0x020b: // WM_XBUTTONDOWN
            case 0x020c: // WM_XBUTTONUP
            case 0x020e: // WM_MOUSEHWHEEL
            case 0x0280: // WM_IME_REPORT
            case 0x0281: // WM_IME_SETCONTEXT
            case 0x0282: // WM_IME_NOTIFY
            case 0x0283: // WM_IME_CONTROL
            case 0x0284: // WM_IME_COMPOSITIONFULL
            case 0x0285: // WM_IME_SELECT
            case 0x0286: // WM_IME_CHAR
            case 0x0288: // WM_IME_REQUEST
            case 0x0290: // WM_IME_KEYDOWN
            case 0x0291: // WM_IME_KEYUP
            case 0x02a3: // WM_MOUSELEAVE
                {
                    // [DIAG5] 窗体侧消息日志
                    try
                    {
                        if (DiagEnabled && (m.Msg == 0x0201 || m.Msg == 0x0202 || m.Msg == 0x0200))
                        {
                            WriteDiagnostic(
                                $"{DateTime.Now:HH:mm:ss.fff} FORM msg=0x{m.Msg:X4}{Environment.NewLine}");
                        }
                    }
                    catch { }

                    bool ignore = false;

                    if (m.Msg == 0x0100) // WM_KEYDOWN
                    {
                        Keys keyCode = (Keys)(int)m.WParam & Keys.KeyCode;

                        KDiag($"FORM-WNDPROC WM_KEYDOWN key={keyCode} ignore={ignore}");

                        if (keyCode == Keys.Escape && _contextMenuIsReady && ContextMenu.IsOpen)
                        {
                            ignore = true;
                            ContextMenu.IsOpen = false;
                        }

                        // Esc 取消正在进行的框选（任务书 §10.2）
                        if (keyCode == Keys.Escape && _interaction == MouseInteraction.RubberBand)
                        {
                            ignore = true;
                            CancelInteraction();
                        }
                    }
                    else if (m.Msg == 0x0007 || m.Msg == 0x0008)
                    {
                        KDiag($"FORM-WNDPROC msg=0x{m.Msg:X4} (SETFOCUS/KILLFOCUS) lParam=0x{m.LParam.ToInt64():X}");
                    }

                    if (MpvWindowHandle == IntPtr.Zero || !IsWindow(MpvWindowHandle))
                        MpvWindowHandle = FindVideoWindow();

                    if (MpvWindowHandle != IntPtr.Zero && !ignore)
                    {
                        EnsureMpvSubclass();

                        if (MpvWindowHandle != IntPtr.Zero && !ignore)
                            m.Result = SendMessage(MpvWindowHandle, m.Msg, m.WParam, m.LParam);
                    }
                }
                break;
            case 0x0047: // WM_WINDOWPOSCHANGED
                if (DiagEnabled)
                {
                    try
                    {
                        var wp = Marshal.PtrToStructure<WINDOWPOS>(m.LParam);
                        KDiag($"WINDOWPOSCHANGED hwnd=0x{wp.hWnd.ToInt64():X} " +
                              $"x={wp.x} y={wp.y} cx={wp.cx} cy={wp.cy} flags=0x{wp.flags:X}");
                    }
                    catch { }
                }
                break;

            case 0x001A: // WM_SETTINGCHANGE
                UpdateDarkMode();
                break;
            case 0x51: // WM_INPUTLANGCHANGE
                ActivateKeyboardLayout(m.LParam, 0x00000100u /*KLF_SETFORPROCESS*/);
                break;
            case 0x319: // WM_APPCOMMAND
                {
                    string? key = MpvHelp.WM_APPCOMMAND_to_mpv_key((int)(m.LParam.ToInt64() >> 16 & ~0xf000));
                    bool inputMediaKeys = Player.GetPropertyBool("input-media-keys");

                    if (key != null && inputMediaKeys)
                    {
                        Player.Command("keypress " + key);
                        m.Result = new IntPtr(1);
                        return;
                    }
                }
                break;
            case 0x312: // WM_HOTKEY
                GlobalHotkey.Execute(m.WParam.ToInt32());
                break;
            case 0x200: // WM_MOUSEMOVE
                if (Environment.TickCount - _lastCycleFullscreen > 500)
                {
                    Point pos = PointToClient(Cursor.Position);
                    Player.Command($"mouse {pos.X} {pos.Y}");
                }

                if (IsCursorPosDifferent(_lastCursorPosition))
                    ShowCursor();
                break;
            case 0x203: // WM_LBUTTONDBLCLK
                {
                    Point pos = PointToClient(Cursor.Position);
                    Player.Command($"mouse {pos.X} {pos.Y} 0 double");
                }
                break;
            case 0x2E0: // WM_DPICHANGED
                {
                    if (DiagEnabled)
                        KDiag($"DPICHANGED dpi={m.WParam.ToInt64() & 0xFFFF}");

                    if (!WasShown)
                        break;

                    RECT rect = Marshal.PtrToStructure<RECT>(m.LParam);
                    SetWindowPos(Handle, IntPtr.Zero, rect.Left, rect.Top, rect.Width, rect.Height, 0);
                }
                break;
            case 0x0112: // WM_SYSCOMMAND
                {
                    // with title-bar=no when the window is restored from minimizing the height is too high  
                    if (!Player.TitleBar)
                    {
                        int SC_MINIMIZE = 0xF020;

                        if (m.WParam == (nint)SC_MINIMIZE)
                        {
                            MaximumSize = Size;
                            _maxSizeSet = true;
                        }
                    }

                    // [V0.5.3] 用户经系统按钮最大化/还原：清除跟随自动
                    // 最大化标记（此后切换文件保持用户选择的状态）
                    const int SC_MAXIMIZE_USER = 0xF030;
                    const int SC_RESTORE_USER = 0xF120;

                    if (m.WParam == (nint)SC_MAXIMIZE_USER ||
                        m.WParam == (nint)SC_RESTORE_USER)
                        _followAutoMax = false;
                }
                break;
            case 0x0083: // WM_NCCALCSIZE
                if ((int)m.WParam == 1 && !Player.TitleBar && !IsFullscreen)
                {
                    var nccalcsize_params = Marshal.PtrToStructure<NCCALCSIZE_PARAMS>(m.LParam);
                    RECT[] rects = nccalcsize_params.rgrc;
                    int h = GetTitleBarHeight(Handle, GetDpi(Handle));
                    rects[0].Top = rects[0].Top - h;
                    Marshal.StructureToPtr(nccalcsize_params, m.LParam, false);
                }
                break;
            case 0x231: // WM_ENTERSIZEMOVE
            case 0x005: // WM_SIZE
                // [V0.5.2-R3] 用户主动拖动/缩放即清除"打开列表自动最大化"
                // 标记（§6.2：关闭列表时据此决定是否还原旧窗口状态）
                // [V0.5.3] 同机制清除跟随自动最大化标记（用户已接管窗口状态）
                if (m.Msg == 0x231)
                {
                    _autoMaximizedByOpen = false;
                    _followAutoMax = false;
                }

                if (DiagEnabled && m.Msg == 0x005)
                    KDiag($"SIZE clientNow={ClientSize.Width}x{ClientSize.Height}");
                if (Player.SnapWindow)
                    SnapManager.OnSizeAndEnterSizeMove(this);
                break;
            case 0x214: // WM_SIZING
                if (DiagEnabled)
                {
                    try
                    {
                        RECT sr = Marshal.PtrToStructure<RECT>(m.LParam);
                        KDiag($"SIZING wparam=0x{m.WParam.ToInt64():X} " +
                              $"rectIn={sr.Right - sr.Left}x{sr.Bottom - sr.Top}@({sr.Left},{sr.Top})");
                    }
                    catch { }
                }

                if (Player.KeepaspectWindow)
                {
                    RECT rc = Marshal.PtrToStructure<RECT>(m.LParam);
                    RECT r = rc;
                    SubtractWindowBorders(Handle, ref r, GetDpi(Handle), !Player.TitleBar);

                    int c_w = r.Right - r.Left, c_h = r.Bottom - r.Top;
                    Size videoSize = Player.VideoSize;

                    if (videoSize == Size.Empty)
                        videoSize = new Size(16, 9);

                    double aspect = videoSize.Width / (double)videoSize.Height;
                    int d_w = (int)Math.Ceiling(c_h * aspect - c_w);
                    int d_h = (int)Math.Floor(c_w / aspect - c_h);

                    int[] d_corners = { d_w, d_h, -d_w, -d_h };
                    int[] corners = { rc.Left, rc.Top, rc.Right, rc.Bottom };
                    int corner = GetResizeBorder(m.WParam.ToInt32());

                    if (corner >= 0)
                        corners[corner] -= d_corners[corner];

                    Marshal.StructureToPtr(new RECT(corners[0], corners[1], corners[2], corners[3]), m.LParam, false);
                    m.Result = new IntPtr(1);
                }
                return;
            case 0x84: // WM_NCHITTEST
                // resize borderless window
                if ((!Player.Border || !Player.TitleBar) && !Player.Fullscreen)
                {
                    const int HTCLIENT = 1;
                    const int HTLEFT = 10;
                    const int HTRIGHT = 11;
                    const int HTTOP = 12;
                    const int HTTOPLEFT = 13;
                    const int HTTOPRIGHT = 14;
                    const int HTBOTTOM = 15;
                    const int HTBOTTOMLEFT = 16;
                    const int HTBOTTOMRIGHT = 17;

                    int x = (short)(m.LParam.ToInt32() & 0xFFFF); // LoWord
                    int y = (short)(m.LParam.ToInt32() >> 16);    // HiWord

                    Point pt = PointToClient(new Point(x, y));
                    Size cs = ClientSize;
                    m.Result = new IntPtr(HTCLIENT);
                    int distance = FontHeight / 3;

                    if (pt.X >= cs.Width - distance && pt.Y >= cs.Height - distance && cs.Height >= distance)
                        m.Result = new IntPtr(HTBOTTOMRIGHT);
                    else if (pt.X <= distance && pt.Y >= cs.Height - distance && cs.Height >= distance)
                        m.Result = new IntPtr(HTBOTTOMLEFT);
                    else if (pt.X <= distance && pt.Y <= distance && cs.Height >= distance)
                        m.Result = new IntPtr(HTTOPLEFT);
                    else if (pt.X >= cs.Width - distance && pt.Y <= distance && cs.Height >= distance)
                        m.Result = new IntPtr(HTTOPRIGHT);
                    else if (pt.Y <= distance && cs.Height >= distance)
                        m.Result = new IntPtr(HTTOP);
                    else if (pt.Y >= cs.Height - distance && cs.Height >= distance)
                        m.Result = new IntPtr(HTBOTTOM);
                    else if (pt.X <= distance && cs.Height >= distance)
                        m.Result = new IntPtr(HTLEFT);
                    else if (pt.X >= cs.Width - distance && cs.Height >= distance)
                        m.Result = new IntPtr(HTRIGHT);

                    return;
                }
                break;
            case 0x4A: // WM_COPYDATA
                {
                    var copyData = (CopyDataStruct)m.GetLParam(typeof(CopyDataStruct))!;
                    string[] args = copyData.lpData.Split('\n');
                    string mode = args[0];
                    args = args.Skip(1).ToArray();

                    switch (mode)
                    {
                        case "single":
                            Player.LoadFiles(args, true, false);
                            break;
                        case "queue":
                            foreach (string file in args)
                                Player.CommandV("loadfile", file, "append");
                            break;
                        case "command":
                            Player.Command(args[0]);
                            break;
                    }

                    Activate();
                }
                return;
            case 0x216: // WM_MOVING
                if (DiagEnabled)
                {
                    try
                    {
                        RECT mr = Marshal.PtrToStructure<RECT>(m.LParam);
                        KDiag($"MOVING rectIn={mr.Right - mr.Left}x{mr.Bottom - mr.Top}@({mr.Left},{mr.Top})");
                    }
                    catch { }
                }

                if (Player.SnapWindow)
                    SnapManager.OnMoving(ref m);

                if (DiagEnabled)
                {
                    try
                    {
                        RECT mr2 = Marshal.PtrToStructure<RECT>(m.LParam);
                        KDiag($"MOVING rectOut={mr2.Right - mr2.Left}x{mr2.Bottom - mr2.Top}@({mr2.Left},{mr2.Top})");
                    }
                    catch { }
                }
                break;
        }

        if (m.Msg == _taskbarButtonCreatedMessage && Player.TaskbarProgress)
        {
            _taskbar = new Taskbar(Handle);
            ProgressTimer.Start();
        }

        // beep sound when closed using taskbar due to exception
        if (!IsDisposed)
            base.WndProc(ref m);
    }

    protected override void OnActivated(EventArgs e)
    {
        KDiag("FORM-ACTIVATED");
        base.OnActivated(e);
        ApplyCaption(true);

        if (_maxSizeSet)
        {
            TaskHelp.Run(() => {
                Thread.Sleep(200);
                BeginInvoke(() => {
                    if (!IsDisposed && !Disposing)
                    {
                        MaximumSize = new Size(int.MaxValue, int.MaxValue);
                        _maxSizeSet = false;
                    }
                });
            });
        }
    }

    void CursorTimer_Tick(object sender, EventArgs e)
    {
        if (IsCursorPosDifferent(_lastCursorPosition))
        {
            _lastCursorPosition = MousePosition;
            _lastCursorChanged = Environment.TickCount;
        }
        else if ((Environment.TickCount - _lastCursorChanged > _cursorAutohide) &&
            ClientRectangle.Contains(PointToClient(MousePosition)) &&
            ActiveForm == this && !ContextMenu.IsVisible && !IsMouseInOsc())

            HideCursor();
    }

    void ProgressTimer_Tick(object sender, EventArgs e) => UpdateProgressBar();

    void UpdateProgressBar()
    {
        if (Player.TaskbarProgress && _taskbar != null)
            _taskbar.SetValue(Player.GetPropertyDouble("time-pos", false), Player.Duration.TotalSeconds);
    }

    void PropChangeOnTop(bool value) => BeginInvoke(() => TopMost = value);
    
    void PropChangeAid(string value) => Player.AID = value;

    void PropChangeSid(string value) => Player.SID = value;

    void PropChangeVid(string value) => Player.VID = value;

    void PropChangeTitle(string value) { Title = value; SetTitle(); }
    
    void PropChangeEdition(int value) => Player.Edition = value;
    
    void PropChangeWindowMaximized()
    {
        if (!WasShown)
            return;

        BeginInvoke(() =>
        {
            Player.WindowMaximized = Player.GetPropertyBool("window-maximized");

            if (Player.WindowMaximized && WindowState != FormWindowState.Maximized)
                WindowState = FormWindowState.Maximized;
            else if (!Player.WindowMaximized && WindowState == FormWindowState.Maximized)
                WindowState = FormWindowState.Normal;
        });
    }

    void PropChangeWindowMinimized()
    {
        if (!WasShown)
            return;

        BeginInvoke(() =>
        {
            Player.WindowMinimized = Player.GetPropertyBool("window-minimized");

            if (Player.WindowMinimized && WindowState != FormWindowState.Minimized)
                WindowState = FormWindowState.Minimized;
            else if (!Player.WindowMinimized && WindowState == FormWindowState.Minimized)
                WindowState = FormWindowState.Normal;
        });
    }

    void PropChangeCursorAutohide()
    {
        string strValue = Player.GetPropertyString("cursor-autohide");

        if (strValue == "no")
            _cursorAutohide = 0;
        else if (strValue == "always")
            _cursorAutohide = -1;
        else if (int.TryParse(strValue, out var intValue))
            _cursorAutohide = intValue;
    }

    void PropChangeBorder(bool enabled) {
        Player.Border = enabled;

        BeginInvoke(() => {
            if (!IsFullscreen)
            {
                if (Player.Border && FormBorderStyle == FormBorderStyle.None)
                    FormBorderStyle = FormBorderStyle.Sizable;

                if (!Player.Border && FormBorderStyle == FormBorderStyle.Sizable)
                    FormBorderStyle = FormBorderStyle.None;
            }
        });
    }

    void PropChangeTitleBar(bool enabled)
    {
        if (enabled == Player.TitleBar)
            return;

        Player.TitleBar = enabled;

        BeginInvoke(() => {
            SetSize(ClientSize.Width, ClientSize.Height, Screen.FromControl(this), false);
            Height += 1;
            Height -= 1;
        });
    }

    void Player_Pause()
    {
        if (_taskbar != null && Player.TaskbarProgress)
            _taskbar.SetState(Player.Paused ? TaskbarStates.Paused : TaskbarStates.Normal);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        _lastCycleFullscreen = Environment.TickCount;
        SetFormPosAndSize(false, true, true);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        KDiag("FORM-LOSTFOCUS");
        base.OnLostFocus(e);
        ShowCursor();

        // 窗口失焦时清理交互状态，防止下一次点击仍停留在拖动模式（任务书 §10.5）
        if (_interaction != MouseInteraction.None)
            CancelInteraction();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);

        if (WindowState == FormWindowState.Maximized)
            Player.SetPropertyBool("window-maximized", true);

        WpfApplication.Init();
        Theme.UpdateWpfColors();
        MessageBoxEx.MessageForeground = Theme.Current?.GetBrush("heading");
        MessageBoxEx.MessageBackground = Theme.Current?.GetBrush("background");
        MessageBoxEx.ButtonBackground  = Theme.Current?.GetBrush("highlight");
        InitAndBuildContextMenu();
        Cursor.Position = new Point(Cursor.Position.X + 1, Cursor.Position.Y);
        GlobalHotkey.RegisterGlobalHotkeys(Handle);
        StrongReferenceMessenger.Default.Send(new MainWindowIsLoadedMessage());
        WasShown = true;
        PlayerUpdates.Check(false);
        StartDiagFocusWatcher();

        // [V0.5.3-R1] 启动默认打开播放列表：无论直接启动还是带文件启动，
        // 窗口显示后自动执行与 F6 相同的打开路径（右扩/自动最大化语义
        // 与手动打开一致），不显示 OSD 提示；空间不足时 OpenPlaylist
        // 静默早退（保持关闭）。
        if (!_playlistOpen && !IsDisposed && !Disposing)
        {
            KDiag("AUTOOPEN-STARTUP enter");
            OpenPlaylist(announce: false);
            KDiag("AUTOOPEN-STARTUP exit open=" + _playlistOpen);
        }
    }

    void ContextMenu_Closed(object sender, System.Windows.RoutedEventArgs e) => MenuAutoResetEvent.Set();

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        SaveWindowProperties();
        
        if (FormBorderStyle != FormBorderStyle.None)
        {
            if (WindowState == FormWindowState.Maximized)
                _wasMaximized = true;
            else if (WindowState == FormWindowState.Normal)
                _wasMaximized = false;
        }

        if (WasShown && _playlistOpen)
            ApplyPlaylistLayout();
        else if (_videoHost != null)
            ApplyVideoViewport();

        if (WasShown)
        {
            if (WindowState == FormWindowState.Minimized)
                Player.SetPropertyBool("window-minimized", true);
            else if (WindowState == FormWindowState.Normal)
            {
                Player.SetPropertyBool("window-maximized", false);
                Player.SetPropertyBool("window-minimized", false);
            }
            else if (WindowState == FormWindowState.Maximized)
                Player.SetPropertyBool("window-maximized", true);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel) return;
        Hide();
        PlaybackOptions.Stop();
        MultiAudio.Stop(closing: true);

        _videoSizeTimer?.Stop();
        _videoSizeTimer?.Dispose();
        _subclassTimer?.Stop();
        _subclassTimer?.Dispose();
        _selectionOverlay?.Dispose();
        _playlist?.Dispose();

        // V0.5.2-R1 R7.4：退出时释放交互与反馈通道状态
        CancelInteraction();
        _fbStopping = true;

        if (Player.IsQuitNeeded)
            Player.CommandV("quit");

        if (!Player.ShutdownAutoResetEvent.WaitOne(10000))
            Msg.ShowError(_("Shutdown thread failed to complete within 10 seconds."));

        Player.Destroy();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        _mouseDownLocation = PointToScreen(e.Location);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        // 框选/平移交互期间不触发窗口拖动（任务书 §10.4/§10.5）
        if (_interaction != MouseInteraction.None)
            return;

        if (IsCursorPosDifferent(_mouseDownLocation) &&
            WindowState == FormWindowState.Normal &&
            e.Button == MouseButtons.Left && !IsMouseInOsc() &&
            Player.GetPropertyBool("window-dragging"))
        {
            var HTCAPTION = new IntPtr(2);
            var WM_NCLBUTTONDOWN = 0xA1;
            ReleaseCapture();
            PostMessage(Handle, WM_NCLBUTTONDOWN, HTCAPTION, IntPtr.Zero);
        }
    }

    protected override void OnMove(EventArgs e)
    {
        base.OnMove(e);
        SaveWindowProperties();
    }

    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);

        if (e.Data!.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.Text))
            e.Effect = DragDropEffects.Copy;
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);

        bool append = ModifierKeys == Keys.Shift;

        if (e.Data!.GetDataPresent(DataFormats.FileDrop))
            Player.LoadFiles(e.Data.GetData(DataFormats.FileDrop) as string[], true, append);
        else if (e.Data.GetDataPresent(DataFormats.Text))
            Player.LoadFiles(new[] { e.Data.GetData(DataFormats.Text)!.ToString()! }, true, append);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // prevent annoying beep using alt key
        if (ModifierKeys == Keys.Alt)
            e.SuppressKeyPress = true;

        base.OnKeyDown(e);
    }

    // [DIAG-R2/P1] 观察 WinForms 按键预处理链（仅诊断，base 行为不变）
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        KDiag($"FORM-ProcessCmdKey msg=0x{msg.Msg:X4} key={keyData}");
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        KDiag($"FORM-ProcessDialogKey key={keyData}");
        return base.ProcessDialogKey(keyData);
    }

    // [DIAG-R2/P1] 窗体级焦点事件诊断
    protected override void OnGotFocus(EventArgs e)
    {
        KDiag("FORM-GOTFOCUS");
        base.OnGotFocus(e);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        KDiag("FORM-DEACTIVATE");
        base.OnDeactivate(e);
        ApplyCaption(false);
    }

    void ShowCursor()
    {
        if (!_isCursorVisible && _cursorAutohide != -1)
        {
            Cursor.Show();
            _isCursorVisible = true;
        }
    }

    void HideCursor()
    {
        if (_isCursorVisible && _cursorAutohide != 0)
        {
            Cursor.Hide();
            _isCursorVisible = false;
        }
    }

    bool IsCursorPosDifferent(Point screenPos)
    {
        float len = 5 * (GetDpi(Handle) / 96f);
        return Math.Abs(screenPos.X - MousePosition.X) > len || Math.Abs(screenPos.Y - MousePosition.Y) > len;
    }

    // ------------------------------------------------------------------
    // 画面交互层实现
    // ------------------------------------------------------------------

    /// <summary>对 mpv 视频子窗口安装窗口过程子类（幂等，句柄失效时自动重装）。</summary>
    void EnsureMpvSubclass()
    {
        if (MpvWindowHandle == IntPtr.Zero)
            return;

        if (_subclassed)
        {
            // 句柄可能被 mpv 重建（全屏/vo 重初始化），校验后必要时重装
            IntPtr current = GetWindowLongPtr(MpvWindowHandle, GWLP_WNDPROC);

            if (current == _mpvSubclassPtr)
                return;

            _subclassed = false;
        }

        _mpvWndProcSubclass ??= MpvSubWndProc;

        // 注意：SetWindowLongPtr 返回旧值，新指针需自行保存
        _mpvSubclassPtr = Marshal.GetFunctionPointerForDelegate(_mpvWndProcSubclass);
        _mpvOrigWndProc = GetWindowLongPtr(MpvWindowHandle, GWLP_WNDPROC);

        // 当前槽位已是我们的子类化过程则无需重装
        if (_mpvOrigWndProc == _mpvSubclassPtr)
            return;

        SetWindowLongPtr(MpvWindowHandle, GWLP_WNDPROC, _mpvSubclassPtr);
        _subclassed = true;

        // [DIAG3] 安装日志
        try
        {
            WriteDiagnostic(
                $"{DateTime.Now:HH:mm:ss.fff} INSTALL hwnd=0x{MpvWindowHandle.ToInt64():X} orig=0x{_mpvOrigWndProc.ToInt64():X}{Environment.NewLine}");
        }
        catch { }
    }

    IntPtr _mpvSubclassPtr;

    const int GWLP_WNDPROC = -4;

    [DllImport("user32")]
    static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);

    [DllImport("user32")]
    static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

    [DllImport("user32")]
    static extern IntPtr CallWindowProc(IntPtr procedure, IntPtr hWnd, uint msg,
        IntPtr wParam, IntPtr lParam);

    [DllImport("user32")]
    static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32")]
    static extern IntPtr SetCapture(IntPtr hWnd);

    [DllImport("user32")]
    static extern IntPtr GetCapture();

    [DllImport("user32")]
    static extern bool ReleaseCapture();

    [DllImport("user32")]
    static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32")]
    static extern short GetKeyState(int vKey);

    IntPtr MpvSubWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        // [DIAG-R2/P1] 子类化侧键盘/焦点消息诊断（VP_DIAG 门控；原 DIAG3/DIAG7
        // 全量日志过大，改为仅记录按键与焦点消息）
        try
        {
            if (msg == 0x0100 || msg == 0x0101 || msg == 0x0104 || msg == 0x0105 ||
                msg == 0x0007 || msg == 0x0008)
            {
                KDiag($"MPV-SUB msg=0x{msg:X4} wParam=0x{wParam.ToInt64():X} " +
                      $"lParam=0x{lParam.ToInt64():X8} " +
                      $"shift={(GetKeyState(0x10) & 0x8000) != 0} " +
                      $"ctrl={(GetKeyState(0x11) & 0x8000) != 0} " +
                      $"alt={(GetKeyState(0x12) & 0x8000) != 0} " +
                      $"focus=0x{GetFocus().ToInt64():X}");
            }
        }
        catch { }

        const uint WM_LBUTTONDOWN = 0x0201;
        const uint WM_LBUTTONUP = 0x0202;
        const uint WM_MOUSEMOVE = 0x0200;
        const uint WM_CAPTURECHANGED = 0x0215;
        const uint WM_KILLFOCUS = 0x0008;
        const uint WM_KEYDOWN = 0x0100;

        switch (msg)
        {
            case WM_LBUTTONDOWN:
                {
                    // GetAsyncKeyState（全局物理状态）：GetKeyState 的线程局部
                    // 状态对 mpv 线程处理中的 Alt 组合键不可靠
                    bool ctrl = (GetAsyncKeyState(0x11) & 0x8000) != 0;
                    bool alt = (GetAsyncKeyState(0x12) & 0x8000) != 0;
                    Point pos = ClientFromLParam(lParam);

                    DragDiag($"DOWN pos={pos} ctrl={ctrl} alt={alt} hasVideo={HasVideo()}");

                    if (ctrl && HasVideo())
                    {
                        BeginDrag(MouseInteraction.RubberBand, pos);
                        return new IntPtr(1);
                    }

                    if (alt && HasVideo())
                    {
                        BeginDrag(MouseInteraction.PanDrag, pos);
                        return new IntPtr(1);
                    }

                    break;
                }

            case WM_MOUSEMOVE:
                {
                    // 拖动期间吞没移动消息（mpv/OSC 不参与），
                    // 实际更新由 UI 线程轮询完成（见 DragPollTick）
                    if (_interaction != MouseInteraction.None)
                        return new IntPtr(1);

                    break;
                }

            case WM_LBUTTONUP:
                {
                    if (_interaction != MouseInteraction.None)
                    {
                        Point pos = ClientFromLParam(lParam);
                        EndDrag(pos);
                        return new IntPtr(1);
                    }

                    break;
                }

            case WM_CAPTURECHANGED:
                // 捕获被外部夺走（Alt+Tab、系统菜单等）：清理交互状态，防止卡死
                try
                {
                    WriteDiagnostic(
                        $"{DateTime.Now:HH:mm:ss.fff} CAPTURECHANGED state={_interaction} newCap=0x{((long)lParam.ToInt64()):X}{Environment.NewLine}");
                }
                catch { }

                if (_interaction != MouseInteraction.None)
                    CancelInteraction();
                break;

            case WM_KILLFOCUS:
                if (_interaction != MouseInteraction.None)
                    CancelInteraction();
                break;

            case WM_KEYDOWN:
                // Esc 取消正在进行的框选（任务书 §10.2）
                if ((int)(long)wParam == (int)Keys.Escape &&
                    _interaction == MouseInteraction.RubberBand)
                {
                    CancelInteraction();
                    return new IntPtr(1);
                }
                break;
        }

        return CallWindowProc(_mpvOrigWndProc, hWnd, msg, wParam, lParam);
    }

    void LogDrag(string text)
    {
        try
        {
            WriteDiagnostic(
                $"{DateTime.Now:HH:mm:ss.fff} {text}{Environment.NewLine}");
        }
        catch { }
    }

    Point ClientFromLParam(IntPtr lParam) =>
        new((short)(lParam.ToInt64() & 0xFFFF), (short)(lParam.ToInt64() >> 16));

    bool HasVideo() => Player.PlaylistPos != -1 && Player.VideoSize != Size.Empty;

    SelectionOverlay EnsureOverlay() => _selectionOverlay ??= new SelectionOverlay(Handle);

    // ------------------------------------------------------------------
    // 拖动交互：UI 线程 30ms 轮询（不依赖 Win32 鼠标捕获——
    // 捕获会被窗体侧窗口过程竞争夺走，轮询方案更稳定）
    // ------------------------------------------------------------------

    System.Windows.Forms.Timer? _dragPollTimer;
    int _panDispatchInFlight;

    void BeginDrag(MouseInteraction interaction, Point pos)
    {
        DragDiag($"BEGIN {interaction} pos={pos}");
        _interaction = interaction;
        _interactionStart = pos;

        if (interaction == MouseInteraction.PanDrag)
        {
            _panBaseX = Player.GetPropertyDouble("video-pan-x");
            _panBaseY = Player.GetPropertyDouble("video-pan-y");
        }

        if (_dragPollTimer == null)
        {
            _dragPollTimer = new System.Windows.Forms.Timer();
            _dragPollTimer.Interval = 30;
            _dragPollTimer.Tick += DragPollTick;
        }

        _dragPollTimer.Start();
        LogDrag($"BEGIN {interaction} pos=({pos.X},{pos.Y})");
    }

    void DragPollTick(object sender, EventArgs e)
    {
        if (_interaction == MouseInteraction.None)
        {
            _dragPollTimer?.Stop();
            return;
        }

        // VK_LBUTTON 释放检测
        bool leftDown = (GetAsyncKeyState(0x01) & 0x8000) != 0;
        Point pos = PointToClient(Cursor.Position);

        if (!leftDown)
        {
            EndDrag(pos);
            return;
        }

        switch (_interaction)
        {
            case MouseInteraction.RubberBand:
                // 实时蓝色选择矩形（osd overlay 通道，V0.5.2-R1 R7.4）
                EnqueueFeedback("{\"t\":\"rect\",\"x0\":" + _interactionStart.X +
                    ",\"y0\":" + _interactionStart.Y +
                    ",\"x1\":" + pos.X + ",\"y1\":" + pos.Y +
                    ",\"cw\":" + ClientSize.Width + ",\"ch\":" + ClientSize.Height + "}");
                break;

            case MouseInteraction.PanDrag:
                {
                    int dx = pos.X - _interactionStart.X;
                    int dy = pos.Y - _interactionStart.Y;

                    if (dx == 0 && dy == 0)
                        break;

                    // UI 线程不在 Tick 内同步等待 mpv（mpv 核心可能反向等待
                    // 窗体窗口过程 → 互等死锁）；异步派发，绝对值设置可安全合并
                    if (Interlocked.CompareExchange(ref _panDispatchInFlight, 1, 0) == 0)
                    {
                        double baseX = _panBaseX;
                        double baseY = _panBaseY;
                        int w = ClientSize.Width;
                        int h = ClientSize.Height;

                        TaskHelp.Run(() =>
                        {
                            try
                            {
                                Player.VideoView.PanByPixels(baseX, baseY, dx, dy, w, h);
                            }
                            finally
                            {
                                Interlocked.Exchange(ref _panDispatchInFlight, 0);
                            }
                        });
                    }

                    // 可视范围反馈（工作线程计算几何，避免 UI 线程同步读属性）
                    EnqueueFeedback("{\"t\":\"panreq\",\"dx\":" + dx + ",\"dy\":" + dy +
                        ",\"cw\":" + ClientSize.Width + ",\"ch\":" + ClientSize.Height + "}");

                    break;
                }
        }
    }

    void EndDrag(Point pos)
    {
        LogDrag($"END {_interaction} pos=({pos.X},{pos.Y})");
        DragDiag($"END {pos} state={_interaction}");

        if (_interaction == MouseInteraction.RubberBand)
            FinishRubberBand(pos);
        else
        {
            _interaction = MouseInteraction.None;
            _dragPollTimer?.Stop();
            EnqueueFeedback(FbClear);   // 拖移反馈随手势结束清理
        }
    }

    void FinishRubberBand(Point end)
    {
        _interaction = MouseInteraction.None;
        _dragPollTimer?.Stop();
        EnqueueFeedback(FbClear);

        int sx = _interactionStart.X, sy = _interactionStart.Y;
        int ex = end.X, ey = end.Y;
        int w = ClientSize.Width;
        int h = ClientSize.Height;

        // V0.5.2-R1 R7.2：反向手势（右下→左上，两轴符号差均为负）→ 复位
        // （zoom/拉伸/偏移归默认，保留手动旋转与播放进度）。
        // 以原始起终点判定方向后再归一化矩形（不得先归一化丢失方向）。
        bool reverse = (ex - sx) < 0 && (ey - sy) < 0 &&
            Math.Abs(ex - sx) >= 24 && Math.Abs(ey - sy) >= 24;

        DragDiag($"FINISH s=({sx},{sy}) e=({ex},{ey}) w={w} h={h} reverse={reverse} win=({Left},{Top},{Width},{Height})");

        if (reverse)
        {
            TaskHelp.Run(() => Player.VideoView.Reset());
            return;
        }

        // 异步执行（含 OSD 提示），避免 UI 线程同步等待 mpv
        TaskHelp.Run(() =>
        {
            try
            {
                var result = Player.VideoView.ZoomToSelection(sx, sy, ex, ey, w, h);
                DragDiag($"ZOOM result valid={result.Valid} zoom={result.Zoom} reason={result.Reason}");

                if (!result.Valid)
                    Player.VideoView.ShowOsd("框选放大：" + result.Reason);
            }
            catch (Exception ex)
            {
                DragDiag("ZOOM EX " + ex);
            }
        });
    }

    // [DIAG-R7] 交互诊断：仅环境变量 VP_DIAG 置位时落盘（产品高频路径默认无日志）
    internal static readonly bool DiagEnabled =
        Environment.GetEnvironmentVariable("VP_DIAG") == "1";

    internal static void DragDiag(string text)
    {
        if (!DiagEnabled)
            return;

        try
        {
            WriteDiagnostic(
                $"{DateTime.Now:HH:mm:ss.fff} {text}{Environment.NewLine}");
        }
        catch { }
    }

    // [DIAG-R2/P1] F6 键盘失效调查：焦点与消息流诊断（VP_DIAG=1 时落盘）
    internal static string DiagPath => System.IO.Path.Combine(AppContext.BaseDirectory, "EddieFlashPlayer-debug.log");

    static void WriteDiagnostic(string line)
    {
        if (DiagEnabled)
            System.IO.File.AppendAllText(DiagPath, line);
    }

    internal static void KDiag(string text)
    {
        if (!DiagEnabled)
            return;

        try
        {
            WriteDiagnostic(
                $"{DateTime.Now:HH:mm:ss.fff} {text}{Environment.NewLine}");
        }
        catch { }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetFocus();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder buffer, int maxCount);

    // [DIAG-R2/P1] 焦点变化监视器：100ms 采样，仅在焦点变化时落盘
    System.Windows.Forms.Timer? _diagFocusTimer;
    IntPtr _diagLastFocus;

    void StartDiagFocusWatcher()
    {
        if (!DiagEnabled || _diagFocusTimer != null)
            return;

        _diagLastFocus = GetFocus();
        _diagFocusTimer = new System.Windows.Forms.Timer { Interval = 100 };
        _diagFocusTimer.Tick += (s, e) =>
        {
            IntPtr focus = GetFocus();

            if (focus != _diagLastFocus)
            {
                KDiag($"FOCUS-WATCHER changed {_diagLastFocus} → {focus} " +
                      $"({DescribeFocus(focus)}) activeControl={ActiveControl?.GetType().Name ?? "null"}");
                _diagLastFocus = focus;
            }
        };
        _diagFocusTimer.Start();
    }

    /// <summary>记录当前焦点窗口的身份（FORM/MPV/播放列表子控件/其他）。</summary>
    internal void FocusDiag(string label)
    {
        if (!DiagEnabled)
            return;

        IntPtr focus = GetFocus();
        string who = DescribeFocus(focus);

        KDiag($"FOCUS {label} hwnd=0x{focus.ToInt64():X} who={who} " +
              $"form=0x{Handle.ToInt64():X} mpv=0x{MpvWindowHandle.ToInt64():X} " +
              $"activeControl={ActiveControl?.GetType().Name ?? "null"}");
    }

    private string DescribeFocus(IntPtr focus)
    {
        if (focus == IntPtr.Zero)
            return "NULL";

        if (focus == Handle)
            return "FORM";

        if (focus == MpvWindowHandle)
            return "MPV";

        var sb = new System.Text.StringBuilder(64);
        GetClassName(focus, sb, 64);
        return sb.ToString();
    }

    // ------------------------------------------------------------------
    // [V0.5.2-R2/P1] 播放列表键盘路由层（IMessageFilter）
    //
    // 根因（实机诊断证实，见 logs/v052-r2/focus-diag.txt）：
    // F6 打开播放列表后焦点仍在主窗体，但 WinForms
    // ContainerControl.ProcessDialogKey 对无修饰方向键执行
    // ProcessArrowKey → SelectNextControl，把焦点移入子控件
    // （ListView）；重新激活时 OnFrameWindowActivate 在
    // ActiveControl==null 时同样 SelectNextControl。子控件持有
    // 焦点后，按键消息直接派发至该控件，不再经过主窗体 WndProc
    // 转发层（SendMessage → mpv 窗口），mpv 快捷键全部失效
    // （连 F6 也被列表吞掉，面板无法再关闭）。
    //
    // 修复：播放列表打开期间，播放器窗口范围（主窗体及其子窗口）
    // 内的键盘消息统一路由至既有输入链（与原 WndProc 转发层同
    // 语义），不受焦点位于哪个内部控件影响；文本编辑控件持有焦
    // 点时文字编辑按键让与编辑控件，F6/F8（播放列表开关）例外。
    // 不引入第二套键位映射；消息在路由层消费，单次按键只执行
    // 一次命令。播放列表关闭时路由层停用，原有链路不变。
    // ------------------------------------------------------------------

    [DllImport("user32.dll")]
    private static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);

    bool IMessageFilter.PreFilterMessage(ref Message m)
    {
        if (!_playlistOpen || IsDisposed)
            return false;

        const int WM_KEYDOWN = 0x0100;
        const int WM_KEYUP = 0x0101;
        const int WM_SYSKEYDOWN = 0x0104;
        const int WM_SYSKEYUP = 0x0105;

        int msg = m.Msg;

        if (msg != WM_KEYDOWN && msg != WM_KEYUP &&
            msg != WM_SYSKEYDOWN && msg != WM_SYSKEYUP)
            return false;

        // 仅处理播放器窗口范围（主窗体及其子窗口）内的键盘消息；
        // 同线程其他顶层窗口（WPF 配置/输入窗口、菜单等弹出窗）放行
        IntPtr target = m.HWnd;

        if (target != Handle && !IsChild(Handle, target))
            return false;

        // mpv 窗口句柄可能已被重建（vo 重初始化），必要时重新查找
        if (MpvWindowHandle == IntPtr.Zero || !IsWindow(MpvWindowHandle))
        {
            MpvWindowHandle = FindVideoWindow();

            if (MpvWindowHandle == IntPtr.Zero)
                return false;
        }

        Keys key = (Keys)(m.WParam.ToInt64() & 0xFFFF);
        bool keyDown = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;

        // [V0.5.2-R2/P1] 中文输入法（IMM/TSF）激活时被输入法接管的按键以
        // VK_PROCESSKEY(0xE5) 到达（kbverify 实证：搜索框聚焦时字母/F6/Esc
        // 均变 ProcessKey）。mpv 无法映射 ProcessKey，须按 lParam 扫描码
        // 还原真实 VK 后再转发（lParam 的扫描码/扩展位保持不变）。
        int translatedKey = 0;

        if (key == Keys.ProcessKey)
            translatedKey = TranslateProcessKeyLParam(m.LParam);

        // 文本编辑状态（搜索框持有焦点）：文字编辑按键让与编辑控件；
        // F6/F8（播放列表开关）必须始终到达播放器；Esc 交还焦点退出编辑
        if (IsTextEditingFocused())
        {
            Keys effectiveKey = key == Keys.ProcessKey && translatedKey != 0
                ? (Keys)translatedKey : key;

            if (keyDown && (effectiveKey == Keys.F6 || effectiveKey == Keys.F8))
            {
                KDiag($"KEY-ROUTER 编辑态 F6/F8 → mpv key={effectiveKey}" +
                      (key == Keys.ProcessKey ? "（ProcessKey 还原）" : ""));
                SendMessageTranslated(m, translatedKey);
                return true;
            }

            if (keyDown && effectiveKey == Keys.Escape)
            {
                // 编辑态 Esc：交还焦点退出编辑（ProcessKey 时搜索框自身
                // 的 Esc 处理收不到真实键码，须由路由层完成）
                KDiag($"KEY-ROUTER 编辑态 Esc → 交还焦点退出编辑" +
                      (key == Keys.ProcessKey ? "（ProcessKey 还原）" : ""));
                ReturnFocusToForm();
                return true;
            }

            // ProcessKey 且非 F6/F8/Esc：让与编辑控件（文字输入/IME 组合）
            if (key == Keys.ProcessKey)
            {
                KDiag($"KEY-ROUTER 编辑态 ProcessKey 放行 lParam=0x{m.LParam.ToInt64():X8} " +
                      $"translated=0x{translatedKey:X}");
            }

            return false;
        }

        // Esc 特例：与原 WndProc 转发层语义一致
        // （上下文菜单打开 → 关闭；框选拖动中 → 取消；否则转发 mpv 退出）
        if (keyDown && key == Keys.Escape)
        {
            if (_contextMenuIsReady && ContextMenu.IsOpen)
            {
                ContextMenu.IsOpen = false;
                return true;
            }

            if (_interaction == MouseInteraction.RubberBand)
            {
                CancelInteraction();
                return true;
            }
        }

        // 非编辑态 ProcessKey：还原真实 VK 后转发；无法还原则放行
        if (key == Keys.ProcessKey)
        {
            if (translatedKey == 0)
                return false;

            KDiag($"KEY-ROUTER ProcessKey → 还原 key=0x{translatedKey:X} 转发");
            SendMessageTranslated(m, translatedKey);
            return true;
        }

        // 统一路由：与原 WndProc 转发层同语义（SendMessage 至 mpv 窗口）
        KDiag($"KEY-ROUTER → mpv msg=0x{msg:X4} key={key}");
        SendMessage(MpvWindowHandle, msg, m.WParam, m.LParam);
        return true;
    }

    /// <summary>ProcessKey 消息的 lParam 扫描码 → 真实 VK（MapVirtualKeyEx）。</summary>
    private static int TranslateProcessKeyLParam(IntPtr lParam)
    {
        try
        {
            int scan = (int)((lParam.ToInt64() >> 16) & 0xFF);

            if (scan == 0)
                return 0;

            IntPtr layout = GetKeyboardLayout(0);
            int vk = (int)MapVirtualKeyEx((uint)scan, 3 /*MAPVK_VSC_TO_VK_EX*/, layout);

            return vk;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>按还原后的 VK 转发键盘消息（lParam 保持原样，扫描码/扩展位不变）。</summary>
    private void SendMessageTranslated(Message m, int translatedKey)
    {
        if (translatedKey == 0)
            SendMessage(MpvWindowHandle, m.Msg, m.WParam, m.LParam);
        else
            SendMessage(MpvWindowHandle, m.Msg, new IntPtr(translatedKey), m.LParam);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint idThread);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyEx(uint uCode, uint uMapType, IntPtr dwhkl);

    /// <summary>判断当前焦点是否位于文本编辑控件（搜索框）。</summary>
    bool IsTextEditingFocused()
    {
        IntPtr focus = GetFocus();

        if (focus == IntPtr.Zero || focus == Handle || focus == MpvWindowHandle)
            return false;

        Control? control = Control.FromChildHandle(focus);

        while (control != null)
        {
            if (control is TextBoxBase)
                return true;

            control = control.Parent;
        }

        return false;
    }

    /// <summary>
    /// 交还焦点至主窗体（面板可见时安全）：先清空 ActiveControl 链，
    /// 否则 WinForms 在主窗体收到焦点后会经 ActiveControl 把焦点弹回
    /// 面板子控件（kbverify 实证：编辑态 Esc 交还焦点被搜索框抢回）。
    /// </summary>
    internal void ReturnFocusToForm()
    {
        if (IsDisposed)
            return;

        KDiag("RETURN-FOCUS → FORM（清空 ActiveControl 后交还）");

        try { ActiveControl = null; } catch { }

        Focus();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        // [V0.5.2-R2/P1] 注销键盘路由层
        try { Application.RemoveMessageFilter(this); }
        catch { }

        base.OnFormClosed(e);
    }

    void CancelInteraction()
    {
        DragDiag($"CANCEL state={_interaction}");
        _interaction = MouseInteraction.None;
        _dragPollTimer?.Stop();
        EnqueueFeedback(FbClear);
    }

    /// <summary>窗口尺寸变化去抖：快速切换文件时合并连续的尺寸调整（任务书 §11.3）。</summary>
    System.Windows.Forms.Timer? _videoSizeTimer;

    void ScheduleVideoSizeUpdate()
    {
        if (_videoSizeTimer == null)
        {
            _videoSizeTimer = new System.Windows.Forms.Timer();
            _videoSizeTimer.Interval = 300;
            _videoSizeTimer.Tick += (sender, e) =>
            {
                _videoSizeTimer!.Stop();

                if (!IsDisposed && !Disposing)
                {
                    DragDiag($"videoSizeTick video={Player.VideoSize} window={Width}x{Height}@({Left},{Top})");
                    SetFormPosAndSize();
                    DragDiag($"videoSizeAfter window={Width}x{Height}@({Left},{Top})");

                    // [R7] 尺寸变化落定后后台预读稳定几何，预热回退缓存
                    // （覆盖"文件加载/旋转后紧接首次手势"场景；UI 线程不同步读 mpv）
                    int w = ClientSize.Width;
                    int h = ClientSize.Height;

                    TaskHelp.Run(() => Player.VideoView.BuildGeometryInput(w, h));
                }
            };
        }

        _videoSizeTimer.Stop();
        _videoSizeTimer.Start();
    }

    public static int GetDpi(IntPtr hwnd)
    {
        if (Environment.OSVersion.Version >= WindowsTen1607 && hwnd != IntPtr.Zero)
            return GetDpiForWindow(hwnd);
        else
            using (Graphics gx = Graphics.FromHwnd(hwnd))
                return GetDeviceCaps(gx.GetHdc(), 88 /*LOGPIXELSX*/);
    }

    [DllImport("DwmApi")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, int[] attrValue, int attrSize);
}
