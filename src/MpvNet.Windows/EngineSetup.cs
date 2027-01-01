using System;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MpvNet.Windows;

// 原生库来自上游固定版本。只在首次缺失时联网，绝不执行下载包内的程序。
internal static class EngineSetup
{
    const string Url = "https://github.com/mpvnet-player/mpv.net/releases/download/v7.1.2.0/mpv.net-v7.1.2.0-portable-x64.zip";
    const string ZipHash = "33CBA35BC6A8EBBB441A68CB9F3D26C366A2457F6A969CE50B95B0E7DD163431";
    const long ZipBytes = 114173733;
    static readonly (string Name, string Hash)[] Libraries =
    {
        ("libmpv-2.dll", "44AF8B7F5FF45CF50DB49B9866FE9238E84C4D935122576C4C6F7CE859226E8A"),
        ("MediaInfo.dll", "B591AC1B2E08F48BCE81C67B12F82DDB86D8395C16DA9F93E455ED1374DAB02F")
    };

    static string Local(string name) => Path.Combine(AppContext.BaseDirectory, name);

    public static bool EnsureInstalled()
    {
        if (Array.TrueForAll(Libraries, lib => File.Exists(Local(lib.Name))))
            return true;

        using var dialog = new EngineWindow();
        using var stop = new CancellationTokenSource();


        CancellationTokenSource? request = null;
        dialog.SourceChanged += () => request?.Cancel();
        dialog.FormClosing += (_, e) =>
        {
            if (!dialog.Busy) return;
            e.Cancel = true;
            stop.Cancel();
            dialog.Enabled = false;
        };
        dialog.Shown += async (_, _) =>
        {

            while (!stop.IsCancellationRequested)
            {
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                request = attempt;
                var progress = new Progress<int>(n => { if (request == attempt && !attempt.IsCancellationRequested) dialog.Report(n); });
                string url = dialog.Accelerated ? "https://gh-proxy.com/" + Url : Url;
                try
                {
                    await Task.Run(() => FetchAsync(url, progress, attempt.Token));
                    dialog.Busy = false;
                    dialog.DialogResult = DialogResult.OK;
                    return;
                }
                catch (Exception) when (stop.IsCancellationRequested) { break; }
                catch (Exception) when (attempt.IsCancellationRequested) { continue; }
                catch (Exception ex)
                {
                    if (MessageBox.Show(dialog,
                        "下载失败。点击重试后可切换下载源，请确认目录可写。\n" +
                        "Check your connection and folder permissions.\n\n" + ex.Message,
                        "EddieFlashPlayer", MessageBoxButtons.RetryCancel, MessageBoxIcon.Warning)
                        != DialogResult.Retry) break;
                }
            }
            dialog.Busy = false;
            dialog.DialogResult = DialogResult.Cancel;
        };
        return dialog.ShowDialog() == DialogResult.OK;
    }

    static async Task FetchAsync(string url, IProgress<int> progress, CancellationToken ct)
    {
        progress.Report(0);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        var token = timeout.Token;
        string temp = Local(".efp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(15) }) { Timeout = Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("EddieFlashPlayer/" + AppInfo.Informational);
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            using var input = await response.Content.ReadAsStreamAsync(token);
            using var file = new FileStream(Path.Combine(temp, "engine.zip"), FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None, 131072, FileOptions.Asynchronous);
            byte[] buffer = new byte[131072];
            int read, last = 0;
            while ((read = await input.ReadAsync(buffer, token)) > 0)
            {
                if (file.Position + read > ZipBytes) throw new InvalidDataException("Unexpected archive size");
                await file.WriteAsync(buffer.AsMemory(0, read), token);
                int percent = (int)(file.Position * 100 / ZipBytes);
                if (percent != last) progress.Report(last = percent);
            }
            file.Position = 0;
            await VerifyAsync(file, ZipHash, token);
            file.Position = 0;
            using var zip = new ZipArchive(file, ZipArchiveMode.Read);
            foreach (var lib in Libraries)
            {
                var entry = zip.GetEntry(lib.Name) ?? throw new InvalidDataException(lib.Name);
                using var source = entry.Open();
                using var output = File.Open(Path.Combine(temp, lib.Name), FileMode.CreateNew);
                await source.CopyToAsync(output, token);
                output.Position = 0;
                await VerifyAsync(output, lib.Hash, token);
            }
            token.ThrowIfCancellationRequested();
            foreach (var lib in Libraries)
            {
                string dest = Local(lib.Name);
                if (!File.Exists(dest))
                    File.Move(Path.Combine(temp, lib.Name), dest);
            }
        }
        finally
        {
            try { Directory.Delete(temp, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    static async Task VerifyAsync(Stream stream, string expected, CancellationToken token)
    {
        if (Convert.ToHexString(await SHA256.HashDataAsync(stream, token)) != expected)
            throw new InvalidDataException("SHA-256 校验失败 / Checksum mismatch");
    }
}
