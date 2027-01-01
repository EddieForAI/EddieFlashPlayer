namespace MpvNet;

/// <summary>
/// 画面变换统一状态管理组件。
///
/// 设计原则（docs/06 FR-04~FR-08、任务书 §9.6~9.8）：
/// - mpv 属性是唯一事实来源（video-zoom / video-pan-x / video-pan-y /
///   video-scale-x / video-scale-y / video-rotate 均为全局选项，跨文件持续存在）；
/// - 本组件集中管理：操作步长（AppClass 可配置）、OSD 中文提示、预设应用、
///   切换文件时的视图参数重置策略（旋转继承、其余复位）；
/// - 所有快捷键/鼠标操作都经由本组件，避免分散的硬编码按键判断。
///
/// 旋转继承规则（用户已确认）：
/// - 手动旋转（video-rotate）在程序运行期间始终继承，直到用户再次改变；
/// - 文件元数据旋转与手动旋转是不同概念：mpv 内部总旋转 = 元数据 + 手动（f_decoder_wrapper.c），
///   本组件只操作手动部分，不重复应用元数据；
/// - 程序重启后手动旋转恢复 0（video-rotate 默认值）。
///
/// 临时策略（用户已确认）：缩放/拉伸/偏移在切换文件时恢复默认，集中于此便于后续调整。
/// </summary>
public class VideoView
{
    readonly MainPlayer player;

    /// <summary>当前应用的预设索引（-1 = 手动修改过或未知）。</summary>
    public int CurrentPresetIndex { get; set; } = -1;

    public VideoView(MainPlayer player)
    {
        this.player = player;
    }

    // ------------------------------------------------------------------
    // 步长配置（集中管理，来源：AppClass / mpvnet.conf）
    // ------------------------------------------------------------------

    /// <summary>整体缩放步长（video-zoom 增量；2^0.1 ≈ 7% 画面变化）。</summary>
    public double ZoomStep => App.ViewZoomStep;

    /// <summary>平移步长（video-pan-x/y 增量，为显示尺寸的分数）。</summary>
    public double PanStep => App.ViewPanStep;

    /// <summary>拉伸步长（video-scale-x/y 相对增量）。</summary>
    public double ScaleStep => App.ViewScaleStep;

    // ------------------------------------------------------------------
    // 几何
    // ------------------------------------------------------------------

    // [R7] 稳定几何缓存：video-params/* 与 dwidth/dheight（= video-out-params/dw, dh
    // 别名，command.c）来自 VO 当前参数，reconfig 窗口内瞬时归零/半更新（实测
    // 0x0、960x540、rotate=0）。稳定字段（源尺寸/显示尺寸/总旋转角）在每次有效
    // 读取时缓存，reconfig 窗口内供 PanByPixels 与可视范围反馈回退；zoom/pan/
    // scale/align 等即时属性仍用实时值。稳定字段与客户区尺寸无关，回退不校验
    // 窗口尺寸；文件切换时失效（OnFileSwitch）。
    VideoGeometryInput? _stableGeoCache;

    /// <summary>
    /// 从播放器实时属性构建几何输入。clientW/clientH 为视频宿主客户区尺寸。
    /// 稳定字段瞬时不可读时以最近有效缓存回退（见 _stableGeoCache）。
    /// </summary>
    public VideoGeometryInput BuildGeometryInput(int clientW, int clientH)
    {
        var input = new VideoGeometryInput
        {
            WindowW = clientW,
            WindowH = clientH,
            SrcW = player.GetPropertyInt("video-params/w"),
            SrcH = player.GetPropertyInt("video-params/h"),
            DispW = player.GetPropertyInt("dwidth"),
            DispH = player.GetPropertyInt("dheight"),
            Rotate = player.GetPropertyInt("video-out-params/rotate"),
            Zoom = player.GetPropertyDouble("video-zoom"),
            PanX = player.GetPropertyDouble("video-pan-x"),
            PanY = player.GetPropertyDouble("video-pan-y"),
            ScaleX = player.GetPropertyDouble("video-scale-x"),
            ScaleY = player.GetPropertyDouble("video-scale-y"),
            AlignX = player.GetPropertyDouble("video-align-x"),
            AlignY = player.GetPropertyDouble("video-align-y"),
            Panscan = player.GetPropertyDouble("panscan"),
            Recenter = player.GetPropertyBool("video-recenter"),
            Keepaspect = player.GetPropertyBool("keepaspect"),
        };

        bool stableValid = input.SrcW > 0 && input.SrcH > 0 &&
                           input.DispW > 0 && input.DispH > 0;

        if (stableValid)
            _stableGeoCache = input;
        else
        {
            var cache = _stableGeoCache;

            if (cache != null)
            {
                input.SrcW = cache.SrcW;
                input.SrcH = cache.SrcH;
                input.DispW = cache.DispW;
                input.DispH = cache.DispH;
                input.Rotate = cache.Rotate;
            }
        }

        return input;
    }

    // ------------------------------------------------------------------
    // 旋转（Alt+K）
    // ------------------------------------------------------------------

