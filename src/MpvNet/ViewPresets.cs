namespace MpvNet;

/// <summary>
/// 画面预设定义（任务书 §9.7）。
/// 预设 = 一组画面变换参数（不含手动旋转——旋转由 Alt+K 独立继承管理）。
/// 倍率为暂定值（无法确认 PotPlayer 原始预设精确数值），用户可编辑。
/// </summary>
[Serializable]
public class ViewPreset
{
    public string Name { get; set; } = "";

    /// <summary>整体缩放（video-zoom，2 的幂指数）。</summary>
    public double Zoom { get; set; }

    /// <summary>宽度拉伸（video-scale-x）。</summary>
    public double ScaleX { get; set; } = 1;

    /// <summary>高度拉伸（video-scale-y）。</summary>
    public double ScaleY { get; set; } = 1;

    /// <summary>水平偏移（video-pan-x，显示尺寸分数）。</summary>
    public double PanX { get; set; }

    /// <summary>垂直偏移（video-pan-y，显示尺寸分数）。</summary>
    public double PanY { get; set; }

    public ViewPreset() { }

    public ViewPreset(string name, double zoom, double scaleX = 1, double scaleY = 1,
        double panX = 0, double panY = 0)
    {
        Name = name;
        Zoom = zoom;
        ScaleX = scaleX;
        ScaleY = scaleY;
        PanX = panX;
        PanY = panY;
    }

    public ViewPreset Clone() =>
        new(Name, Zoom, ScaleX, ScaleY, PanX, PanY);
}

/// <summary>
/// 默认预设表（NumPad 0 循环顺序即此顺序）。
/// “扩放图像” = 整体放大；“增加宽度/高度” = 单轴拉伸。
/// </summary>
public static class DefaultViewPresets
{
    public static List<ViewPreset> Create() =>
    [
        new ViewPreset("默认值", 0),
        new ViewPreset("扩放图像1", 0.25),
        new ViewPreset("扩放图像2", 0.5),
        new ViewPreset("扩放图像3", 0.75),
        new ViewPreset("增加宽度1", 0, 1.05),
        new ViewPreset("增加宽度2", 0, 1.10),
        new ViewPreset("增加宽度3", 0, 1.20),
        new ViewPreset("增加高度1", 0, 1, 1.05),
        new ViewPreset("增加高度2", 0, 1, 1.10),
        new ViewPreset("增加高度3", 0, 1, 1.20),
    ];
}
