namespace MpvNet;

/// <summary>
/// 播放列表显示名称数据源（V0.5.2-R1 R5）。
///
/// 模式（mpvnet.conf：playlist-display）：
/// - filename（默认）：原始文件名（含扩展名）。只取路径末尾真实文件名，
///   保留大小写/标点/中日文/扩展名；即使媒体元数据已读取完成也不改用标题。
/// - title：媒体内嵌标题；不存在时回退原始文件名。
///
/// 约束：不为生成列表批量打开目录视频；不对播放列表全文件执行
/// MediaInfo/ffprobe 完整扫描（标题按需取已知信息）；SMB/UNC 路径正确。
/// </summary>
public static class PlaylistNames
{
    public const string ModeFilename = "filename";
    public const string ModeTitle = "title";

    /// <summary>规范化模式值（未知值回退 filename）。</summary>
    public static string NormalizeMode(string? value)
    {
        return value == ModeTitle ? ModeTitle : ModeFilename;
    }

    /// <summary>路径末尾真实文件名（含扩展名）；流媒体等无文件名时返回原值。</summary>
    public static string FileNameOf(string path)
    {
        if (string.IsNullOrEmpty(path))
            return path ?? "";

        // 流媒体（ytdl 等）无文件系统路径语义
        if (path.Contains("://"))
            return path;

        string trimmed = path.TrimEnd('\\', '/');

        if (trimmed.Length == 0)
            return path;

        int slash = trimmed.LastIndexOfAny(new[] { '\\', '/' });

        return slash >= 0 && slash < trimmed.Length - 1
            ? trimmed.Substring(slash + 1)
            : trimmed;
    }

    /// <summary>
    /// 按当前模式解析显示名称。
    /// knownTitle：调用方已知的媒体标题（如当前文件的 media-title）；null/空
    /// 表示无已知标题。title 模式下无标题回退文件名。
    /// </summary>
    public static string Resolve(string mode, string path, string? knownTitle)
    {
        string fileName = FileNameOf(path);

        if (NormalizeMode(mode) == ModeTitle && !string.IsNullOrEmpty(knownTitle))
            return knownTitle;

        return fileName;
    }
}