    /// <summary>当前手动旋转角度（0/90/180/270）。</summary>
    public int ManualRotation => player.GetPropertyInt("video-rotate");

    /// <summary>
    /// 顺时针旋转 90°：0°→90°→180°→270°→0°。
    /// 即时生效、不重载文件、不改变播放进度、不暂停、不退出全屏。
    /// </summary>
    public void RotateClockwise()
    {
        int next = (ManualRotation + 90) % 360;
        player.SetPropertyInt("video-rotate", next);
        ShowOsd($"旋转 {next}°");
    }

    /// <summary>设置手动旋转角度。</summary>
    public void SetRotation(int angle)
    {
        player.SetPropertyInt("video-rotate", ((angle % 360) + 360) % 360);
    }

    // ------------------------------------------------------------------
    // 缩放 / 拉伸 / 平移（数字小键盘）
    // ------------------------------------------------------------------

    /// <summary>整体放大（NumPad +）。</summary>
    public void ZoomIn() => ModifyZoom(ZoomStep);

    /// <summary>整体缩小（NumPad -）。</summary>
    public void ZoomOut() => ModifyZoom(-ZoomStep);

    void ModifyZoom(double delta)
    {
        double zoom = Math.Clamp(player.GetPropertyDouble("video-zoom") + delta, -20, 20);
        player.SetPropertyDouble("video-zoom", zoom);
        ShowOsd($"缩放 {FormatPercent(Math.Pow(2, zoom))}");
        CurrentPresetIndex = -1;
    }

    /// <summary>增加画面宽度（NumPad 6）。</summary>
    public void StretchWidthIn() => ModifyScale("video-scale-x", 1 + ScaleStep);

    /// <summary>减少画面宽度（NumPad 4）。</summary>
    public void StretchWidthOut() => ModifyScale("video-scale-x", 1 / (1 + ScaleStep));

    /// <summary>增加画面高度（NumPad 8）。</summary>
    public void StretchHeightIn() => ModifyScale("video-scale-y", 1 + ScaleStep);

    /// <summary>减少画面高度（NumPad 2）。</summary>
    public void StretchHeightOut() => ModifyScale("video-scale-y", 1 / (1 + ScaleStep));

    void ModifyScale(string prop, double factor)
    {
        double value = Math.Clamp(player.GetPropertyDouble(prop) * factor, 0.01, 100);
        player.SetPropertyDouble(prop, value);
        ShowOsd($"宽度拉伸 {FormatPercent(player.GetPropertyDouble("video-scale-x"))}" +
                $"  高度拉伸 {FormatPercent(player.GetPropertyDouble("video-scale-y"))}");
        CurrentPresetIndex = -1;
    }

    /// <summary>画面平移（Ctrl+NumPad 6/4/8/2）。方向为屏幕视觉坐标，不随旋转角变化。</summary>
    public void Move(string direction)
    {
        double step = PanStep;
        string value = step.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string negValue = (-step).ToString(System.Globalization.CultureInfo.InvariantCulture);

        switch (direction)
        {
            case "right":
                player.CommandV("add", "video-pan-x", value);
                break;
            case "left":
                player.CommandV("add", "video-pan-x", negValue);
                break;
            case "down":
                player.CommandV("add", "video-pan-y", value);
                break;
            case "up":
                player.CommandV("add", "video-pan-y", negValue);
                break;
        }

        CurrentPresetIndex = -1;
    }

    /// <summary>画面尺寸及位置复位（NumPad 5）。保留手动旋转状态。</summary>
    public void TogglePixel()
    {
        bool pixel = player.GetPropertyString("video-unscaled") != "yes";
        Reset();
        player.SetPropertyString("keepaspect", "yes");
        player.SetPropertyString("video-aspect-override", "-1");
        player.SetPropertyString("panscan", "0");
        player.SetPropertyString("video-unscaled", pixel ? "yes" : "no");
        ShowOsd(pixel ? "画面比例：100% 像素点对点" : "画面比例：保持宽高比适应窗口");
    }

    public void Reset()
    {
        player.SetPropertyString("video-unscaled", "no");
        player.CommandV("set", "video-zoom", "0");
        player.CommandV("set", "video-scale-x", "1");
        player.CommandV("set", "video-scale-y", "1");
        player.CommandV("set", "video-pan-x", "0");
        player.CommandV("set", "video-pan-y", "0");
        CurrentPresetIndex = 0;
        ShowOsd("画面复位");
    }

    /// <summary>画面居中（Ctrl+NumPad 5）。不改变当前缩放/拉伸比例。</summary>
    public void Center()
    {
        player.CommandV("set", "video-pan-x", "0");
        player.CommandV("set", "video-pan-y", "0");
        ShowOsd("画面居中");
    }

    // ------------------------------------------------------------------
    // Alt+拖动平移（鼠标交互层调用）
    // ------------------------------------------------------------------

