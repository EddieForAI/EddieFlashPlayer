using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static MpvNet.Windows.EngineWindow;

namespace MpvNet.Windows;

internal static class PlayerUpdates
{
    static string Local(string file) => Path.Combine(AppContext.BaseDirectory, file);
    static readonly string Settings = Local("portable_config/efp-updates.json");
    static readonly string Package = Local(".efp-package.zip");
    static readonly string Worker = Local("EfpUpdate.exe");
    static readonly HttpClient Client = new() { MaxResponseContentBufferSize = 1024 * 1024 };
    static PlayerRelease? ready;
    static Task<PlayerRelease?>? pending;
    static UpdateWindow? window;
    record Options(bool Enabled = true, DateTime Next = default, string Skip = "");
    static Options Load() => File.Exists(Settings) ? JsonSerializer.Deserialize<Options>(File.ReadAllText(Settings)) ?? new() : new();
    static void Save(Options value)
    {
        File.WriteAllText(Settings + ".tmp", JsonSerializer.Serialize(value));
        File.Move(Settings + ".tmp", Settings, true);
    }

    static PlayerUpdates() => Client.DefaultRequestHeaders.UserAgent.ParseAdd("EddieFlashPlayer/" + AppInfo.Informational);

    public static FileStream? OpenGuard()
    {
        if (!File.Exists(Local("EfpGate"))) return null;
        FileStream gate;
        for (int i = 0; ; i++)
        {
            try { gate = File.Open(Local("EfpGate"), FileMode.Open, FileAccess.Read, FileShare.Read); break; }
            catch (IOException) when (i < 60) { Thread.Sleep(100); }
        }
        // 强制关闭后最多只会留下一个下载中的文件，其他实例仍在写入时删除会失败。
        try { File.Delete(Package + ".part"); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        if (File.Exists(Local(".efp-transaction/owned")))
        {
            gate.Dispose();
            StartWorker("recover", "0");
            Environment.Exit(0);
        }
        return gate;
    }

    static void StartWorker(string hash, string version)
    {
        Process.Start(new ProcessStartInfo(Worker) {
            UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory,
            ArgumentList = { Environment.ProcessId.ToString(), hash, version }
        })?.Dispose();
    }

    public static void OnExit()
    {
        if (ready == null) return;
        try { StartWorker(ready.Digest, ready.Version.ToString()); }
        catch (Exception ex) { File.Delete(Package); MessageBox.Show(ex.Message, AppInfo.Product); }
    }

    public static void Configure()
    {
        try
        {
            var opt = Load();
            var result = MessageBox.Show(WinForms.MainForm.Instance,
                Localize("启动时每天自动检查一次 GitHub 更新？\n只有点击「立即更新」后才会下载并重启。",
                "Check GitHub once a day on launch?\nDownloads and restarts require Update now."),
                Localize("自动更新", "Automatic updates"), MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Question, opt.Enabled ? MessageBoxDefaultButton.Button1 : MessageBoxDefaultButton.Button2);
            if (result != DialogResult.Cancel) Save(opt with { Enabled = result == DialogResult.Yes });
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, AppInfo.Product); }
    }

    static async Task<PlayerRelease?> Latest()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        var json = await Client.GetStringAsync($"https://api.github.com/repos/{PlayerRelease.Repo}/releases/latest", timeout.Token);
        return PlayerRelease.Parse(json, AppInfo.Version);
    }

    public static async void Check(bool manual)
    {
        var owner = WinForms.MainForm.Instance;
        if (owner == null) return;
        try
        {
            if (!manual)
            {
                await Task.Delay(4000);
                var settings = Load();
                if (owner.IsDisposed || !settings.Enabled || DateTime.UtcNow < settings.Next || !File.Exists(Worker)) return;
            }
            if (window != null) { if (manual) window.Activate(); return; }
            var task = pending ??= Latest();
            PlayerRelease? release;
            try { release = await task; }
            finally { if (pending == task) pending = null; }
            if (owner.IsDisposed || window != null) return;
            var opt = Load();
            if (!manual && !opt.Enabled) return;
            if (!manual) Save(opt with { Next = DateTime.UtcNow.AddDays(1) });
            if (release == null)
            {
                if (manual) MessageBox.Show(owner, Localize("已是最新版本 ", "Up to date · ") + AppInfo.Informational, AppInfo.Product);
                return;
            }
            if (!manual && opt.Skip == release.Tag) return;
            if (release.Notes.Length == 0) throw new InvalidDataException(Localize("此版本缺少更新说明。", "Missing release notes."));
            window = new UpdateWindow(release);
            window.Closed += (_, _) =>
            {
                var closed = window!;
                window = null;
                if (ready != null) { if (!owner.IsDisposed) owner.BeginInvoke(owner.Close); return; }
                try { Save(Load() with { Next = DateTime.UtcNow.AddDays(1), Skip = closed.Skip ? release.Tag : "" }); }
                catch (Exception e) { MessageBox.Show(e.Message, AppInfo.Product); }
            };
            new System.Windows.Interop.WindowInteropHelper(window).Owner = owner.Handle;
            window.Show();
        }
        catch (Exception ex)
        {
            if (manual && !owner.IsDisposed) MessageBox.Show(owner, ex.Message, AppInfo.Product);
        }
    }

    public static async Task Fetch(PlayerRelease release, IProgress<int> progress, CancellationToken token)
    {
        if (!File.Exists(Worker) || !File.Exists(Local("EfpFiles.txt")) || !File.Exists(Local("EfpGate")) ||
            !string.Equals(Environment.ProcessPath, Local("EddieFlashPlayer.exe"), StringComparison.OrdinalIgnoreCase))
            throw new IOException(Localize("请使用完整便携包。", "Use the complete portable package."));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(15));
        using var response = await Client.GetAsync(release.Url, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        response.EnsureSuccessStatusCode();
        using var input = await response.Content.ReadAsStreamAsync(limit.Token);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var output = new FileStream(Package + ".part", FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
        try
        {
            byte[] buffer = new byte[131072];
            long total = 0;
            int n;
            while ((n = await input.ReadAsync(buffer, limit.Token)) != 0)
            {
                total += n;
                if (total > release.Size) throw new InvalidDataException();
                hash.AppendData(buffer, 0, n);
                await output.WriteAsync(buffer.AsMemory(0, n), limit.Token);
                progress.Report((int)(total * 100 / release.Size));
            }
            if (total != release.Size || Convert.ToHexString(hash.GetHashAndReset()) != release.Digest)
                throw new InvalidDataException("SHA-256");
            output.Flush(true);
            token.ThrowIfCancellationRequested();
            output.Dispose();
            File.Move(Package + ".part", Package, true);
            ready = release;
        }
        catch { output.Dispose(); File.Delete(Package + ".part"); throw; }
    }
}
