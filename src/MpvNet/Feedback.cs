using System.Globalization;

namespace MpvNet;

/// <summary>
/// 快进/快退落点反馈（V0.5.2-R1 R4）。
///
/// 原快捷键的 seek 步长与定位方式保持不变（input.conf 绑定追加
/// script-message-to mpvnet seek-hint），本控制器只补反馈：
/// - pending 状态在 mpv 事件线程同步置位（script-message 处理），
///   time-pos 观察回调同在事件线程消费，无跨线程竞态；
/// - 落点判定：|newPos - refPos| 达到阈值且方向与步长一致 → 该点为落点；
///   普通播放的连续小幅推进不会误消费 pending；
/// - 超时（2.5s）兜底：以当前进度显示（seek 无效果等边界）；
/// - 连按原位更新：show-text 覆盖同一条 OSD。
/// </summary>
public class SeekHintController
{
    readonly MainPlayer player;

    sealed record Pending(double Step, bool Exact, DateTime Utc);

    Pending? _pending;

    // 相邻观察值差分：time-pos 观察回调约 40ms 一次，普通播放每次增量
    // 约 0.04s；seek 落地则表现为单次大幅跳变。差分检测不依赖
    // Request 时刻的参考位置（脚本消息可能在 seek 落地之后才到达）。
    double _lastObserved;
    bool _hasLast;

    readonly object _lock = new();

    // 兜底定时器：钳制/无效果 seek 或 EOF 停播时 time-pos 观察回调停止，
    // 仅靠回调无法触发兜底；线程池一次性定时器保证提示不滞留。
    readonly System.Threading.Timer _fallbackTimer;

    public SeekHintController(MainPlayer player)
    {
        this.player = player;
        player.ObservePropertyDouble("time-pos", OnTimePos);

        _fallbackTimer = new System.Threading.Timer(OnFallbackTimeout,
            null, System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
    }

    /// <summary>在 mpv 事件线程同步调用（args = [step, keyframe|exact]）。</summary>
    public void Request(IList<string> args)
    {
        if (args.Count < 1)
            return;

        if (!double.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture,
                out double step) || step == 0)
            return;

        bool exact = args.Count > 1 && args[1] == "exact";

        lock (_lock)
            _pending = new Pending(step, exact, DateTime.UtcNow);

        _fallbackTimer.Change(FallbackMs, System.Threading.Timeout.Infinite);
    }

    const int FallbackMs = 800;

    // 线程池兜底：800ms 内未匹配到跳变 → 以当前进度显示（钳制/无效果）
    void OnFallbackTimeout(object? state)
    {
        Pending? pending;

        lock (_lock)
        {
            pending = _pending;
            _pending = null;
        }

        if (pending == null)
            return;

        Show(pending, player.GetPropertyDouble("time-pos", false));
    }

    void OnTimePos(double newPos)
    {
        double delta = _hasLast ? newPos - _lastObserved : 0;
        _lastObserved = newPos;
        _hasLast = true;

        Pending? pending;

        lock (_lock)
            pending = _pending;

        if (pending == null)
            return;

        double threshold = Math.Min(2.0, Math.Abs(pending.Step) / 2.0);

        bool matched = Math.Abs(delta) >= threshold &&
            (pending.Step > 0 ? delta > 0 : delta < 0);

        double ageMs = (DateTime.UtcNow - pending.Utc).TotalMilliseconds;

        if (!matched && ageMs < FallbackMs)
            return;

        lock (_lock)
            _pending = null;

        _fallbackTimer.Change(System.Threading.Timeout.Infinite,
            System.Threading.Timeout.Infinite);

        Show(pending, newPos);
    }

    void Show(Pending p, double landed)
    {
        double duration = player.GetPropertyDouble("duration", false);

        string direction = p.Step > 0 ? "步进" : "步退";
        string mode = p.Exact ? "精确" : "关键帧";
        string stepText = Osd.FormatStepSeconds(Math.Abs(p.Step));
        string time = Osd.FormatTime(landed);

        // 总时长未知时省略百分比（不显示 NaN）
        string text = duration > 0
            ? $"搜索：{direction} {stepText}（{mode}）/ {time}（{Percent(landed, duration)}%）"
            : $"搜索：{direction} {stepText}（{mode}）/ {time}";

        Osd.Show(text);
    }

    static int Percent(double pos, double duration)
    {
        double pct = pos / duration * 100.0;
        return (int)Math.Round(Math.Clamp(pct, 0, 100));
    }
}

/// <summary>
/// 切换文件反馈（V0.5.2-R1 R4）：PageUp/PageDown 绑定追加
/// script-message-to mpvnet file-hint；playlist-pos 观察回调显示
/// "文件 n/N 文件名"。事件线程同步置位与消费，无竞态。
/// </summary>
public class FileHintController
{
    readonly MainPlayer player;

    DateTime _pendingUtc;
    bool _pending;

    public FileHintController(MainPlayer player)
    {
        this.player = player;
        player.ObservePropertyInt("playlist-pos", OnPlaylistPos);
    }

    /// <summary>在 mpv 事件线程同步调用。</summary>
    public void Request(IList<string> args)
    {
        _pending = true;
        _pendingUtc = DateTime.UtcNow;
    }

    void OnPlaylistPos(int pos)
    {
        if (!_pending)
            return;

        // 2.5s 内未发生位置变化则丢弃（如边界处切换无效）
        if ((DateTime.UtcNow - _pendingUtc).TotalMilliseconds > 2500)
        {
            _pending = false;
            return;
        }

        // 位置未变（边界）时不显示，等待下一次变化或超时丢弃
        if (pos == -1)
            return;

        _pending = false;

        int count = player.GetPropertyInt("playlist-count");
        string name = player.GetPropertyString("playlist/" + pos + "/filename");

        if (string.IsNullOrEmpty(name))
            name = player.GetPropertyString("path");

        // 显示文件名部分（流媒体等无文件名场景保留原值）
        if (name.Contains("://") == false)
        {
            string trimmed = name.TrimEnd('\\', '/');
            int slash = trimmed.LastIndexOfAny(new[] { '\\', '/' });

            if (slash >= 0 && slash < trimmed.Length - 1)
                name = trimmed.Substring(slash + 1);
        }

        Osd.Show($"文件 {pos + 1}/{count} {name}");
    }
}
