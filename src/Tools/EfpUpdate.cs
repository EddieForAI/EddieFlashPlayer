using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Windows.Forms;

// 只处理本程序所在目录，不接受外部给出的目标路径。兼容系统自带 C# 5 编译器。
static class EfpUpdate
{
    const string App = "EddieFlashPlayer.exe", ListFile = "EfpFiles.txt";
    const string Zip = ".efp-package.zip", Work = ".efp-transaction";
    static string Temp(string file) { return Path.Combine(Work, "new", file); }
    static string Backup(string file) { return Path.Combine(Work, "old", file); }
    static string Hash(Stream input)
    {
        using (input)
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
    }

    static void CheckPath(string name)
    {
        if (!Regex.IsMatch(name, @"\A(?:[a-zA-Z0-9_+-][a-zA-Z0-9_.+-]*/)*[a-zA-Z0-9_+-][a-zA-Z0-9_.+-]*\z") ||
            name.Split('/').Any(x => x.EndsWith(".")) ||
            name.Equals("EfpUpdate.exe", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("EfpGate", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(name);
        for (string p = name; !String.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
            if ((File.Exists(p) || Directory.Exists(p)) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new IOException(p);
    }

    static Dictionary<string,string> Manifest(string path)
    {
        var result = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in File.ReadAllLines(path))
        {
            string name = line.Substring(65);
            CheckPath(name);
            result.Add(name, line.Substring(0,64));
        }
        if (!result.ContainsKey(App)) throw new InvalidDataException();
        return result;
    }

    static void Extract(ZipArchive zip, string name)
    {
        var item = zip.GetEntry(name);
        if (item == null || item.Length > 268435456) throw new InvalidDataException(name);
        Directory.CreateDirectory(Path.GetDirectoryName(Temp(name)));
        using (var input = item.Open())
        using (var output = new FileStream(Temp(name), FileMode.CreateNew))
            input.CopyTo(output);
    }

    static void Apply(string digest, Version version)
    {
        var old = Manifest(ListFile);
        var changes = new List<string>();
        using (var stream = File.OpenRead(Zip))
        {
            using (var sha = SHA256.Create())
                if (BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "") != digest)
                    throw new InvalidDataException("SHA-256");
            stream.Position = 0;
            using (var zip = new ZipArchive(stream))
            {
                if (zip.Entries.Count > 1024 || zip.Entries.Sum(e => e.Length) > 536870912)
                    throw new InvalidDataException();
                Extract(zip, ListFile);
                var next = Manifest(Temp(ListFile));
                foreach (string name in next.Keys.Union(old.Keys, StringComparer.OrdinalIgnoreCase))
                {
                    bool config = name.StartsWith("portable_config/", StringComparison.OrdinalIgnoreCase);
                    string current = File.Exists(name) ? Hash(File.OpenRead(name)) : null;
                    if (config && old.ContainsKey(name) && current != old[name]) continue;
                    if (current != null && !old.ContainsKey(name)) {
                        if (config) continue;
                        throw new IOException(name);
                    }
                    if (next.ContainsKey(name))
                    {
                        if (current == next[name]) continue;
                        Extract(zip, name);
                        if (Hash(File.OpenRead(Temp(name))) != next[name]) throw new InvalidDataException(name);
                    }
                    else if (current == null || current != old[name]) continue;
                    changes.Add(name);
                }
            }
        }

        if (!File.Exists(Temp(App)) || new Version(FileVersionInfo.GetVersionInfo(Temp(App)).FileVersion) != version ||
            version <= new Version(FileVersionInfo.GetVersionInfo(App).FileVersion))
            throw new InvalidDataException("Version");
        changes.Remove(App);
        changes.Add(ListFile);
        changes.Add(App);
        // 写入完整计划后才替换文件。主程序最后原子替换，快捷方式目标始终存在。
        var plan = changes.Select(n => (File.Exists(n) ? "=" : "+") + n).ToArray();
        File.WriteAllLines(Work + "/plan.tmp", plan);
        File.Move(Work + "/plan.tmp", Work + "/plan");
        foreach (string line in plan)
        {
            string n = line.Substring(1);
            Directory.CreateDirectory(Path.GetDirectoryName(Backup(n)));
            if (line[0] == '+')
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(n)));
                File.Move(Temp(n), n);
            }
            else if (File.Exists(Temp(n))) File.Replace(Temp(n), n, Backup(n));
            else File.Move(n, Backup(n));
        }
        File.Move(Work + "/plan", Work + "/done");
    }

    static void Cleanup()
    {
        if (!Directory.Exists(Work)) return;
        if ((File.GetAttributes(Work) & FileAttributes.ReparsePoint) != 0 || !File.Exists(Work + "/owned"))
            throw new IOException(Work);
        if (File.Exists(Work + "/plan"))
        {
            foreach (string line in File.ReadAllLines(Work + "/plan").Reverse())
            {
                string n = line.Substring(1);
                CheckPath(n);
                if (File.Exists(Backup(n)))
                {
                    if (File.Exists(n)) File.Replace(Backup(n), n, null);
                    else File.Move(Backup(n), n);
                }
                else if (line[0] == '+' && !File.Exists(Temp(n))) File.Delete(n);
            }
            File.Delete(Work + "/plan");
        }
        Directory.Delete(Work, true);
    }

    static void Main(string[] args)
    {
        if (args.Length != 3) return;
        Directory.SetCurrentDirectory(AppDomain.CurrentDomain.BaseDirectory);
        try
        {
            try { using (var parent = Process.GetProcessById(int.Parse(args[0])))
                if (!parent.WaitForExit(30000)) throw new IOException("Player still running."); }
            catch (ArgumentException) { }
            using (File.Open("EfpGate", FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Cleanup();
                if (args[1] != "recover")
                {
                    Directory.CreateDirectory(Work);
                    File.WriteAllText(Work + "/owned", "EFP");
                    try { Apply(args[1], new Version(args[2])); }
                    finally { Cleanup(); File.Delete(Zip); }
                }
            }
        }
        catch (Exception e)
        {
            try { File.Delete(Zip); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            MessageBox.Show("更新未完成，请关闭所有播放器后重试。\nUpdate incomplete. Close all players and retry.\n" + e.Message, "EddieFlashPlayer");
            if (Directory.Exists(Work)) return;
        }
        try { Process.Start(new ProcessStartInfo(Path.GetFullPath(App)) { UseShellExecute = false }); }
        catch (Exception e) { MessageBox.Show(e.Message, "EddieFlashPlayer"); }
    }
}
