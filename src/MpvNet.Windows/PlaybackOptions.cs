using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using static MpvNet.Native.LibMpv;

namespace MpvNet.Windows;

internal static class PlaybackOptions
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static string FileName => Path.Combine(Player.ConfigFolder, "playback-controls.json");
    internal static SeekPreferences Current { get; private set; } = new();
    static readonly object gate = new();
    static int generation;
    static bool stopped;

    internal static void Start()
    {
        try
        {
            if (File.Exists(FileName) && JsonSerializer.Deserialize<SeekPreferences>(File.ReadAllText(FileName)) is { } s && s.IsValid())
                Current = s;
        }
        catch (Exception e) { Debug.WriteLine(e); }
        Publish();
        Shortcuts.Start();
    }

    static void Publish()
    {
        string state = !Current.Enabled ? "off" : Current.Percent ?
            Current.Percentage.ToString(Inv) + "%" : Current.Seconds.ToString(Inv);
        Player.SetPropertyString("user-data/efp/start", state);
    }

    internal static void Save(SeekPreferences settings)
    {
        if (!settings.IsValid()) throw new InvalidDataException("请检查时间跨度和起播位置。");
        File.WriteAllText(FileName + ".tmp", JsonSerializer.Serialize(settings));
        File.Move(FileName + ".tmp", FileName, true);
        Current = settings;
        Publish();
    }

    internal static void Toggle()
    {
        try
        {
            Save(Current with { Enabled = !Current.Enabled });
            string point = Current.Percent ? $"{Current.Percentage}%" : $"{Current.Seconds} 秒";
            Osd.Show(Current.Enabled ? $"自动定位：已开启（{point}）" : "自动定位：已关闭");
        }
        catch (Exception ex) { Osd.Show("自动定位设置保存失败：" + ex.Message); }
    }

    internal static void Seek(int step)
    {
        if (step is < -3 or > 3 || step == 0) return;
        string amount = (Math.Sign(step) * Current.Span(Math.Abs(step))).ToString(Inv);
        Player.SeekHint?.Request([amount, "keyframe"]);
        Player.CommandV("seek", amount, "relative+keyframes");
    }

    internal static void Stop()
    {
        lock (gate) { stopped = true; Interlocked.Increment(ref generation); }
    }

    // 单独的无画面实例只解关键帧，不改动主播放器的暂停、画面和音频状态。
    internal static void Probe(string id, string value)
    {
        if (!double.TryParse(value, NumberStyles.Float, Inv, out double target) || !double.IsFinite(target) || target < 0) return;
        string path = Player.GetPropertyString("path");
        int ticket = Interlocked.Increment(ref generation);
        Task.Run(() =>
        {
            string answer;
            try { answer = Find(path, target, ticket).ToString("F6", Inv); }
            catch (Exception ex) { Debug.WriteLine(ex); answer = "failed"; }
            lock (gate)
                if (!stopped && ticket == generation)
                    Player.CommandV("script-message-to", "efp_start", "result", id, answer);
        });
    }

    [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern void mpv_terminate_destroy(nint handle);

    static double Find(string path, double target, int ticket)
    {
        if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException();
        var probe = new MpvClient { Handle = mpv_create() };
        if (probe.Handle == 0) throw new InvalidOperationException();
        try
        {
            foreach (string pair in new[] { "config=no", "load-scripts=no", "audio-file-auto=no", "sub-auto=no",
                "vo=null", "untimed=yes", "aid=no", "sid=no", "pause=yes", "idle=yes", "keep-open=yes",
                "cache=no", "hr-seek=no", "vd-lavc-skipframe=nonkey", "start=" + target.ToString("F6", Inv) })
            {
                var parts = pair.Split('=');
                if (mpv_set_option_string(probe.Handle, GetUtf8Bytes(parts[0]), GetUtf8Bytes(parts[1])) < 0)
                    throw new InvalidOperationException(pair);
            }
            if ((int)mpv_initialize(probe.Handle) < 0) throw new InvalidOperationException();
            probe.CommandV("loadfile", path);
            long deadline = Environment.TickCount64 + 2000;
            double before = -1;
            int steps = 0;
            while (ticket == Volatile.Read(ref generation) && Environment.TickCount64 < deadline)
            {
                var ev = (mpv_event_id)Marshal.ReadInt32(mpv_wait_event(probe.Handle, 0.01));
                if (ev == mpv_event_id.MPV_EVENT_END_FILE) break;
                if (before < 0 && ev != mpv_event_id.MPV_EVENT_PLAYBACK_RESTART) continue;
                if (probe.GetPropertyString("pause") != "yes") continue;
                if (before >= 0 && probe.GetPropertyString("eof-reached") == "yes") return before;
                if (!double.TryParse(probe.GetPropertyString("time-pos"), NumberStyles.Float, Inv, out var pts)) break;
                if (pts >= target)
                    return before < 0 ? pts : SeekPreferences.Nearest(target, before, pts);
                if (pts <= before) continue;
                if (++steps > 16) break;
                before = pts;
                probe.CommandV("frame-step");
            }
            throw new InvalidDataException();
        }
        finally { mpv_terminate_destroy(probe.Handle); }
    }
}
