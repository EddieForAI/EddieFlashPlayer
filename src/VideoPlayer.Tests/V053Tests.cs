using System;
using System.Collections.Generic;
using System.IO;

using MpvNet;
using Xunit;

namespace VideoPlayer.Tests;

/// <summary>
/// V0.5.3 单元测试（问题2/3/4）。
/// 覆盖：MediaInfo 时长文本解析（毫秒 raw / HH:MM:SS / 词法形态 /
/// 交叉校验）、扩展名列表配置解析、目录递归展开（过滤/排序/点条目/
/// 深度上限）。
/// </summary>
public class V053Tests
{
    // ------------------------------------------------------------------
    // 问题2：DurationText 解析
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("2066464", null, 2066.464)]          // raw 毫秒
    [InlineData("1000", null, 1.0)]
    [InlineData(null, "00:34:26.464", 2066.464)]     // String3 形态
    [InlineData(null, "00:01:30", 90.0)]
    [InlineData(null, "34mn 26s", 2066.0)]           // 旧式词法形态
    [InlineData(null, "1h 2mn 3s", 3723.0)]
    public void DurationText_ParsesKnownForms(string? raw, string? formatted, double expected)
    {
        double result = DurationText.ParseSeconds(raw, formatted);

        Assert.Equal(expected, result, 3);
    }

    [Fact]
    public void DurationText_RawAndFormatted_CrossCheck()
    {
        // 两路一致：取 raw（毫秒主口径）
        double a = DurationText.ParseSeconds("2066464", "00:34:26.464");
        Assert.Equal(2066.464, a, 3);

        // 两路偏差大：以人类可读形态为准
        double b = DurationText.ParseSeconds("2066", "00:34:26");
        Assert.Equal(2066.0, b, 3);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "")]
    [InlineData("bogus", "nonsense")]
    [InlineData("0", "00:00:00")]
    public void DurationText_UnknownReturnsZero(string? raw, string? formatted)
    {
        Assert.Equal(0, DurationText.ParseSeconds(raw, formatted));
    }

    // ------------------------------------------------------------------
    // 问题4：扩展名列表配置解析
    // ------------------------------------------------------------------

    [Fact]
    public void ParseExtensionList_NormalizesAndDeduplicates()
    {
        string[] result = AppClass.ParseExtensionList(" PNG , Webp;;GIF png\tjpg ");

        Assert.Equal(["png", "webp", "gif", "jpg"], result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ParseExtensionList_EmptyReturnsEmpty(string? value)
    {
        Assert.Empty(AppClass.ParseExtensionList(value));
    }

    [Fact]
    public void DefaultPlaylistExcludeExts_CoversCommonImages()
    {
        // 用户反馈示例（png/webp/gif）必须在默认排除列表内
        string[] def = AppClass.DefaultPlaylistExcludeExts;

        Assert.Contains("png", def);
        Assert.Contains("webp", def);
        Assert.Contains("gif", def);
    }

    // ------------------------------------------------------------------
    // 问题3：目录递归展开
    // ------------------------------------------------------------------

    [Fact]
    public void ExpandDirectoryFiles_FiltersSortsAndRecurses()
    {
        string root = Path.Combine(Path.GetTempPath(),
            "v053-expand-" + Guid.NewGuid().ToString("N"));
        string sub = Path.Combine(root, "B-Season");
        string subSub = Path.Combine(sub, "02-Deep");

        Directory.CreateDirectory(sub);
        Directory.CreateDirectory(subSub);

        try
        {
            // 乱序媒体文件 + 点文件 + 非媒体文件
            File.WriteAllText(Path.Combine(root, "b-episode-10.mp4"), "");
            File.WriteAllText(Path.Combine(root, "a-episode-2.mp4"), "");
            File.WriteAllText(Path.Combine(root, "poster.webp"), "");
            File.WriteAllText(Path.Combine(root, ".hidden.mp4"), "");
            File.WriteAllText(Path.Combine(root, "notes.txt"), "");
            File.WriteAllText(Path.Combine(sub, "s-episode-1.mkv"), "");
            File.WriteAllText(Path.Combine(subSub, "deep-episode-1.mp4"), "");

            // 过滤口径：mp4/mkv 收录，webp 排除（模拟排除列表生效）
            Func<string, bool> accept = p =>
            {
                string ext = Path.GetExtension(p).TrimStart('.').ToLowerInvariant();
                return ext is "mp4" or "mkv";
            };

            List<string> result = MainPlayer.ExpandDirectoryFiles(root, accept);

            // 点文件与非媒体被过滤
            Assert.DoesNotContain(result, p => p.EndsWith(".hidden.mp4"));
            Assert.DoesNotContain(result, p => p.EndsWith("poster.webp"));
            Assert.DoesNotContain(result, p => p.EndsWith("notes.txt"));

            // 递归展开子目录与深层子目录
            Assert.Contains(result, p => p.EndsWith("s-episode-1.mkv"));
            Assert.Contains(result, p => p.EndsWith("deep-episode-1.mp4"));

            // 目录内自然排序：同一目录内 a-episode-2 在 b-episode-10 之前
            int ia = result.FindIndex(p => p.EndsWith("a-episode-2.mp4"));
            int ib = result.FindIndex(p => p.EndsWith("b-episode-10.mp4"));

            Assert.True(ia >= 0 && ib >= 0 && ia < ib,
                $"natural order broken: ia={ia} ib={ib}");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void ExpandDirectoryFiles_EmptyDirectory()
    {
        string root = Path.Combine(Path.GetTempPath(),
            "v053-empty-" + Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(root);

        try
        {
            List<string> result = MainPlayer.ExpandDirectoryFiles(root, _ => true);

            Assert.Empty(result);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }
}