using System.Globalization;

namespace MpvNet;

/// <summary>
/// AB 区段循环控制器（任务书 §9.5）。
///
/// 按键与行为（用户已确认，不得擅改）：
/// - [  ：设置当前位置为起点 A（可重复设置）；
/// - ]  ：设置当前位置为终点 B，立即开始循环（无 A 或 B≤A 时非阻断提示）；
/// - \  ：清除 A/B，退出循环，恢复正常播放。
///
/// 实现基于 mpv 原生 ab-loop-a / ab-loop-b 选项（OPT_TIME，M_OPT_ALLOW_NO）：
/// 两点齐备后 mpv 自动循环（ab-loop-count 默认 -1 = 无限），播放至 B 返回 A。
/// 设置 B 时若当前进度在 A 之前，则 seek 到 A，保证“立即开始循环”。
/// 切换文件时清空（mpv 的 ab-loop 为全局选项，不会自动随文件清空）。
/// </summary>
public class AbLoopController
{
    readonly MainPlayer player;

    public AbLoopController(MainPlayer player)
    {
        this.player = player;
    }

    /// <summary>读取 ab-loop-a；未设置返回 null。</summary>
    public double? GetA() => ReadTime("ab-loop-a");

    /// <summary>读取 ab-loop-b；未设置返回 null。</summary>
    public double? GetB() => ReadTime("ab-loop-b");

    /// <summary>A、B 是否都已设置（循环进行中）。</summary>
    public bool IsLooping => GetA() != null && GetB() != null;

    /// <summary>当前播放进度（秒）；不可用返回 null。</summary>
    public double? CurrentTime()
    {
        string value = player.GetPropertyString("time-pos");

        if (value == "" || value == "no")
            return null;

        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture,
            out double result) ? result : null;
    }

    /// <summary>设置起点 A（[ 键）。</summary>
    public void SetA()
    {
        double? now = CurrentTime();

        if (now == null)
        {
            ShowOsd("AB 循环：当前无播放进度");
            return;
        }

        player.SetPropertyString("ab-loop-a", now.Value.ToString("0.###", CultureInfo.InvariantCulture));

        // 若已有 B 且 B ≤ A，清除 B（区间失效）
        double? b = GetB();

        if (b != null && b.Value <= now.Value)
            player.SetPropertyString("ab-loop-b", "no");

        ShowOsd($"起点 A：{FormatTime(now.Value)}");
    }

    /// <summary>设置终点 B 并立即开始循环（] 键）。</summary>
    public void SetB()
    {
        double? now = CurrentTime();

        if (now == null)
        {
            ShowOsd("AB 循环：当前无播放进度");
            return;
        }

        double? a = GetA();

        if (a == null)
        {
            ShowOsd("AB 循环：请先按 [ 设置起点 A");
            return;
        }

        if (now.Value <= a.Value)
        {
            ShowOsd("AB 循环：终点 B 必须晚于起点 A");
            return;
        }

        player.SetPropertyString("ab-loop-b", now.Value.ToString("0.###", CultureInfo.InvariantCulture));

        // 当前进度早于 A 时跳转到 A，保证立即进入循环
        if (now.Value < a.Value)
            player.CommandV("seek", a.Value.ToString("0.###", CultureInfo.InvariantCulture), "absolute");

        ShowOsd($"AB 循环已开启：{FormatTime(a.Value)} → {FormatTime(now.Value)}");
    }

    /// <summary>清除 A/B，退出循环（\ 键）。</summary>
    public void Clear()
    {
        if (GetA() == null && GetB() == null)
        {
            ShowOsd("AB 循环：当前无区段");
            return;
        }

        ClearSilent();
        ShowOsd("AB 循环已清除");
    }

    /// <summary>切换文件时静默清空（不弹 OSD）。</summary>
    public void ClearOnFileSwitch() => ClearSilent();

    void ClearSilent()
    {
        player.SetPropertyString("ab-loop-a", "no");
        player.SetPropertyString("ab-loop-b", "no");
    }

    double? ReadTime(string property)
    {
        string value = player.GetPropertyString(property);

        if (value == "" || value == "no")
            return null;

        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture,
            out double result) ? result : null;
    }

    // V0.5.2-R1 R4：统一经 Osd 通道（黄色、左上角、自动消失、原位更新）
    void ShowOsd(string text) => Osd.Show(text);

    static string FormatTime(double seconds)
    {
        TimeSpan ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}"
            : $"{ts.Minutes:00}:{ts.Seconds:00}";
    }
}
