using System.Globalization;
using System.Text.RegularExpressions;

namespace MpvNet;

/// <summary>
/// MediaInfo 时长文本解析（V0.5.3 问题2：播放列表时长列后台探测）。
///
/// 纯逻辑、无 WinForms/Win32/libmpv 依赖，可单元测试。
///
/// 输入为 MediaInfo 的两个口径：
/// - raw：General 的 "Duration" 原始文本（毫秒整数，如 "2066464"）；
/// - formatted：General 的 "Duration/String3" 人类可读文本
///   （"HH:MM:SS.fff" 或旧版 "NNmn NNs" 等形态）。
///
/// 解析策略：raw 毫秒为主口径；formatted 可解析时交叉校验
/// （偏差 &gt; 1.5% 且 &gt; 1s 时以 formatted 为准——人类可读形态
/// 语义更明确）；仅一路可解析时用该路。全部失败返回 0（未知）。
/// </summary>
public static partial class DurationText
{
    // "HH:MM:SS(.fff)" / "HH:MM:SS,fff"
    [GeneratedRegex(@"^(\d+):(\d{1,2}):(\d{1,2})(?:[.,](\d{1,3}))?$")]
    private static partial Regex HmsRegex();

    // "34mn 26s" / "34 min 26 s" / "1h 2mn" 等旧式形态
    [GeneratedRegex(@"(\d+)\s*(?:h|hr|hour|hours)\b", RegexOptions.IgnoreCase)]
    private static partial Regex HoursRegex();

    [GeneratedRegex(@"(\d+)\s*(?:mn|min|minute|minutes)\b", RegexOptions.IgnoreCase)]
    private static partial Regex MinutesRegex();

    [GeneratedRegex(@"(\d+)\s*(?:s|sec|second|seconds)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SecondsRegex();

    /// <summary>解析时长为秒。raw/formatted 任一为空时按另一路处理；
    /// 全部失败或非法（负值）返回 0。</summary>
    public static double ParseSeconds(string? raw, string? formatted)
    {
        double fromRaw = ParseRawMilliseconds(raw);
        double fromFormatted = ParseFormatted(formatted);

        if (fromRaw > 0 && fromFormatted > 0)
        {
            // 交叉校验：偏差超过 1.5% 且超过 1s → 以人类可读形态为准
            double diff = Math.Abs(fromRaw - fromFormatted);

            if (diff > 1.0 && diff > fromFormatted * 0.015)
                return fromFormatted;

            return fromRaw;
        }

        return fromRaw > 0 ? fromRaw : fromFormatted;
    }

    /// <summary>raw 口径：毫秒整数的文本形态（MediaInfo General Duration）。</summary>
    static double ParseRawMilliseconds(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return 0;

        raw = raw.Trim();

        if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture,
                out long ms) || ms <= 0)
            return 0;

        return ms / 1000.0;
    }

    /// <summary>formatted 口径：HH:MM:SS(.fff) 优先，其次 h/mn/s 词法形态，
    /// 最后 .NET TimeSpan（覆盖 "00:34:26.464" 等）。</summary>
    static double ParseFormatted(string? formatted)
    {
        if (string.IsNullOrWhiteSpace(formatted))
            return 0;

        formatted = formatted.Trim();

        Match hms = HmsRegex().Match(formatted);

        if (hms.Success)
        {
            double hours = double.Parse(hms.Groups[1].Value, CultureInfo.InvariantCulture);
            double minutes = double.Parse(hms.Groups[2].Value, CultureInfo.InvariantCulture);
            double seconds = double.Parse(hms.Groups[3].Value, CultureInfo.InvariantCulture);
            double fraction = 0;

            if (hms.Groups[4].Success &&
                double.TryParse("0." + hms.Groups[4].Value, CultureInfo.InvariantCulture,
                    out double f))
                fraction = f;

            double total = hours * 3600 + minutes * 60 + seconds + fraction;

            return total > 0 ? total : 0;
        }

        // 词法形态：1h 2mn 3s 各分量求和
        double lexical = 0;
        Match m;

        m = HoursRegex().Match(formatted);
        if (m.Success)
            lexical += double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 3600;

        m = MinutesRegex().Match(formatted);
        if (m.Success)
            lexical += double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 60;

        m = SecondsRegex().Match(formatted);
        if (m.Success)
            lexical += double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);

        if (lexical > 0)
            return lexical;

        // TimeSpan 兜底（"00:34:26.464" / "1.02:34:26" 等 .NET 可解析形态）
        if (TimeSpan.TryParse(formatted, CultureInfo.InvariantCulture, out TimeSpan ts) &&
            ts.TotalSeconds > 0)
            return ts.TotalSeconds;

        return 0;
    }
}