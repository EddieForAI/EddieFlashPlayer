namespace MpvNet;

/// <summary>
/// 视频输出几何模型 —— 复刻 mpv 源码 video/out/aspect.c 中 mp_get_src_dst_rects 的计算，
/// 用于在 C# 侧完成 屏幕坐标 ↔ 视频坐标 的双向换算。
///
/// 复刻依据（mpv 0.41/0.42 源码，reference/mpv）：
/// - aspect.c: src_dst_split_scaling —— video-zoom 为 2 的幂（scale = 2^zoom * scale_x），
///   video-pan-x/y 为“显示尺寸”的分数（dst_start = (dst_size - scaled)*align + pan*scaled）；
/// - aspect.c: VO_CAP_ROTATE90 —— vo=gpu/vo=gpu-next 均支持驱动内旋转（vo_gpu.c/vo_gpu_next.c caps），
///   总旋转角为 90/270 时，源宽高与显示宽高互换后再计算；
/// - f_decoder_wrapper.c —— 总旋转 = 文件元数据旋转 + 用户 video-rotate（mod 360）；
/// - mp_image.c: mp_image_params_get_dsize —— dwidth/dheight 为 PAR 校正后的显示尺寸，
///   不含旋转交换（交换由本模型按总旋转角执行）。
///
/// 前提（与 mpv.net 默认配置一致）：keepaspect=yes、panscan=0、margins=0、monitor_par=1、
/// video-unscaled=no。若用户修改这些选项，几何结果会有偏差（已知限制）。
/// </summary>
public class VideoGeometryInput
{
    /// <summary>客户区宽（像素，逻辑坐标）。</summary>
    public int WindowW;
    /// <summary>客户区高（像素，逻辑坐标）。</summary>
    public int WindowH;
    /// <summary>视频帧原始宽（video-params/w，未含旋转）。</summary>
    public int SrcW;
    /// <summary>视频帧原始高（video-params/h，未含旋转）。</summary>
    public int SrcH;
    /// <summary>PAR 校正后的显示宽（dwidth，未含旋转交换）。</summary>
    public int DispW;
    /// <summary>PAR 校正后的显示高（dheight，未含旋转交换）。</summary>
    public int DispH;
    /// <summary>总旋转角度（video-out-params/rotate，0/90/180/270，含元数据+手动）。</summary>
    public int Rotate;
    /// <summary>video-zoom（2 的幂指数）。</summary>
    public double Zoom;
    /// <summary>video-pan-x。</summary>
    public double PanX;
    /// <summary>video-pan-y。</summary>
    public double PanY;
    /// <summary>video-scale-x（宽度拉伸系数，默认 1）。</summary>
    public double ScaleX { get; set; } = 1;
    /// <summary>video-scale-y（高度拉伸系数，默认 1）。</summary>
    public double ScaleY { get; set; } = 1;
    /// <summary>video-align-x（默认 0 = 居中）。</summary>
    public double AlignX;
    /// <summary>video-align-y（默认 0 = 居中）。</summary>
    public double AlignY;
    /// <summary>panscan（默认 0）。</summary>
    public double Panscan;
    /// <summary>video-recenter（默认 true）。</summary>
    public bool Recenter { get; set; } = true;
    /// <summary>keepaspect（默认 true）。</summary>
    public bool Keepaspect { get; set; } = true;
}

/// <summary>轴对齐矩形（double 精度）。</summary>
public readonly record struct VideoRect(double X0, double Y0, double X1, double Y1)
{
    public double W => X1 - X0;
    public double H => Y1 - Y0;
    public double CenterX => (X0 + X1) / 2;
    public double CenterY => (Y0 + Y1) / 2;
}

/// <summary>几何计算结果：视频在客户区中的显示矩形（未裁剪的逻辑位置）与对应的源区域。</summary>
public readonly record struct VideoGeometryResult(
    /// <summary>视频显示矩形（客户区坐标，可能超出客户区边界——放大后）。</summary>
    VideoRect Display,
    /// <summary>与显示矩形对应的视频源区域（显示坐标系，0..1 归一化前的像素值）。</summary>
    VideoRect Source,
    /// <summary>未裁剪的显示宽（= 适配宽 * 2^zoom * scaleX）。</summary>
    double DisplayW,
    /// <summary>未裁剪的显示高。</summary>
    double DisplayH)
{
    /// <summary>视频是否有效（尺寸已知）。</summary>
    public bool IsValid => DisplayW > 0 && DisplayH > 0;
}

/// <summary>框选放大的计算结果。</summary>
public readonly record struct ZoomFitResult(
    double Zoom, double PanX, double PanY,
    /// <summary>是否有效（选区足够大且几何可用）。</summary>
    bool Valid,
    /// <summary>无效原因（空字符串 = 有效）。</summary>
    string Reason);

