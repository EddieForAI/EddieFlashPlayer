using System.Text.Json;
using MpvNet.Windows.WinForms;

namespace MpvNet.Windows;

// 仅持久化相对默认表和现有 input.conf 的覆盖项。导入时只接受本机已知的指令。
internal static class Shortcuts
{
    static string Config => Path.Combine(Player.ConfigFolder, "shortcuts.json");
    internal static Dictionary<string,string> Overrides = new();
    internal static Dictionary<string,string> Original = new();
    internal static Dictionary<string,string> Labels = new();
    internal static Dictionary<string,string> Active => Merge(Overrides);

    internal static string Display(string key)
    {
        string val = key[(key.LastIndexOf('+') + 1)..];
        if (val.Length == 1 && char.IsAsciiLetter(val[0]))
            return key[..^1] + (char.IsUpper(val[0]) ? "Shift+" : "") + val.ToUpperInvariant();
        return key.Replace("KP_", "NumPad ").Replace("KP", "NumPad ").Replace("LEFT","←").Replace("RIGHT","→")
            .Replace("UP","↑").Replace("DOWN","↓").Replace("PG↑","PageUp").Replace("PGDWN","PageDown");
    }

    internal static string Normalize(string key)
    {
        bool ctrl = false, alt = false, shift = false;
        while (key.IndexOf('+') > 0)
        {
            int pos = key.IndexOf('+');
            switch (key[..pos].ToLowerInvariant())
            {
                case "ctrl": ctrl = true; break;
                case "alt": alt = true; break;
                case "shift": shift = true; break;
                default: return key;
            }
            key = key[(pos + 1)..];
        }
        if (key.Length > 1 && !key.Contains('-')) key = key.ToUpperInvariant();
        if (shift && key.Length == 1 && char.IsLetter(key[0])) { key = key.ToUpperInvariant(); shift = false; }
        return (ctrl ? "Ctrl+" : "") + (alt ? "Alt+" : "") + (shift ? "Shift+" : "") + key;
    }

    internal static Dictionary<string,string> Merge(Dictionary<string,string> changes)
    {
        var map = new Dictionary<string,string>(Original);
        foreach (var (key, command) in changes)
            if (command == "") map.Remove(key); else map[key] = command;
        return map;
    }

    internal static void Start()
    {
        var entries = InputHelp.GetDefaults().Concat(InputHelp.Parse(App.InputConf.GetContent()));
        foreach (var b in entries)
        {
            if (b.Command == "" || b.Command == "ignore") continue;
            if (!Labels.TryGetValue(b.Command, out var label) || label == b.Command)
                Labels[b.Command] = string.IsNullOrWhiteSpace(b.Comment) ? b.Command : b.Comment;
        }
        foreach (var b in InputHelp.Parse(App.InputConf.GetContent()))
        {
            string key = Normalize(b.Input);
            if (key.Length == 0 || key.Contains("MBTN") || key.Contains("WHEEL")) continue;
            if (b.Command == "ignore") Original.Remove(key);
            else if (b.Command != "") Original[key] = b.Command;
        }
        try { if (File.Exists(Config)) Apply(Read(Config), false); }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    internal static Dictionary<string,string> Read(string path)
    {
        var values = JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(path)) ?? throw new InvalidDataException();
        foreach (var (key, command) in values)
            if (command == null || (command != "" && !Labels.ContainsKey(command)) ||
                key.Length == 0 || key.Length > 64 || key.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '#') ||
                Normalize(key) != key || key.Contains("MBTN") || key.Contains("WHEEL"))
                throw new InvalidDataException("快捷键配置包含无效的按键或本机不存在的功能：" + key);
        return values;
    }

    internal static void Apply(Dictionary<string,string> values, bool save = true)
    {
        if (save)
        {
            File.WriteAllText(Config + ".tmp", JsonSerializer.Serialize(values));
            File.Move(Config + ".tmp", Config, true);
        }
        string lines = string.Join("\n", values.Select(p => p.Key + " " + (p.Value == "" ? "ignore" : p.Value)));
        Player.CommandV("disable-section", "efp-keys");
        Player.CommandV("define-section", "efp-keys", lines, "force");
        if (lines.Length > 0) Player.CommandV("enable-section", "efp-keys");
        Overrides = new(values);
        if (save) MainForm.Instance?.InitAndBuildContextMenu();
    }
}
