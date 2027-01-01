// Modified by EddieForAI for EddieFlashPlayer on 2027-01-01.

using MpvNet.Extensions;

namespace MpvNet;

public static class FileTypes
{
    public static string[] Subtitle { get; } = ["srt", "ass", "idx", "sub", "sup", "ttxt", "txt", "ssa", "smi", "mks"];

    public static bool IsVideo(string[] exts, string ext) => exts?.Contains(ext) ?? false;
    public static bool IsAudio(string[] exts, string ext) => exts?.Contains(ext) ?? false;
    public static bool IsImage(string[] exts, string ext) => exts?.Contains(ext) ?? false;

    public static bool IsVideo(string ext) => GetVideoExts().Contains(ext);
    public static bool IsAudio(string ext) => GetAudioExts().Contains(ext);
    public static bool IsImage(string ext) => GetImgExts().Contains(ext);

    public static string[] GetVideoExts()
    {
        string exts = Player.GetPropertyString("video-exts");

        if (string.IsNullOrEmpty(exts))
            return ["mkv", "mp4", "avi", "mov", "flv", "mpg", "webm", "wmv", "ts", "vob", "264", "265", "asf", "avc", "avs", "dav", "h264", "h265", "hevc", "m2t", "m2ts", "m2v", "m4v", "mpeg", "mpv", "mts", "vpy", "y4m"];

        return exts.Split(" ,;".ToCharArray(), StringSplitOptions.RemoveEmptyEntries);
    }

    public static string[] GetAudioExts()
    {
        string exts = Player.GetPropertyString("audio-exts");

        if (string.IsNullOrEmpty(exts))
            return ["mp3", "flac", "m4a", "mka", "mp2", "ogg", "opus", "aac", "ac3", "dts", "dtshd", "dtshr", "dtsma", "eac3", "mpa", "mpc", "thd", "w64", "wav"];

        return exts.Split(" ,;".ToCharArray(), StringSplitOptions.RemoveEmptyEntries);
    }

    public static string[] GetImgExts()
    {
        string exts = Player.GetPropertyString("image-exts");

        if (string.IsNullOrEmpty(exts))
            return ["jpg", "bmp", "png", "gif", "webp"];

        return exts.Split(" ,;".ToCharArray(), StringSplitOptions.RemoveEmptyEntries);
    }

    public static bool IsMedia(string[] exts, string ext) =>
        IsVideo(exts, ext) || IsAudio(exts, ext) || IsImage(exts, ext);

    /// <summary>生成播放列表文件过滤器（一次性读取扩展名口径并捕获，
    /// 供批量过滤复用，避免逐文件重复读取 mpv 属性）。
    /// 口径 = 视频+音频+图像扩展名并集，减去 playlist-exclude-exts。</summary>
    public static Func<string, bool> CreatePlaylistFilter()
    {
        HashSet<string> exts = new(GetVideoExts(), StringComparer.Ordinal);

        foreach (string e in GetAudioExts())
            exts.Add(e);

        foreach (string e in GetImgExts())
            exts.Add(e);

        HashSet<string> excluded = new(App.PlaylistExcludeExts, StringComparer.Ordinal);

        return path =>
        {
            string ext = path.Ext;
            return ext.Length > 0 && exts.Contains(ext) && !excluded.Contains(ext);
        };
    }

    /// <summary>媒体文件过滤（播放列表口径：媒体类型且未被排除）。
    ///
    /// [V0.5.3 问题3/4] 修复上游缺陷：旧实现
    /// <c>files.Where(i =&gt; IsMedia(files, i.Ext))</c> 把"文件路径数组"
    /// 当作"扩展名数组"传入 Contains 比较，路径永远不等于扩展名，
    /// 结果恒为空集。</summary>
    public static IEnumerable<string> GetMediaFiles(string[] files)
    {
        Func<string, bool> accept = CreatePlaylistFilter();
        return files.Where(accept);
    }
}
