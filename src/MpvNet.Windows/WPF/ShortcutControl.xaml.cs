using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace MpvNet.Windows.WPF;

public partial class ShortcutControl : UserControl, ISettingControl
{
    public Setting Setting { get; } = new StringSetting { Directory = "快捷键", Name = "shortcuts" };
    public bool Contains(string text) => "快捷键 热键 shortcuts".Contains(text, StringComparison.OrdinalIgnoreCase);
    record Row(string Name, string Command, string Key)
    {
        public string Display => Key.Length == 0 ? "未绑定" : Shortcuts.Display(Key);
    }
    string recorded = "";

    public ShortcutControl()
    {
        InitializeComponent();
        Refresh();
    }

    void FilterChanged(object sender, TextChangedEventArgs e) => Refresh();
    void FocusRecord(object sender, MouseButtonEventArgs e) => Record.Focus();
    void Refresh(string? select = null)
    {
        if (Actions == null) return;
        var map = Shortcuts.Active;
        var rows = new List<Row>();
        string term = Filter.Text.Trim();
        foreach (var (command,name) in Shortcuts.Labels)
        {
            foreach (var key in map.Where(x => x.Value == command).Select(x => x.Key).DefaultIfEmpty(""))
            {
                var row = new Row(name,command,key);
                if ((name + " " + row.Display + " " + key).Contains(term, StringComparison.OrdinalIgnoreCase))
                    rows.Add(row);
            }
        }
        Actions.ItemsSource = rows;
        if (select != null && rows.FirstOrDefault(r => r.Command == select) is { } item)
        {
            Actions.SelectedItem = item;
            Actions.ScrollIntoView(item);
        }
        if (recorded.Length > 0) Describe();
    }

    void Describe()
    {
        Record.Text = Shortcuts.Display(recorded);
        Usage.Text = Shortcuts.Active.TryGetValue(recorded, out string? command) ?
            "当前用途  " + Shortcuts.Labels.GetValueOrDefault(command, command) : "当前未绑定";
    }

    void Capture(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key switch { Key.System => e.SystemKey, Key.ImeProcessed => e.ImeProcessedKey, _ => e.Key };
        var mods = Keyboard.Modifiers;
        if (key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        bool shift = mods.HasFlag(ModifierKeys.Shift);
        string value = key switch
        {
            >= Key.A and <= Key.Z => key.ToString().ToLowerInvariant(),
            >= Key.D0 and <= Key.D9 => ((int)key - (int)Key.D0).ToString(),
            >= Key.NumPad0 and <= Key.NumPad9 => "KP" + ((int)key - (int)Key.NumPad0),
            >= Key.F1 and <= Key.F24 => key.ToString(),
            Key.Add => "KP_ADD", Key.Subtract => "KP_SUBTRACT", Key.Multiply => "KP_MULTIPLY",
            Key.Divide => "KP_DIVIDE", Key.Decimal => "KP_DEC",
            Key.PageUp => "PGUP", Key.PageDown => "PGDWN", Key.Back => "BS", Key.Escape => "ESC",
            Key.Delete => "DEL", Key.Insert => "INS", Key.Enter => "ENTER",
            Key.Space or Key.Home or Key.End or Key.Tab or Key.Left or Key.Right or Key.Up or Key.Down => key.ToString(),
            Key.OemPlus => "=", Key.OemMinus => "-", Key.OemComma => ",", Key.OemPeriod => ".",
            Key.OemOpenBrackets => "[", Key.OemCloseBrackets => "]", Key.OemPipe => "\\",
            Key.OemSemicolon => ";", Key.OemQuotes => "'", Key.OemQuestion => "/", Key.OemTilde => "~",
            _ => ""
        };
        if (value == "") { Usage.Text = "此键无法绑定"; recorded = Record.Text = ""; return; }
        if (shift && value.Length == 1 && "0123456789=-,.[]\\;'/".IndexOf(value) is int i && i >= 0)
        {
            value = ")!@#$%^&*(+_<> {}|:\"?".Replace(" ", "")[i].ToString();
            if (value == "#") value = "SHARP";
            shift = false;
        }
        recorded = Shortcuts.Normalize((mods.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") +
            (mods.HasFlag(ModifierKeys.Alt) ? "Alt+" : "") + (shift ? "Shift+" : "") + value);
        Describe();
    }

    bool Confirm(string text) => MessageBox.Show(Window.GetWindow(this), text, "快捷键", MessageBoxButton.YesNo,
        MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    void Commit(Dictionary<string,string> map, string? select = null)
    {
        try { Shortcuts.Apply(map); Refresh(select); }
        catch (Exception ex) { MessageBox.Show(Window.GetWindow(this), ex.Message); }
    }

    void Edit(bool replace, bool remove = false)
    {
        if (Actions.SelectedItem is not Row row) { Usage.Text = "请先选择下方功能"; return; }
        if (!remove && recorded == "") { Record.Focus(); Usage.Text = "请按下要绑定的快捷键"; return; }
        var map = new Dictionary<string,string>(Shortcuts.Overrides);
        if (!remove && Shortcuts.Active.TryGetValue(recorded, out var other) && other != row.Command &&
            !Confirm($"{Record.Text} 已用于「{Shortcuts.Labels[other]}」。改为「{row.Name}」？")) return;
        if (replace && row.Key.Length > 0) map[row.Key] = "";
        if (!remove) map[recorded] = row.Command;
        Commit(map, row.Command);
    }

    void AddKey(object s, RoutedEventArgs e) => Edit(false);
    void ReplaceKey(object s, RoutedEventArgs e) => Edit(true);
    void RemoveKey(object s, RoutedEventArgs e) => Edit(true, true);
    void ResetOne(object s, RoutedEventArgs e)
    {
        if (Actions.SelectedItem is not Row row) return;
        var map = new Dictionary<string,string>(Shortcuts.Overrides);
        foreach (var (k,v) in Shortcuts.Overrides)
        {
            if (Shortcuts.Original.GetValueOrDefault(k) == row.Command)
            {
                if (v != "" && v != row.Command && !Confirm($"恢复 {k} 将替换「{Shortcuts.Labels[v]}」，继续？")) return;
                map.Remove(k);
            }
            else if (v == row.Command) map.Remove(k);
        }
        Commit(map,row.Command);
    }
    void ResetAll(object s, RoutedEventArgs e)
    {
        if (Confirm("清除本页所有改动并恢复原有快捷键？")) Commit(new());
    }
    void Export(object s, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "快捷键配置|*.json", FileName = "EddieFlashPlayer-shortcuts.json" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try { File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(Shortcuts.Overrides, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception ex) { MessageBox.Show(Window.GetWindow(this), ex.Message); }
    }
    void Import(object s, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "快捷键配置|*.json" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            var map = Shortcuts.Read(dialog.FileName);
            if (Confirm($"导入 {map.Count} 项快捷键调整并覆盖本页设置？")) Commit(map);
        }
        catch (Exception ex) { MessageBox.Show(Window.GetWindow(this), ex.Message); }
    }
}