    /// <summary>
    /// 按屏幕像素增量平移画面。基准 pan 值由调用方在拖动开始时记录，
    /// 此处以“设置”方式写入，避免 add 累积漂移。
    /// </summary>
    public void PanByPixels(double basePanX, double basePanY, double dxPixels, double dyPixels,
        int clientW, int clientH)
    {
        var geo = VideoGeometry.Compute(BuildGeometryInput(clientW, clientH));

        // pan 写入会触发 mpv reconfig；reconfig 窗口内 dwidth/dheight/rotate
        // 瞬时归零 → 几何无效 → PanDelta 返回 (0,0)。若照常写入将以基准值
        // 覆写已应用的 pan（振荡覆零，实测 pan-x 恒为 0）。此处跳过写入，
        // 30ms 后下一次轮询在几何恢复后以绝对值重写，终值收敛正确。
        if (!geo.IsValid)
            return;

        var delta = VideoGeometry.PanDelta(geo, dxPixels, dyPixels);
        player.SetPropertyDouble("video-pan-x", basePanX + delta.PanX);
        player.SetPropertyDouble("video-pan-y", basePanY + delta.PanY);
    }

    // ------------------------------------------------------------------
    // 框选放大（鼠标交互层调用）
    // ------------------------------------------------------------------

    /// <summary>
    /// 框选放大：将选区（客户区坐标）放大至尽量完整居中显示。
    /// 不重新打开视频、不改变播放状态。
    /// </summary>
    public ZoomFitResult ZoomToSelection(double selX0, double selY0, double selX1, double selY1,
        int clientW, int clientH)
    {
        var input = BuildGeometryInput(clientW, clientH);
        var result = VideoGeometry.FitSelection(input, selX0, selY0, selX1, selY1);

        if (result.Valid)
        {
            player.SetPropertyDouble("video-zoom", result.Zoom);
            player.SetPropertyDouble("video-pan-x", result.PanX);
            player.SetPropertyDouble("video-pan-y", result.PanY);
            CurrentPresetIndex = -1;
            ShowOsd($"放大 {FormatPercent(Math.Pow(2, result.Zoom - input.Zoom))}");
        }

        return result;
    }

    // ------------------------------------------------------------------
    // 切换文件时的状态策略
    // ------------------------------------------------------------------

    /// <summary>
    /// 文件切换（START_FILE）时调用：
    /// - 手动旋转（video-rotate）保持继承（mpv 全局选项天然持续，此处无操作）；
    /// - 缩放/拉伸/偏移恢复默认（已确认的临时策略）；
    /// - AB 区段清空（AbLoopController.ClearOnFileSwitch）。
    /// </summary>
    public void OnFileSwitch()
    {
        _stableGeoCache = null;   // [R7] 稳定几何缓存随文件失效

        player.SetPropertyDouble("video-zoom", 0);
        player.SetPropertyDouble("video-scale-x", 1);
        player.SetPropertyDouble("video-scale-y", 1);
        player.SetPropertyDouble("video-pan-x", 0);
        player.SetPropertyDouble("video-pan-y", 0);
        CurrentPresetIndex = -1;
    }

    // ------------------------------------------------------------------
    // 画面预设（NumPad 0 循环 + 右键菜单 + 编辑器）
    // ------------------------------------------------------------------

    /// <summary>应用指定索引的预设。</summary>
    public void ApplyPreset(int index)
    {
        List<ViewPreset> presets = App.ViewPresets;

        if (presets.Count == 0)
            return;

        index = ((index % presets.Count) + presets.Count) % presets.Count;
        ViewPreset preset = presets[index];
        player.SetPropertyString("video-unscaled", "no");

        player.SetPropertyDouble("video-zoom", preset.Zoom);
        player.SetPropertyDouble("video-scale-x", preset.ScaleX);
        player.SetPropertyDouble("video-scale-y", preset.ScaleY);
        player.SetPropertyDouble("video-pan-x", preset.PanX);
        player.SetPropertyDouble("video-pan-y", preset.PanY);

        CurrentPresetIndex = index;
        ShowOsd($"画面预设：{preset.Name}");
    }

    /// <summary>按指定顺序循环切换画面预设（NumPad 0）。</summary>
    public void CyclePreset()
    {
        var presets = App.ViewPresets;
        if (presets.Count == 0) { ShowOsd("尚未设置画面预设"); return; }
        int next = CurrentPresetIndex + 1;
        if (CurrentPresetIndex < 0 && presets.Count > 1 &&
            presets[0] is { Zoom: 0, ScaleX: 1, ScaleY: 1, PanX: 0, PanY: 0 } &&
            player.GetPropertyDouble("video-zoom") == 0 &&
            player.GetPropertyDouble("video-scale-x") == 1 && player.GetPropertyDouble("video-scale-y") == 1 &&
            player.GetPropertyDouble("video-pan-x") == 0 && player.GetPropertyDouble("video-pan-y") == 0)
            next = 1;
        ApplyPreset(next);
    }

    // ------------------------------------------------------------------
    // 工具
    // ------------------------------------------------------------------

    // V0.5.2-R1 R4：统一经 Osd 通道（黄色、左上角、自动消失、原位更新）
    public void ShowOsd(string text) => Osd.Show(text);

    static string FormatPercent(double scale) =>
        (scale * 100).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%";
}
