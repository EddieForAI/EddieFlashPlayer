using System.Drawing;
using System.Windows.Forms;

using MpvNet.Help;

namespace MpvNet.Windows.WinForms;

/// <summary>
/// 右侧停靠播放列表（V0.5.2-R1 需求6，参考 PotPlayer 图 04）。
///
/// 产品行为（硬性要求）：
/// - 打开时主窗口向右扩展（左上角与高度不变），视频区位置/尺寸/比例/
///   缩放/旋转/进度不变；新增宽度位于原播放器右侧；
/// - 关闭时窗口恢复原始宽度与位置；
/// - 最大化/全屏时保持状态，视频在剩余有效视口内等比例完整适配；
/// - 列表列：序号 | 文件名 | 时长。序号显示层 1-based（底层队列索引
///   0-based）；序号列宽按实际项目总数位数动态计算，以真实字体/字号
///   实测最小安全宽度 + 小幅内边距；文件名列占满剩余空间（滚动条实际
///   出现时扣除其真实宽度）；时长列仅保留完整显示时间所需宽度；
///   当前项仅以前景色高亮（R4.3 起不加粗）；
/// - 底栏：添加/移出/上移/下移/更多，统一高度与垂直位置，文字居中，
///   不裁切、不溢出父控件（按父客户区与字体计算）；
/// - 焦点：搜索框仅用户点击后编辑；非编辑态播放快捷键继续生效
///   （点击列表/按钮后焦点交还主窗体）；不主动抢回前台焦点。
///
/// 数据源（R5）：显示名称经 PlaylistNames（filename 默认 / title）；
/// 不为填时长扫描媒体（时长未知留空）；序号/文件名优先于时长。
/// </summary>
public class PlaylistPanel : UserControl
{
    readonly MainForm _owner;

    readonly TextBox _searchBox;
    readonly ListView _list;
    readonly Panel _bottomBar;
    readonly ToolTip _itemTip = new();

    // [V0.5.2-R4.2] 提示已显示标志（条目内移动/离开时据此隐藏）
    bool _itemTipShown;

    // [V0.5.2-R4.2] 显式 ToolTip.Show() 不走 AutoPopDelay（实测悬停静止
    // 8s+ 仍可见）——一次性定时器实现 3s 自动消失
    readonly Timer _tipTimer;

    readonly List<Button> _bottomButtons = new();
    Button? _moreButton;
    ContextMenuStrip? _moreMenu;
    bool _moreMenuFocusWired;

    // 条目缓存：路径 → 标题（按需读取，避免重复同步 IPC）
    readonly Dictionary<string, string> _titleCache = new(StringComparer.Ordinal);

    // [V0.5.2-R4.2] 时长缓存：路径 → 时长（秒）。播放过的条目时长
    // 持续显示，列表重建/切换播放项后不再丢失（用户实机反馈）
    readonly Dictionary<string, double> _durationCache = new(StringComparer.Ordinal);

    // [V0.5.3 问题1] 视觉聚焦跟随：上一次高亮的队列位置，用于判定
    // 翻页方向（向前/向后）。-1 = 尚未定位过（首次最小滚动可见）
    int _lastHilitePos = -1;

    // [V0.5.3 问题2] 后台时长探测队列：单工作线程串行 MediaInfo/mpv
    // 探测，增量回填时长列。_durationCache 仅在 UI 线程读写
    // （工作线程结果经 BeginInvoke 提交）
    readonly object _durLock = new();
    readonly Queue<string> _durQueue = new();
    readonly HashSet<string> _durTouched = new(StringComparer.Ordinal);
    bool _durWorkerBusy;

    int _lastCount = -1;
    bool _refreshQueued;

    /// <summary>列表项 Tag：播放队列索引 + 路径（过滤后 Item.Index 不等于索引）。</summary>
    sealed record Entry(int Index, string Path);

