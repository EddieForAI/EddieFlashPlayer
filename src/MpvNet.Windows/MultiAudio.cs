using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using static MpvNet.Native.LibMpv;

namespace MpvNet.Windows;

// 只协调时钟和设备。每路使用独立的 libmpv 内核，解码、混音与 WASAPI 都由它负责。
internal static class MultiAudio
{
    static string Config => Path.Combine(Player.ConfigFolder, "multi-audio.json");
    internal static AudioOutputs Options { get; private set; } = new(false, []);
    static volatile bool stopping;
    static Thread? worker;
    static string originalAo = "";
    static int generation, seekGeneration;
    static readonly bool Diagnostics = Environment.GetEnvironmentVariable("VP_DIAG") == "1";
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    internal static volatile string Status = "";

    internal static void Start()
    {
        try
        {
            if (!File.Exists(Config)) return;
            var value = JsonSerializer.Deserialize<AudioOutputs>(File.ReadAllText(Config));
            if (value?.Valid == true) Apply(value);
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    internal static void Save(AudioOutputs value)
    {
        if (!value.Valid) throw new InvalidDataException();
        File.WriteAllText(Config + ".tmp", JsonSerializer.Serialize(value));
        File.Move(Config + ".tmp", Config, true);
        Apply(value);
    }

    static void Apply(AudioOutputs value)
    {
        bool switching = worker != null && value.Enabled;
        Stop(closing: switching);
        Options = value;
        if (!value.Enabled) return;
        if (!switching) originalAo = Player.GetPropertyString("ao");
        Player.SetPropertyString("ao", "null");
        Player.FileLoaded += Changed;
        Player.Seek += Seeked;
        stopping = false;
        worker = new Thread(Run) { IsBackground = true, Name = "EFP audio outputs" };
        worker.Start();
    }

    static void Seeked() => Interlocked.Increment(ref seekGeneration);

    static void Changed() => Interlocked.Increment(ref generation);

    internal static void Stop(bool closing = false)
    {
        if (worker == null) return;
        Player.FileLoaded -= Changed;
        Player.Seek -= Seeked;
        stopping = true;
        worker.Join();
        worker = null;
        Status = "";
        if (!closing)
        {
            Player.SetPropertyString("ao", originalAo);
            Player.SetPropertyString("user-data/efp/audio-outputs", "");
        }
    }

    static void Report(string text, bool warn = false)
    {
        if (Status == text) return;
        Status = text;
        Player.SetPropertyString("user-data/efp/audio-outputs", text);
        if (warn) Osd.Show(text, 3200);
    }

    static void Run()
    {
        var outputs = new List<Output>();
        string key = "";
        bool bypass = false;
        long nextDeviceCheck = 0;
        var available = new Dictionary<string,string>();
        int lastSeek = Volatile.Read(ref seekGeneration);
        void Clear()
        {
            foreach (var output in outputs) output.Dispose();
            outputs.Clear();
        }
        try
        {
            while (!stopping)
            {
                Thread.Sleep(45);
                if (stopping) break;
                string path = Player.GetPropertyString("path");
                string aid = Player.GetPropertyString("current-tracks/audio/id");
                string codec = Player.GetPropertyString("current-tracks/audio/codec");
                bool external = Player.GetPropertyString("current-tracks/audio/external") == "yes";
                bool single = path.Length > 0 && (!Path.IsPathFullyQualified(path) || external);
                if (single != bypass)
                {
                    Clear();
                    key = "";
                    bypass = single;
                    Player.SetPropertyString("ao", single ? originalAo : "null");
                    if (single) Report("流媒体或外挂音轨使用普通单路输出", true);
                }
                if (single) continue;
                if (path.Length == 0 || !int.TryParse(aid, out int track) || codec.Length == 0 ||
                    Player.GetPropertyString("idle-active") == "yes")
                {
                    Clear();
                    key = "";
                    Report("");
                    continue;
                }
                bool pause = Player.GetPropertyString("pause") == "yes" ||
                    Player.GetPropertyString("paused-for-cache") == "yes" ||
                    Player.GetPropertyString("seeking") == "yes" ||
                    Player.GetPropertyString("mute") == "yes";
                double speed = Player.GetPropertyDouble("speed", false);
                double volume = Player.GetPropertyDouble("volume", false);
                string next = $"{Volatile.Read(ref generation)}:{aid}:{codec}:{path}";
                // 设备插拔后重建设备路由，避免把已断开的声卡重定向到默认扬声器。
                if (next != key || Environment.TickCount64 >= nextDeviceCheck)
                {
                    var devices = AudioRoute.Devices(Player.GetPropertyString("audio-device-list"));
                    if (Options.Routes.Any(r => devices.ContainsKey(r.Id) != available.ContainsKey(r.Id))) key = "";
                    available = devices;
                    nextDeviceCheck = Environment.TickCount64 + 2500;
                }
                if (next != key)
                {
                    Clear();
                    key = next;
                    foreach (var route in Options.Routes)
                    {
                        if (stopping) return;
                        var output = new Output(route);
                        outputs.Add(output);
                        if (!available.ContainsKey(route.Id)) output.Error = "设备未连接";
                        else if (route.Bitstream && !AudioRoute.SupportsBitstream(codec)) output.Error = "音轨不支持透传";
                        else output.Open(path, aid);
                    }
                }
                double position = Player.GetPropertyDouble("time-pos", false) - Player.GetPropertyDouble("audio-delay", false);
                int seek = Volatile.Read(ref seekGeneration);
                foreach (var output in outputs) output.Sync(position, pause, speed, volume, seek != lastSeek);
                lastSeek = seek;
                if (Diagnostics)
                    Player.SetPropertyString("user-data/efp/audio-clocks", string.Join(";", outputs.Select(o => o.Clock)));
                Report(string.Join("\n", outputs.Select(o => o.Description)), outputs.Any(o => o.Error != null));
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            Report("多音频输出异常，请重新打开设置并保存", true);
        }
        finally { Clear(); }
    }

    [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern void mpv_terminate_destroy(nint handle);

    sealed class Output(AudioRoute route) : IDisposable
    {
        readonly MpvClient client = new();
        long opened, lastSeek;
        bool paused = true, started;
        public string Clock => client.Handle == 0 ? "-" : client.GetPropertyString("time-pos") + "/" + client.GetPropertyString("pause");
        double previousSpeed = 1, previousVolume = -1;
        string format = "准备中";
        public string? Error;
        public string Description => route.Name + " · " + (Error ?? format);

        void Option(string name, string value)
        {
            if (mpv_set_option_string(client.Handle, GetUtf8Bytes(name), GetUtf8Bytes(value)) < 0)
                throw new InvalidOperationException(name);
        }

        public void Open(string path, string aid)
        {
            try
            {
                client.Handle = mpv_create();
                if (client.Handle == 0) throw new InvalidOperationException();
                Option("config", "no");
                Option("load-scripts", "no");
                Option("audio-file-auto", "no");
                Option("sub-auto", "no");
                Option("vid", "no");
                Option("sid", "no");
                Option("aid", aid);
                Option("pause", "yes");
                Option("idle", "yes");
                Option("cache", "no");
                Option("demuxer-max-bytes", "8MiB");
                Option("ao", "wasapi");
                Option("audio-device", route.Id);
                Option("audio-exclusive", route.Bitstream || route.Rate != 0 ? "yes" : "no");
                if (route.Bitstream) Option("audio-spdif", "ac3,eac3,dts,dts-hd,truehd");
                else
                {
                    Option("audio-channels", "stereo");
                    Option("audio-samplerate", route.Rate.ToString(Inv));
                }
                if ((int)mpv_initialize(client.Handle) < 0) throw new InvalidOperationException();
                client.CommandV("loadfile", path);
                opened = Environment.TickCount64;
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                Error = "初始化失败";
                Dispose();
            }
        }

        public void Sync(double position, bool pause, double speed, double volume, bool seek)
        {
            if (Error != null) return;
            long now = Environment.TickCount64;
            string sample = client.GetPropertyString("audio-out-params/format");
            if (sample == "" || client.GetPropertyString("current-ao") != "wasapi")
            {
                if (now - opened > 8000) { Error = "无法打开设备或音轨"; Dispose(); }
                return;
            }
            opened = now;
            int rate = client.GetPropertyInt("audio-out-params/samplerate");
            if (!route.Accepts(sample, client.GetPropertyInt("audio-out-params/channel-count"), rate))
            {
                Error = route.Bitstream ? "设备无法透传" : "设备不支持指定 PCM 格式";
                Dispose();
                return;
            }
            format = route.Bitstream ? sample : $"PCM 2.0 · {rate} Hz";
            if (route.Bitstream && volume == 0) pause = true;
            if (route.Bitstream && speed != 1) { pause = true; format = "透传需要 1× 倍速"; }
            if (!route.Bitstream && speed > 0 && speed != previousSpeed)
                client.SetPropertyDouble("speed", previousSpeed = speed);
            if (!route.Bitstream && previousVolume != volume)
                client.SetPropertyDouble("volume", previousVolume = volume);
            if (position < 0 || speed <= 0) pause = true;
            if (seek) started = false;
            if (pause)
            {
                if (!paused) client.SetPropertyBool("pause", paused = true);
                return;
            }
            double delta = position - client.GetPropertyDouble("time-pos", false);
            if (!started || (Math.Abs(delta) > 0.10 && (paused || now - lastSeek > 750)))
            {
                client.CommandV("seek", position.ToString("F4", Inv), "absolute+exact");
                lastSeek = now;
                started = true;
            }
            if (paused) client.SetPropertyBool("pause", paused = false);
        }

        public void Dispose()
        {
            if (client.Handle == 0) return;
            mpv_terminate_destroy(client.Handle);
            client.Handle = 0;
        }
    }
}