/// <summary>
/// 视频输出几何计算（纯函数，可单元测试）。
/// </summary>
public static class VideoGeometry
{
    /// <summary>
    /// 按 aspect.c 算法计算视频显示矩形。
    /// Display = 视频画面在客户区中的矩形（含缩放/拉伸/平移后的实际位置，可能被客户区裁剪）；
    /// DisplayW/DisplayH = 未裁剪的画面尺寸；Source = 画面左上角对应的源像素区域（显示坐标系）。
    /// </summary>
    public static VideoGeometryResult Compute(VideoGeometryInput i)
    {
        int winW = Math.Max(1, i.WindowW);
        int winH = Math.Max(1, i.WindowH);

        // 源尺寸与显示尺寸（旋转交换，对应 aspect.c 的 VO_CAP_ROTATE90 分支）
        double srcW = i.SrcW, srcH = i.SrcH;
        double dispW = i.DispW, dispH = i.DispH;

        if (i.Rotate % 180 == 90)
            (srcW, srcH) = (srcH, srcW);
        if (i.Rotate % 180 == 90)
            (dispW, dispH) = (dispH, dispW);

        if (dispW <= 0 || dispH <= 0 || srcW <= 0 || srcH <= 0)
            return new VideoGeometryResult(
                new VideoRect(0, 0, winW, winH), new VideoRect(0, 0, 0, 0), 0, 0);

        double scaledW, scaledH;
        VideoRect source;

        if (i.Keepaspect)
        {
            // aspect_calc_panscan（panscan=0、unscaled=0、monitor_par=1）
            double fWidth = winW;
            double fHeight = winW / dispW * dispH;

            if (fHeight > winH || fHeight < srcH)
            {
                double tmpW = winH / dispH * dispW;
                if (tmpW <= winW)
                {
                    fHeight = winH;
                    fWidth = tmpW;
                }
            }

            // panscan > 0 时的扩展（与 aspect.c 一致）
            double panscanArea = winH - fHeight;
            double fW = fWidth / Math.Max(fHeight, 1);
            double fH = 1;

            if (panscanArea == 0)
            {
                panscanArea = winW - fWidth;
                fW = 1;
                fH = fHeight / Math.Max(fWidth, 1);
            }

            scaledW = fWidth + panscanArea * i.Panscan * fW;
            scaledH = fHeight + panscanArea * i.Panscan * fH;
        }
        else
        {
            // keepaspect=no：画面铺满整个客户区（拉伸）
            scaledW = winW;
            scaledH = winH;
        }

        scaledW = Math.Max(scaledW, 1);
        scaledH = Math.Max(scaledH, 1);

        var display = SplitScaling(winW, winH, scaledW, scaledH,
            i.Zoom, i.PanX, i.PanY, i.ScaleX, i.ScaleY, i.AlignX, i.AlignY, i.Recenter,
            srcW, srcH, out source, out double dispWActual, out double dispHActual);

        return new VideoGeometryResult(display, source, dispWActual, dispHActual);
    }

    /// <summary>
    /// 复刻 src_dst_split_scaling：计算单轴/双轴的显示矩形与源矩形。
    /// 返回裁剪后的显示矩形；Source 为对应的源区域（显示坐标系像素值）。
    /// </summary>
    private static VideoRect SplitScaling(
        int winW, int winH, double scaledW, double scaledH,
        double zoom, double panX, double panY, double scaleX, double scaleY,
        double alignX, double alignY, bool recenter,
        double srcW, double srcH,
        out VideoRect source, out double outDispW, out double outDispH)
    {
        double scale = Math.Pow(2, zoom);
        double sw = Math.Max(scaledW * scale * scaleX, 1);
        double sh = Math.Max(scaledH * scale * scaleY, 1);

        outDispW = sw;
        outDispH = sh;

        double alignFx = ResolveAlign(alignX, recenter, winW, sw);
        double alignFy = ResolveAlign(alignY, recenter, winH, sh);

        double dstX0 = (winW - sw) * alignFx + panX * sw;
        double dstY0 = (winH - sh) * alignFy + panY * sh;
        double dstX1 = dstX0 + sw;
        double dstY1 = dstY0 + sh;

        double srcX0 = 0, srcX1 = srcW;
        double srcY0 = 0, srcY1 = srcH;

        // 与 aspect.c 相同的裁剪逻辑（s_src/s_dst 在两个 if 之前计算一次）
        double sSrcX = srcX1 - srcX0, sDstX = dstX1 - dstX0;
        double sSrcY = srcY1 - srcY0, sDstY = dstY1 - dstY0;

        if (dstX0 < 0 && sDstX > 0)
        {
            double border = -dstX0 * sSrcX / sDstX;
            srcX0 += border;
            dstX0 = 0;
        }
        if (dstX1 > winW && sDstX > 0)
        {
            double border = (dstX1 - winW) * sSrcX / sDstX;
            srcX1 -= border;
            dstX1 = winW;
        }
        if (dstY0 < 0 && sDstY > 0)
        {
            double border = -dstY0 * sSrcY / sDstY;
            srcY0 += border;
            dstY0 = 0;
        }
        if (dstY1 > winH && sDstY > 0)
        {
            double border = (dstY1 - winH) * sSrcY / sDstY;
            srcY1 -= border;
            dstY1 = winH;
        }

        source = new VideoRect(srcX0, srcY0, srcX1, srcY1);
        return new VideoRect(dstX0, dstY0, dstX1, dstY1);
    }

