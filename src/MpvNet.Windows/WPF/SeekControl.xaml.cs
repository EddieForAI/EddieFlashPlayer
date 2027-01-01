using System.Windows;
using System.Windows.Controls;
using MpvNet.Windows.UI;

namespace MpvNet.Windows.WPF;

public partial class SeekControl : UserControl, ISettingControl
{
    public Setting Setting { get; } = new StringSetting { Directory = "播放/时间跨度", Name = "seek-steps" };
    public bool Contains(string text) => "时间跨度 自动定位 百分比 快进 快退 关键帧 seek".Contains(text, StringComparison.OrdinalIgnoreCase);
    readonly List<TextBox> inputs = [];
    readonly List<TextBlock> titles = [];
    readonly SeekPreferences initial = PlaybackOptions.Current;

    public SeekControl()
    {
        InitializeComponent();
        for (int i = 1; i <= 3; i++)
        {
            int step = i;
            var row = new WrapPanel { Margin = new Thickness(0,5,0,5) };
            var title = new TextBlock { Width = 213, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            var field = new TextBox { Width = 68, Text = initial.Span(i).ToString(), Foreground = Theme.Current!.Foreground, Background = Theme.Current.Background };
            var reset = new Button { Content = "默认值", Height = 26, Width = 72 };
            reset.Click += (_, _) => field.Text = new SeekPreferences().Span(step).ToString();
            titles.Add(title);
            inputs.Add(field);
            row.Children.Add(title);
            row.Children.Add(field);
            row.Children.Add(new TextBlock { Text = "秒", Margin = new Thickness(9,4,18,0) });
            row.Children.Add(reset);
            Steps.Children.Add(row);
        }
        EnabledBox.IsChecked = initial.Enabled;
        ByTime.IsChecked = !initial.Percent;
        ByPercent.IsChecked = initial.Percent;
        Seconds.Text = initial.Seconds.ToString();
        Percent.Text = initial.Percentage.ToString();
        foreach (var field in new[] { Seconds, Percent })
        {
            field.Foreground = Theme.Current!.Foreground;
            field.Background = Theme.Current.Background;
        }
        IsVisibleChanged += (_, _) => UpdateLabels();
        UpdateLabels();
    }

    internal void UpdateLabels()
    {
        var active = Shortcuts.Active;
        string Keys(string suffix) => string.Join(" / ", active.Where(p => p.Value.EndsWith("mpvnet " + suffix)).Select(p => Shortcuts.Display(p.Key)));
        string[] names = ["小幅", "中幅", "大幅"];
        for (int i = 1; i <= 3; i++)
            titles[i-1].Text = names[i-1] + "   " + Keys("span -" + i) + "  /  " + Keys("span " + i);
        Hint.Text = "仅影响后续打开的文件，重启后保留。切换键  " + (Keys("toggle-start") is { Length: > 0 } key ? key : "未绑定");
    }

    internal void Save()
    {
        if (!int.TryParse(Seconds.Text, out var seconds) || seconds < 0)
        {
            if (EnabledBox.IsChecked == true && ByTime.IsChecked == true) throw new FormatException("请填写非负整数秒。");
            seconds = initial.Seconds;
        }
        if (!double.TryParse(Percent.Text, out var percent) || !(percent >= 0 && percent < 100))
        {
            if (EnabledBox.IsChecked == true && ByPercent.IsChecked == true) throw new FormatException("百分比应在 0 到 100 之间，不含 100。");
            percent = initial.Percentage;
        }
        var steps = inputs.Select(x => int.TryParse(x.Text, out int n) && n > 0 ? n :
            throw new FormatException("时间跨度必须为正整数秒。")).ToArray();
        var value = new SeekPreferences(steps[0],steps[1],steps[2],EnabledBox.IsChecked == true,ByPercent.IsChecked == true,seconds,percent);
        if (value != initial) PlaybackOptions.Save(value);
    }
}