    public PlaylistPanel(MainForm owner)
    {
        _owner = owner;

        BackColor = Color.FromArgb(32, 32, 36);
        Font = new Font("Microsoft YaHei", 9F);

        // [V0.5.2-R3] 左缘 5px 暴露为面板自身表面：ListView Dock=Fill 会
        // 覆盖整个客户区，导致面板左缘拖宽区（e.X<5）收不到 MouseDown；
        // Padding 让出 5px 后分隔线抓取带才可点击
        Padding = new Padding(5, 0, 0, 0);

        _searchBox = new TextBox
        {
            Dock = DockStyle.Top,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Microsoft YaHei", 9F),
            BackColor = Color.FromArgb(48, 48, 54),
            ForeColor = Color.FromArgb(225, 225, 228),
            Cursor = Cursors.IBeam,
        };

        // 搜索只过滤显示，不打乱队列
        _searchBox.TextChanged += (s, e) => ScheduleRefresh(force: true);

        // Esc 退出编辑并把焦点交还主窗体（播放键随即恢复生效）
        _searchBox.KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                _owner.Focus();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        };

        _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            OwnerDraw = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            BackColor = Color.FromArgb(24, 24, 27),
            ForeColor = Color.FromArgb(225, 225, 228),
            BorderStyle = BorderStyle.None,
            HideSelection = false,
        };

        // 仅重绘表头，列表项仍由系统处理选中状态与焦点。
        _list.DrawItem += (_, e) => e.DrawDefault = true;
        _list.DrawSubItem += (_, e) => e.DrawDefault = true;
        _list.DrawColumnHeader += (_, e) =>
        {
            using var brush = new SolidBrush(Color.FromArgb(40, 40, 43));
            e.Graphics.FillRectangle(brush, e.Bounds);
            if (e.Header == null) return;
            var alignment = e.Header.TextAlign == HorizontalAlignment.Right
                ? TextFormatFlags.Right : TextFormatFlags.Left;
            TextRenderer.DrawText(e.Graphics, e.Header.Text, _list.Font, e.Bounds,
                _list.ForeColor, alignment | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        };

        // [V0.5.2-R4.2] 光标显式设置：WinForms 子控件未设 Cursor 时继承
        // 父控件当前光标——面板左缘 5px 拖宽区把面板 Cursor 置为 SizeWE 后，
        // 整个列表区域跟着显示横向双箭头（用户实机反馈）。显式箭头修复。
        _list.Cursor = Cursors.Default;

        // [V0.5.2-R4.2] 文件名列字体改窄体（同宽度显示更多字符；
        // 用户实机反馈原 Microsoft YaHei 过宽）。实测（9pt/96dpi，
        // 典型长文件名样本）：Segoe UI 812.8px < Tahoma 831.0 <
        // Microsoft Sans Serif 855.2 < 原 Microsoft YaHei 886.2。
        // 列宽/行高/加粗测量均基于 _list.Font 动态计算，自动适配。
        _list.Font = new Font("Segoe UI", 9F);

        // [DIAG-R2/P1] 焦点事件诊断（须在 _list 创建之后）
        _searchBox.GotFocus += (s, e) => MainForm.KDiag("SEARCH-GOTFOCUS");
        _searchBox.LostFocus += (s, e) => MainForm.KDiag("SEARCH-LOSTFOCUS");
        _searchBox.KeyDown += (s, e) => MainForm.KDiag($"SEARCH-KEYDOWN key={e.KeyCode}");
        _list.GotFocus += (s, e) => MainForm.KDiag("LIST-GOTFOCUS");
        _list.LostFocus += (s, e) => MainForm.KDiag("LIST-LOSTFOCUS");
        GotFocus += (s, e) => MainForm.KDiag("PANEL-GOTFOCUS");
        LostFocus += (s, e) => MainForm.KDiag("PANEL-LOSTFOCUS");
        _list.KeyDown += (s, e) => MainForm.KDiag($"LIST-KEYDOWN key={e.KeyCode}");
        _list.SelectedIndexChanged += (s, e) => MainForm.KDiag("LIST-SELECTEDCHANGED");

        _list.DoubleClick += (s, e) => PlaySelected();

        // [V0.5.2-R4.2] 悬停提示：默认 AutoPopDelay 5s 且无主动隐藏，
        // 悬停后长时间不消失（用户实机反馈）。改为 3s 自动消失 +
        // 鼠标离开列表/离开条目时立即隐藏。
        _itemTip.AutoPopDelay = 3000;
        _itemTip.InitialDelay = 300;

        _tipTimer = new Timer { Interval = 3000 };
        _tipTimer.Tick += (s, e) =>
        {
            _tipTimer.Stop();
            _itemTip.Hide(_list);
            _itemTipShown = false;
        };

        // 长文件名末尾省略时悬停显示全名
        _list.MouseHover += (s, e) =>
        {
            Point location = _list.PointToClient(Cursor.Position);
            var info = _list.HitTest(location);

            MainForm.KDiag($"TIP-HOVER loc={location.X},{location.Y} " +
                           $"hitItem={(info.Item != null)} tag={info.Item?.Tag}");

            if (info.Item?.Tag is Entry entry)
            {
                _itemTip.Show(entry.Path, _list, location.X + 14, location.Y + 18);
                _itemTipShown = true;
                _tipTimer.Stop();
                _tipTimer.Start();
            }
        };

        // [V0.5.2-R4.2] 条目内移动离开条目、鼠标离开列表：立即隐藏提示
        _list.MouseMove += (s, e) =>
        {
            if (_itemTipShown && _list.HitTest(e.Location).Item == null)
            {
                _itemTip.Hide(_list);
                _itemTipShown = false;
                _tipTimer.Stop();
            }
        };

        _list.MouseLeave += (s, e) =>
        {
            _itemTip.Hide(_list);
            _itemTipShown = false;
            _tipTimer.Stop();
        };

        // 点击列表后焦点交还主窗体：非编辑态播放快捷键继续生效
        _list.Click += (s, e) =>
        {
            MainForm.KDiag("LIST-CLICK → owner.ReturnFocusToForm");
            _owner.BeginInvoke(() => _owner.ReturnFocusToForm());
        };

        // [V0.5.2-R2/P1] 双击诊断（D 状态验收用）
        _list.DoubleClick += (s, e) => MainForm.KDiag("LIST-DOUBLECLICK");

        _bottomBar = new Panel
        {
            Dock = DockStyle.Bottom,
            BackColor = Color.FromArgb(32, 32, 36),
            Cursor = Cursors.Default,
        };

        Controls.Add(_list);
        Controls.Add(_bottomBar);
        Controls.Add(_searchBox);

        Resize += (s, e) => LayoutBottomBar();
        _bottomBar.Resize += (s, e) => LayoutBottomBar();

        // 左缘 5px 为拖宽分隔区（调整宽度并记忆）
        MouseDown += (s, e) =>
        {
            if (e.Button == MouseButtons.Left && e.X < 5)
            {
                _dragging = true;
                _dragStartX = Cursor.Position.X;
                _dragStartWidth = Width;
                // [V0.5.2-R3] 捕获鼠标：保证 MouseUp 必达本控件，
                // 消除 _dragging 卡死后窗口移动期间误触发 AdjustPlaylistWidth
                Capture = true;
            }
        };

        MouseMove += (s, e) =>
        {
            if (_dragging)
            {
                // [V0.5.2-R3] 光标与控件宽度同为物理坐标，增量直接作用
                _owner.AdjustPlaylistWidth(
                    _dragStartWidth + (Cursor.Position.X - _dragStartX));
                return;
            }

            Cursor = e.X < 5 ? Cursors.SizeWE : Cursors.Default;
        };

        MouseUp += (s, e) =>
        {
            if (_dragging)
            {
                _dragging = false;
                Capture = false;
                _owner.CommitPlaylistWidth();
            }
        };
    }

    bool _dragging;
    int _dragStartX;
    int _dragStartWidth;

    // ------------------------------------------------------------------
    // 底栏按钮：统一高度/垂直位置/文字居中，按父客户区与字体计算
    // ------------------------------------------------------------------

    void LayoutBottomBar()
    {
        int height = FontHeight + 12;   // 统一高度（字体 + 内边距）

        _bottomBar.Height = height + 4;

        if (_bottomButtons.Count != 5)
            BuildButtons();

        int width = _bottomBar.ClientSize.Width;

        if (width <= 0)
            return;

        int slot = width / 5;

        for (int i = 0; i < 5; i++)
            _bottomButtons[i].SetBounds(i * slot + 2, 2, slot - 4, height);
    }

    void BuildButtons()
    {
        _bottomButtons.Add(MakeButton("添加", () => AddFiles(), returnFocus: true));
        _bottomButtons.Add(MakeButton("移出", () => RemoveSelected(), returnFocus: true));
        _bottomButtons.Add(MakeButton("上移", () => MoveSelected(-1), returnFocus: true));
        _bottomButtons.Add(MakeButton("下移", () => MoveSelected(+1), returnFocus: true));

        // 更多：菜单关闭时交还焦点（弹出期间按键属于菜单）
        _moreButton = MakeButton("更多", () => { }, returnFocus: false);
        _moreButton.Click += (s, e) => ShowMoreMenu(_moreButton!);

        _bottomButtons.Add(_moreButton);

        foreach (Button button in _bottomButtons)
            _bottomBar.Controls.Add(button);
    }

    Button MakeButton(string text, Action action, bool returnFocus)
    {
        var button = new Button
        {
            Text = text,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(48, 48, 54),
            ForeColor = Color.FromArgb(225, 225, 228),
            Font = new Font("Microsoft YaHei", 8.5F),
            TextAlign = ContentAlignment.MiddleCenter,
            Margin = new Padding(0),
            Cursor = Cursors.Default,
        };

        button.FlatAppearance.BorderColor = Color.FromArgb(65, 65, 70);
        button.Click += (s, e) =>
        {
            action();

            // [V0.5.2-R2/P1] 交互结束时一次性交还焦点至主窗体，
            // 播放快捷键随即恢复生效（不周期性抢焦点）
            if (returnFocus)
                _owner.BeginInvoke(() => _owner.ReturnFocusToForm());
        };

        return button;
    }

    void ShowMoreMenu(Button anchor)
    {
        _moreMenu ??= new ContextMenuStrip();

        // [V0.5.2-R2/P1] 菜单关闭后交还焦点至主窗体
        if (!_moreMenuFocusWired)
        {
            _moreMenu.Closed += (s, e) => _owner.BeginInvoke(() => _owner.ReturnFocusToForm());
            _moreMenuFocusWired = true;
        }

        _moreMenu.Items.Clear();

        var locate = new ToolStripMenuItem("定位当前播放项");
        locate.Click += (s, e) => LocateCurrent();

        var sort = new ToolStripMenuItem("按文件名排序");
        sort.Click += (s, e) => SortByName();

        var clear = new ToolStripMenuItem("清空播放列表");
        clear.Click += (s, e) =>
        {
            Player.Command("playlist-clear");
            ScheduleRefresh(force: true);
        };

        _moreMenu.Items.Add(locate);
        _moreMenu.Items.Add(sort);
        _moreMenu.Items.Add(clear);

        _moreMenu.Show(anchor, 0, anchor.Height);
    }

    // ------------------------------------------------------------------
    // 数据刷新：播放队列 → 列表（后台读取，UI 线程提交）
    // ------------------------------------------------------------------

    public void ScheduleRefresh(bool force = false)
    {
        if (_refreshQueued && !force)
            return;

        _refreshQueued = true;

        TaskHelp.Run(() =>
        {
            try
            {
                int count = Player.GetPropertyInt("playlist-count");
                int pos = Player.GetPropertyInt("playlist-pos");

                if (!force && count == _lastCount)
                {
                    // 仅位置变化：更新高亮 + 刷新时长列（新当前项时长
                    // 入缓存、已缓存条目保持显示）
                    BeginInvoke(() =>
                    {
                        HighlightCurrent(pos);
                        UpdateDurationColumn(pos);
                    });
                    return;
                }

                _lastCount = count;

                var entries = new List<(int Index, string Path, string Title)>();

                for (int i = 0; i < count; i++)
                {
                    string path = Player.GetPropertyString($"playlist/{i}/filename");

                    string title;

                    if (!_titleCache.TryGetValue(path, out title!))
                    {
                        title = Player.GetPropertyString($"playlist/{i}/title");
                        _titleCache[path] = title;
                    }

                    entries.Add((i, path, title));
                }

                BeginInvoke(() => Rebuild(entries, pos));
            }
            finally
            {
                _refreshQueued = false;
            }
        });
    }

    void Rebuild(List<(int Index, string Path, string Title)> entries, int pos)
    {
        MainForm.KDiag($"LIST-REBUILD count={entries.Count} pos={pos}");

        _list.BeginUpdate();

        try
        {
            _list.Items.Clear();
            _list.Columns.Clear();

            string filter = _searchBox.Text.Trim();

            // [V0.5.2-R2/P2] 序号列：显示层 1-based（底层队列索引保持 0-based）。
            // 列宽按当前播放列表实际项目总数的位数动态计算：
            //   1～9 项→1 位，10～99→2 位，100～999→3 位，1000～9999→4 位；
            //   以当前真实字体/字号实测最小安全宽度，左右仅保留必要的
            //   小幅内边距。禁止固定列宽、禁止 99999 测量串。
            //   （R4.3 起当前项不加粗，无需加粗取宽。）
            //   未设置 ImageList（无第一列图标占位）；列宽显式指定（无自动列宽
            //   策略干扰）；MeasureString 基于控件 DC（PerMonitorV2 下随控件
            //   实际 DPI），与 ColumnWidth 单位一致，无 DPI 重复缩放。
            int maxIndex = Math.Max(1, entries.Count);   // 最大 1-based 序号
            string maxText = maxIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);

            int indexWidth;
            int durationWidth;

            using (var graphics = _list.CreateGraphics())
            {
                Font baseFont = _list.Font;

                // [V0.5.2-R4.3] 当前项不再加粗，序号列宽按常规字体实测
                float textWidth = graphics.MeasureString(maxText, baseFont).Width;

                // 最小内边距（序号文字与列缘，含原生 ListView 少量内部留白）
                const int indexPadding = 8;
                indexWidth = (int)Math.Ceiling(textWidth) + indexPadding;

                // 表头：列宽足以容纳"序号"时用"序号"，否则用窄表头"#"
                float headerWidth = graphics.MeasureString("序号", baseFont).Width;
                string indexHeader = indexWidth >= (int)Math.Ceiling(headerWidth)
                    ? "序号"
                    : "#";

                _list.Columns.Add(indexHeader, indexWidth, HorizontalAlignment.Left);

                // 列序（产品规格）：序号 | 文件名 | 时长
                // 时长列：仅保留完整显示时间（最宽格式 HH:MM:SS）所需宽度 + 小幅内边距
                SizeF sample = graphics.MeasureString("00:00:00", baseFont);
                durationWidth = (int)Math.Ceiling(sample.Width) + 8;

                // 文件名列：占据全部剩余可用空间；垂直滚动条实际出现时
                // 扣除其真实宽度（SystemInformation），不预留无意义空白
                int remaining = _list.ClientSize.Width - indexWidth - durationWidth
                    - (NeedsScrollbar(entries.Count)
                        ? SystemInformation.VerticalScrollBarWidth
                        : 0)
                    - 2;

                int nameWidth = Math.Max(80, remaining);

                _list.Columns.Add("文件名", nameWidth,
                    HorizontalAlignment.Left);

                _list.Columns.Add("时长", durationWidth, HorizontalAlignment.Right);

                // [V0.5.2-R4.2] 字体/列宽诊断（VP_DIAG 门控）
                MainForm.KDiag($"LIST-FONT family={_list.Font.FontFamily.Name} " +
                               $"sizeInPoints={_list.Font.SizeInPoints} " +
                               $"indexWidth={indexWidth} nameWidth={nameWidth} " +
                               $"durationWidth={durationWidth}");
            }

            foreach ((int Index, string Path, string Title) entry in entries)
            {
                string display = PlaylistNames.Resolve(App.PlaylistDisplay,
                    entry.Path, entry.Title);

                if (filter.Length > 0 &&
                    display.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) < 0)
                    continue;

                // 显示层 1-based 序号（Tag 中保留 0-based 队列索引）
                var item = new ListViewItem(
                    (entry.Index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
                item.SubItems.Add(display);
                item.SubItems.Add(string.Empty);   // 时长列（索引 2）
                item.Tag = new Entry(entry.Index, entry.Path);

                _list.Items.Add(item);
            }

            // [V0.5.3 问题2] 全部条目入队后台时长探测（已缓存/已探测
            // 的跳过；增量回填，不阻塞 UI）
            EnqueueDurationProbes(entries.Select(e => e.Path));

            UpdateDurationColumn(pos);
        }
        finally
        {
            _list.EndUpdate();
        }

        // [V0.5.3 问题1] 重建后高亮 + 跟随滚动（当前项始终可见）
        HighlightCurrent(pos);
        LayoutBottomBar();
    }

    /// <summary>列表是否可能出现垂直滚动条（按行高估算可见行数）。</summary>
    bool NeedsScrollbar(int count)
    {
        if (count <= 0)
            return false;

        try
        {
            if (!_list.IsHandleCreated || _list.ClientSize.Height <= 0)
                return false;

            int rowHeight = _list.Font.Height + 4;   // 行高（文字 + 网格间距近似）

            if (rowHeight <= 0)
                return false;

            int visibleRows = Math.Max(1, _list.ClientSize.Height / rowHeight);

            return count > visibleRows;
        }
        catch
        {
            return false;
        }
    }

    void UpdateDurationColumn(int pos)
    {
        if (pos >= 0)
        {
            double duration = Player.GetPropertyDouble("duration", false);

            // [V0.5.2-R4.2] 当前项时长按路径缓存（播放过的条目时长
            // 持续显示；列表重建不清除）
            if (duration > 0)
            {
                string currentPath = Player.GetPropertyString("path");

                if (!string.IsNullOrEmpty(currentPath))
                    _durationCache[currentPath] = duration;
            }
        }

        // [V0.5.2-R4.2] 所有已缓存时长的条目都填充时长列
        // （旧实现只写当前项，播放过的条目时长在重建后消失）
        foreach (ListViewItem item in _list.Items)
        {
            if (item.Tag is Entry entry)
            {
                string text =
                    _durationCache.TryGetValue(entry.Path, out double d) && d > 0
                        ? Osd.FormatTime(d)
                        : string.Empty;

                item.SubItems[2].Text = text;

                if (text.Length > 0)
                    MainForm.KDiag($"LIST-DUR {entry.Index + 1}={text}");
            }
        }

        // [V0.5.3 问题2] 当前项未缓存时长时入队后台探测（优先）
        EnqueueDurationProbeCurrent();
    }

    // ------------------------------------------------------------------
    // [V0.5.3 问题2] 后台时长探测：增量回填时长列
    //
    // R4.2 设计"不为填时长扫描媒体"导致时长列大面积为空（仅播放过且
    // 刷新时刻 duration>0 的条目被缓存；FileLoaded 时刻 duration 常未
    // 就绪，且其后无刷新事件 → 当前项也为空）。V0.5.3 增加后台探测：
    // - 当前项优先 mpv duration（权威；含 1.2s 重试覆盖加载时序）；
    // - 其余条目 MediaInfo 探测（本地/UNC 均可；打开失败 = 未知）；
    // - 单工作线程串行；结果经 BeginInvoke 在 UI 线程缓存并回填。
    // ------------------------------------------------------------------

    /// <summary>当前项优先探测槽（不排队，工作线程每轮先取）。</summary>
    string? _durPriority;

    void EnqueueDurationProbes(IEnumerable<string> paths)
    {
        bool startWorker;

        lock (_durLock)
        {
            foreach (string path in paths)
            {
                if (string.IsNullOrEmpty(path) || path.Contains("://"))
                    continue;

                if (_durationCache.ContainsKey(path) || _durTouched.Contains(path))
                    continue;

                _durTouched.Add(path);
                _durQueue.Enqueue(path);
            }

            startWorker = !_durWorkerBusy;
            _durWorkerBusy = true;
        }

        if (startWorker)
            TaskHelp.Run(DurationWorkerLoop);
    }

    void EnqueueDurationProbeCurrent()
    {
        string path;

        try
        {
            path = Player.GetPropertyString("path");
        }
        catch
        {
            return;
        }

        if (string.IsNullOrEmpty(path) || path.Contains("://"))
            return;

        bool startWorker;

        lock (_durLock)
        {
            // 已缓存或已探测过（含失败）则不重复入队
            if (_durationCache.ContainsKey(path) || _durTouched.Contains(path))
                return;

            _durTouched.Add(path);

            if (_durPriority == null)
                _durPriority = path;

            startWorker = !_durWorkerBusy;
            _durWorkerBusy = true;
        }

        if (startWorker)
            TaskHelp.Run(DurationWorkerLoop);
    }

    void DurationWorkerLoop()
    {
        try
        {
            while (true)
            {
                string? path;

                lock (_durLock)
                {
                    if (_durPriority != null)
                    {
                        path = _durPriority;
                        _durPriority = null;
                    }
                    else if (_durQueue.Count > 0)
                    {
                        path = _durQueue.Dequeue();
                    }
                    else
                    {
                        _durWorkerBusy = false;

                        // 竞态保护：判空后生产者可能刚入队
                        if (_durQueue.Count == 0 && _durPriority == null)
                            return;

                        continue;
                    }
                }

                double duration = ProbeDuration(path);

                if (duration > 0)
                {
                    // 缓存写入与列回填均在 UI 线程（_durationCache
                    // 仅 UI 线程读写，避免与 UpdateDurationColumn 竞态）
                    BeginInvoke(() =>
                    {
                        if (IsDisposed || Disposing)
                            return;

                        _durationCache[path] = duration;
                        UpdateDurationCell(path, duration);
                    });
                }
            }
        }
        catch
        {
            lock (_durLock)
                _durWorkerBusy = false;
        }
    }

    double ProbeDuration(string path)
    {
        // 当前项：mpv duration 优先（最权威）；未就绪时 1.2s 后重试一次
        try
        {
            string current = Player.GetPropertyString("path");

            if (string.Equals(path, current, StringComparison.Ordinal))
            {
                double d = Player.GetPropertyDouble("duration", false);

                if (d > 0)
                    return d;

                System.Threading.Thread.Sleep(1200);

                d = Player.GetPropertyDouble("duration", false);

                if (d > 0)
                    return d;
            }
        }
        catch { }

        // 其余条目：MediaInfo 探测
        try
        {
            if (!File.Exists(path))
                return 0;

            using var mi = new MediaInfo(path);

            return DurationText.ParseSeconds(
                mi.GetGeneral("Duration"),
                mi.GetGeneral("Duration/String3"));
        }
        catch
        {
            return 0;
        }
    }

    void UpdateDurationCell(string path, double duration)
    {
        foreach (ListViewItem item in _list.Items)
        {
            if (item.Tag is Entry entry &&
                string.Equals(entry.Path, path, StringComparison.Ordinal))
            {
                string text = Osd.FormatTime(duration);

                item.SubItems[2].Text = text;

                MainForm.KDiag($"LIST-DUR {entry.Index + 1}={text} (probe)");
                break;
            }
        }
    }

    void HighlightCurrent(int pos)
    {
        if (!IsHandleCreated)
            return;

        int boldItems = 0;

        foreach (ListViewItem item in _list.Items)
        {
            bool current = item.Tag is Entry entry && entry.Index == pos;

            // [V0.5.2-R4.3] 当前项不再加粗（用户实机反馈：毫无意义的粗体）；
            // 当前项仅以前景色高亮指示。条目默认继承列表字体，
            // 不再逐项赋值 Font。
            if (item.Font.Bold)
                boldItems++;

            item.ForeColor = current
                ? Color.FromArgb(120, 190, 255)
                : Color.FromArgb(225, 225, 228);
        }

        // [V0.5.3 问题1] 高亮后执行跟随滚动：当前播放条目始终位于
        // 可见内容中（用户示例：可视 N 行，播放第 N+1 项时整表向下
        // 翻页；PageUp 往回找时反向翻页）
        EnsureCurrentVisible(pos);

        MainForm.KDiag($"LIST-HILITE pos={pos} boldItems={boldItems} " +
                       $"lastPos={_lastHilitePos}");

        _lastHilitePos = pos;
    }

    /// <summary>[V0.5.3 问题1] 跟随滚动：保证队列位置 pos 对应的列表行
    /// 可见。翻页语义（用户任务书）：
    /// - 向前（pos 增大）越出可见窗 → 当前项置顶（整表向下翻页）；
    /// - 向后（pos 减小）越出可见窗 → 当前项置底（整表向上翻页）；
    /// - 首次定位/方向不明 → 最小滚动至可见；
    /// - 已被搜索过滤隐藏 → 不滚动；已可见 → 保持用户滚动位置不动。
    /// 行高以实测条目高度优先（字体估算兜底）；翻页计算后仍不可见时
    /// EnsureVisible 最小补偿。</summary>
    void EnsureCurrentVisible(int pos)
    {
        if (pos < 0 || _list.Items.Count == 0 ||
            !_list.IsHandleCreated || _list.ClientSize.Height <= 0)
            return;

        ListViewItem? current = null;

        foreach (ListViewItem item in _list.Items)
        {
            if (item.Tag is Entry entry && entry.Index == pos)
            {
                current = item;
                break;
            }
        }

        if (current == null)
            return;   // 被搜索过滤隐藏：不滚动

        int visible = VisibleRowCount();
        int first = _list.TopItem?.Index ?? 0;
        int itemIdx = current.Index;

        if (itemIdx >= first && itemIdx < first + visible)
            return;   // 已可见：保持当前滚动位置

        bool forward = _lastHilitePos >= 0 && pos > _lastHilitePos;
        bool backward = _lastHilitePos >= 0 && pos < _lastHilitePos;

        int topAfter = first;

        if (forward)
        {
            // 向下翻页：当前项成为首可见行
            _list.TopItem = current;
            topAfter = itemIdx;
        }
        else if (backward)
        {
            // 向上翻页：当前项成为末可见行
            int newFirst = Math.Max(0, itemIdx - visible + 1);

            if (newFirst < _list.Items.Count)
            {
                _list.TopItem = _list.Items[newFirst];
                topAfter = newFirst;
            }
        }
        else
        {
            // 首次定位：最小滚动至可见
            current.EnsureVisible();
        }

        // 兜底：行高估算偏差导致翻页后仍不可见时最小补偿
        int firstNow = _list.TopItem?.Index ?? 0;

        if (itemIdx < firstNow || itemIdx >= firstNow + visible)
        {
            current.EnsureVisible();
            firstNow = _list.TopItem?.Index ?? 0;
        }

        MainForm.KDiag($"LIST-FOLLOW pos={pos} itemIdx={itemIdx} " +
                       $"first={first} visible={visible} " +
                       $"dir={(forward ? "FWD" : backward ? "BWD" : "MIN")} " +
                       $"top={firstNow}");
    }

    /// <summary>可见行数估算：实测首条目高度优先，字体高度 + 间距兜底。</summary>
    int VisibleRowCount()
    {
        int rowHeight = 0;

        try
        {
            if (_list.Items.Count > 0 && _list.IsHandleCreated)
            {
                Rectangle b = _list.Items[0].Bounds;

                if (b.Height > 0)
                    rowHeight = b.Height;
            }
        }
        catch { }

        if (rowHeight <= 0)
            rowHeight = _list.Font.Height + 4;   // 与 NeedsScrollbar 同口径

        if (rowHeight <= 0)
            rowHeight = 1;

        return Math.Max(1, (_list.ClientSize.Height - 2) / rowHeight);
    }

    // ------------------------------------------------------------------
    // 列表操作
    // ------------------------------------------------------------------

    Entry? SelectedEntry()
    {
        return _list.SelectedItems.Count > 0
            ? _list.SelectedItems[0].Tag as Entry
            : null;
    }

    void PlaySelected()
    {
        Entry? entry = SelectedEntry();

        if (entry == null)
            return;

        Player.SetPropertyInt("playlist-pos", entry.Index);
    }

    void AddFiles()
    {
        using var dialog = new OpenFileDialog { Multiselect = true };
        string path = Player.GetPropertyString("path");

        if (File.Exists(path))
            dialog.InitialDirectory = Path.GetDirectoryName(path);

        if (dialog.ShowDialog() == DialogResult.OK)
            Player.LoadFiles(dialog.FileNames, true, true);

        ScheduleRefresh(force: true);
    }

    void RemoveSelected()
    {
        Entry? entry = SelectedEntry();

        if (entry == null)
            return;

        Player.CommandV("playlist-delete", entry.Index.ToString());
        ScheduleRefresh(force: true);
    }

    void MoveSelected(int direction)
    {
        Entry? entry = SelectedEntry();

        if (entry == null)
            return;

        int index = entry.Index;
        int target = index + direction;

        if (target < 0)
            return;

        if (target >= Player.GetPropertyInt("playlist-count"))
            return;

        Player.CommandV("playlist-move", index.ToString(), target.ToString());
        ScheduleRefresh(force: true);
    }

    void LocateCurrent()
    {
        int pos = Player.GetPropertyInt("playlist-pos");

        foreach (ListViewItem item in _list.Items)
        {
            if (item.Tag is Entry entry && entry.Index == pos)
            {
                item.EnsureVisible();
                item.Focused = true;
                break;
            }
        }
    }

    void SortByName()
    {
        int count = Player.GetPropertyInt("playlist-count");

        if (count < 2)
            return;

        var paths = new List<string>();
        int pos = Player.GetPropertyInt("playlist-pos");

        for (int i = 0; i < count; i++)
            paths.Add(Player.GetPropertyString($"playlist/{i}/filename"));

        var sorted = paths
            .OrderBy(p => PlaylistNames.FileNameOf(p),
                StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        string current = pos >= 0 && pos < paths.Count ? paths[pos] : "";

        Player.Command("playlist-clear");

        foreach (string path in sorted)
            Player.CommandV("loadfile", path, "append");

        int newPos = sorted.IndexOf(current);

        if (newPos >= 0)
            Player.SetPropertyInt("playlist-pos", newPos);

        ScheduleRefresh(force: true);
    }
}