    /// <summary>align 解析：recenter 且画面小于客户区时强制居中（align=0 → 0.5）。</summary>
    private static double ResolveAlign(double align, bool recenter, int dstSize, double scaledSize)
    {
        if (recenter && dstSize >= scaledSize)
            align = 0;
        return (align + 1) / 2.0;
    }

    /// <summary>
    /// 客户区坐标 → 视频显示归一化坐标（0..1 为画面宽/高，画面外可为负值或大于 1）。
    /// </summary>
    public static (double X, double Y) ScreenToVideoNorm(VideoGeometryResult geo, double screenX, double screenY)
    {
        if (!geo.IsValid || geo.Display.W <= 0 || geo.Display.H <= 0)
            return (double.NaN, double.NaN);

        double x = (screenX - geo.Display.X0) / geo.Display.W;
        double y = (screenY - geo.Display.Y0) / geo.Display.H;
        return (x, y);
    }

    /// <summary>
    /// 框选放大计算：给定客户区坐标下的选区矩形，计算使选区尽量完整居中显示所需的
    /// video-zoom / video-pan-x / video-pan-y。
    /// </summary>
    /// <param name="input">当前几何状态。</param>
    /// <param name="selX0">选区左（客户区坐标）。</param>
    /// <param name="selY0">选区上。</param>
/// <param name="selX1">选区右。</param>
    /// <param name="selY1">选区下。</param>
    /// <param name="minSelectionPx">最小有效选区尺寸（像素），低于此值视为误触。</param>
    public static ZoomFitResult FitSelection(
        VideoGeometryInput input,
        double selX0, double selY0, double selX1, double selY1,
        double minSelectionPx = 24)
    {
        var geo = Compute(input);

        if (!geo.IsValid)
            return new ZoomFitResult(input.Zoom, input.PanX, input.PanY, false, "几何不可用");

        // 选区规范化（任意拖动方向）
        double x0 = Math.Min(selX0, selX1), x1 = Math.Max(selX0, selX1);
        double y0 = Math.Min(selY0, selY1), y1 = Math.Max(selY0, selY1);

        if (x1 - x0 < minSelectionPx || y1 - y0 < minSelectionPx)
            return new ZoomFitResult(input.Zoom, input.PanX, input.PanY, false, "选区过小");

        // 选区 → 视频显示归一化坐标，并裁剪到画面范围
        double vx0 = Clamp01((x0 - geo.Display.X0) / geo.Display.W);
        double vx1 = Clamp01((x1 - geo.Display.X0) / geo.Display.W);
        double vy0 = Clamp01((y0 - geo.Display.Y0) / geo.Display.H);
        double vy1 = Clamp01((y1 - geo.Display.Y0) / geo.Display.H);

        double fx = vx1 - vx0, fy = vy1 - vy0;

        if (fx <= 0.001 || fy <= 0.001)
            return new ZoomFitResult(input.Zoom, input.PanX, input.PanY, false, "选区不在画面内");

        // 当前未裁剪显示尺寸（含缩放/拉伸）
        double curW = geo.DisplayW, curH = geo.DisplayH;

        // 目标：选区完整可见且尽量大 —— 取两轴中更紧的约束
        double zoomX = Math.Log(input.WindowW / (curW * fx)) / Math.Log(2);
        double zoomY = Math.Log(input.WindowH / (curH * fy)) / Math.Log(2);
        double delta = Math.Min(zoomX, zoomY);
        double newZoom = Clamp(input.Zoom + delta, -20, 20);

        // 居中：选区中心映射到客户区中心
        //   dst_start' = (W - newScaledW)*0.5 + pan'*newScaledW
        //   选区中心屏幕位置 = dst_start' + vc*newScaledW = W/2  →  pan' = 0.5 - vc
        double vcx = (vx0 + vx1) / 2;
        double vcy = (vy0 + vy1) / 2;
        double newPanX = 0.5 - vcx;
        double newPanY = 0.5 - vcy;

        return new ZoomFitResult(newZoom, newPanX, newPanY, true, "");
    }

    /// <summary>
    /// Alt+拖动平移：鼠标屏幕位移（像素）→ video-pan-x/y 增量。
    /// pan 为显示尺寸的分数，故 增量 = 位移 / 对应轴显示尺寸。
    /// </summary>
    public static (double PanX, double PanY) PanDelta(VideoGeometryResult geo, double dxPixels, double dyPixels)
    {
        if (!geo.IsValid)
            return (0, 0);

        return (dxPixels / geo.DisplayW, dyPixels / geo.DisplayH);
    }

    private static double Clamp01(double v) => v < 0 ? 0 : (v > 1 ? 1 : v);

    private static double Clamp(double v, double min, double max) => v < min ? min : (v > max ? max : v);
}
