using System.Globalization;

namespace MpvNet;

/// <summary>
/// 统一 OSD 反馈通道（V0.5.2-R1 R4）。
///
/// 单一实现：mpv 原生 show-text（视频左上角、自动消失、连按原位覆盖更新）。
/// 黄色文字 + 深色描边通过 ASS 覆盖标签实现；标签透传使用 osd 转义哨兵
/// （U+0092 + "a0" / U+0092 + "a1"，sub/osd.h OSD_ASS_0/1），无需属性展开。
///
/// 失败隔离：Show 内部吞掉异常——提示显示失败只丢失反馈，
/// 不影响播放操作、焦点与视频画面（不新建窗口、不抢焦点）。
/// </summary>
public static class Osd
{
    /// <summary>ASS 透传哨兵（UTF-8：C2 92 61 30 / C2 92 61 31）。</summary>
    const string AssOpen = "a0";
    const string AssClose = "a1";

    /// <summary>黄色文字（&H00FFFF& = RGB 255,255,0）+ 黑色描边。
    /// [V0.5.3] 显式 alpha（\1a/\3a &H00& = 完全不透明）：osd-color 已改为
    /// #B3FFFFFF（70% 白，seek 进度条低扰），样式层 alpha 会渗到未显式
    /// 指定 alpha 的事件；显式指定防止黄色提示随之变半透明。</summary>
    const string StyleTags = AssOpen +
        "{\\1c&H00FFFF&\\3c&H000000&\\1a&H00&\\3a&H00&}" + AssClose;

    /// <summary>提示自动消失时间（毫秒）。</summary>
    public const int DefaultDurationMs = 1600;

    /// <summary>显示一条黄色反馈提示；连按覆盖更新，超时自动消失。</summary>
    public static void Show(string text, int durationMs = DefaultDurationMs)
    {
        if (string.IsNullOrEmpty(text))
            return;

        try
        {
            Player.CommandV("show-text", StyleTags + text,
                durationMs.ToString(CultureInfo.InvariantCulture));
        }
        catch
        {
            // 反馈通道失败不影响主操作
        }
    }

    /// <summary>格式化秒数为中文步长文本（如 5 秒 / 300 秒）。</summary>
    public static string FormatStepSeconds(double seconds)
    {
        return ((int)Math.Round(seconds)).ToString(CultureInfo.InvariantCulture) + " 秒";
    }

    /// <summary>格式化时间为 HH:MM:SS。</summary>
    public static string FormatTime(double seconds)
    {
        if (seconds < 0)
            seconds = 0;

        TimeSpan ts = TimeSpan.FromSeconds(seconds);
        return $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00}";
    }
}
