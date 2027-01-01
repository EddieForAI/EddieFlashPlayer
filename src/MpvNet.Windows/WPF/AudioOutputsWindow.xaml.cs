using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace MpvNet.Windows.WPF;

public partial class AudioOutputsWindow : Window
{
    readonly List<Func<AudioRoute?>> rows = [];
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };

    public AudioOutputsWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => WinForms.MainForm.ApplyCaption(new System.Windows.Interop.WindowInteropHelper(this).Handle, true);
        EnabledBox.IsChecked = MultiAudio.Options.Enabled;
        Populate(MultiAudio.Options.Routes);
        timer.Tick += (_, _) => UpdateStatus();
        Closed += (_, _) => timer.Stop();
        timer.Start();
        UpdateStatus();
    }

    void UpdateStatus() => Status.Text = MultiAudio.Status.Length > 0 ? MultiAudio.Status :
        "共享模式使用系统混音采样率。设备不支持所选格式时，该路停止输出。";

    AudioRoute[] Selected() => rows.Select(get => get()).OfType<AudioRoute>().ToArray();
    void Refresh(object sender, RoutedEventArgs e) => Populate(Selected());

    void Populate(AudioRoute[] selected)
    {
        var devices = AudioRoute.Devices(Player.GetPropertyString("audio-device-list"));
        Devices.Children.Clear();
        rows.Clear();
        foreach (var id in devices.Keys.Union(selected.Select(s => s.Id)))
        {
            var saved = selected.FirstOrDefault(s => s.Id == id);
            bool online = devices.TryGetValue(id, out string? label);
            string name = label ?? saved!.Name;
            var row = new Grid { Background = new SolidColorBrush(Color.FromRgb(32,38,49)), Margin = new Thickness(0,0,0,6) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(148) });
            var check = new CheckBox { Content = new TextBlock { Text = (online ? "" : "离线 · ") + name,
                TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brushes.WhiteSmoke },
                ToolTip = name + "\n" + id, IsChecked = saved != null, Margin = new Thickness(12,12,6,12), VerticalAlignment = VerticalAlignment.Center };
            var mode = new ComboBox { ItemsSource = new[] { "双声道 PCM", "源码透传" }, SelectedIndex = saved?.Bitstream == true ? 1 : 0 };
            var rate = new ComboBox { ItemsSource = AudioRoute.Rates.Select(n => n == 0 ? "系统共享" : n + " Hz").ToArray(),
                SelectedIndex = Array.IndexOf(AudioRoute.Rates, saved?.Rate ?? 0) };
            void Toggle()
            {
                mode.IsEnabled = check.IsChecked == true;
                rate.IsEnabled = mode.IsEnabled && mode.SelectedIndex == 0;
            }
            check.Click += (_, _) => Toggle();
            mode.SelectionChanged += (_, _) => Toggle();
            row.Children.Add(check);
            foreach (var box in new[] { mode, rate })
            {
                box.Margin = new Thickness(0,10,12,10);
                box.MinHeight = 30;
                Grid.SetColumn(box, box == mode ? 1 : 2);
                row.Children.Add(box);
            }
            Devices.Children.Add(row);
            Toggle();
            rows.Add(() => check.IsChecked == true ?
                new AudioRoute(id, name, mode.SelectedIndex == 1, AudioRoute.Rates[rate.SelectedIndex]) : null);
        }
        if (rows.Count == 0) Devices.Children.Add(new TextBlock { Text = "未发现 WASAPI 音频设备，请连接设备后刷新。" });
    }

    void Save(object sender, RoutedEventArgs e)
    {
        var value = new AudioOutputs(EnabledBox.IsChecked == true, Selected());
        if (!value.Valid) { MessageBox.Show(this, "请至少选择两个不同的音频设备。"); return; }
        try { MultiAudio.Save(value); DialogResult = true; }
        catch (Exception ex) { MessageBox.Show(this, ex.Message); }
    }
}
