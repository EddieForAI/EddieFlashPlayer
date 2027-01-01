using System.Windows;
using System.Windows.Controls;
using MpvNet.Windows.UI;
using System.Windows.Threading;

namespace MpvNet.Windows.WPF;

public partial class AudioOutputsControl : UserControl, ISettingControl
{
    readonly List<Func<AudioRoute?>> rows = [];
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };

    public Setting Setting { get; }
    public bool Contains(string text) => "多音频输出 采样率 源码透传 双声道 PCM WASAPI multi-audio".Contains(text, StringComparison.OrdinalIgnoreCase);
    bool populated;

    public AudioOutputsControl(string? directory)
    {
        Setting = new StringSetting { Directory = directory, Name = "multi-audio" };
        InitializeComponent();
        timer.Tick += (_, _) => UpdateStatus();
        Details.IsVisibleChanged += (_, _) =>
        {
            if (Details.IsVisible)
            {
                if (!populated) Populate(MultiAudio.Options.Routes);
                UpdateStatus();
                timer.Start();
            }
            else timer.Stop();
        };
        Unloaded += (_, _) => timer.Stop();
        EnabledBox.IsChecked = MultiAudio.Options.Enabled;
    }

    void ToggleDetails(object sender, RoutedEventArgs e) =>
        Details.Visibility = EnabledBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

    void UpdateStatus()
    {
        Status.Text = MultiAudio.Status;
        Status.Visibility = Status.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void LayoutDevices(object sender, SizeChangedEventArgs e) => ArrangeRows();

    void ArrangeRows()
    {
        bool narrow = Devices.ActualWidth < 510;
        Columns.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        foreach (var grid in Devices.Children.OfType<Grid>())
        {
            grid.ColumnDefinitions[0].Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            grid.ColumnDefinitions[1].Width = narrow ? new GridLength(1, GridUnitType.Star) : new GridLength(158);
            grid.ColumnDefinitions[2].Width = narrow ? new GridLength(1, GridUnitType.Star) : new GridLength(136);
            foreach (FrameworkElement child in grid.Children)
            {
                if (child is CheckBox)
                {
                    Grid.SetColumnSpan(child, narrow ? 3 : 1);
                    child.Margin = narrow ? new Thickness(0,6,0,6) : new Thickness(0,0,10,0);
                }
                else Grid.SetRow(child, narrow ? 1 : 0);
            }
        }
    }

    AudioRoute[] Selected() => rows.Select(get => get()).OfType<AudioRoute>().ToArray();
    void Refresh(object sender, RoutedEventArgs e) => Populate(Selected());

    void Populate(AudioRoute[] selected)
    {
        var devices = AudioRoute.Devices(Player.GetPropertyString("audio-device-list"));
        populated = true;
        Devices.Children.Clear();
        rows.Clear();
        foreach (var id in devices.Keys.Union(selected.Select(s => s.Id)))
        {
            var saved = selected.FirstOrDefault(s => s.Id == id);
            bool online = devices.TryGetValue(id, out string? label);
            string name = label ?? saved!.Name;
            var row = new Grid { Margin = new Thickness(0,4,0,4) };
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(158) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(136) });
            var check = new CheckBox { Content = new TextBlock { Text = (online ? "" : "离线 · ") + name,
                TextWrapping = TextWrapping.Wrap, LineHeight = 20, Foreground = Theme.Current!.Foreground },
                ToolTip = new TextBlock { Text = name + "\n" + id, MaxWidth = 440, TextWrapping = TextWrapping.Wrap }, IsChecked = saved != null, Margin = new Thickness(0,0,10,0), VerticalAlignment = VerticalAlignment.Center };
            var mode = new ComboBox { ItemsSource = new[] { "双声道 PCM", "源码透传" }, SelectedIndex = saved?.Bitstream == true ? 1 : 0 };
            var rate = new ComboBox { ItemsSource = AudioRoute.Rates.Select(n => n == 0 ? "系统共享" : n + " Hz").ToArray(),
                SelectedIndex = Array.IndexOf(AudioRoute.Rates, saved?.Rate ?? 0) };
            var source = new TextBlock { Text = "跟随源码", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10,0,0,0) };
            Grid.SetColumn(source, 2);
            row.Children.Add(source);
            void Toggle()
            {
                mode.IsEnabled = check.IsChecked == true;
                rate.IsEnabled = mode.IsEnabled && mode.SelectedIndex == 0;
                source.Visibility = mode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
                rate.Visibility = mode.SelectedIndex == 0 ? Visibility.Visible : Visibility.Hidden;
            }
            check.Checked += (_, _) => Toggle();
            check.Unchecked += (_, _) => Toggle();
            mode.SelectionChanged += (_, _) => Toggle();
            row.Children.Add(check);
            foreach (var box in new[] { mode, rate })
            {
                box.Margin = new Thickness(0,0,box == mode ? 12 : 0,0);
                box.MinWidth = 0;
                box.Foreground = Theme.Current!.Foreground;
                box.Background = Theme.Current.Background;
                box.MaxDropDownHeight = 300;
                box.Height = 30;
                box.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(box, box == mode ? 1 : 2);
                row.Children.Add(box);
            }
            Devices.Children.Add(row);
            Toggle();
            rows.Add(() => check.IsChecked == true ?
                new AudioRoute(id, name, mode.SelectedIndex == 1, AudioRoute.Rates[rate.SelectedIndex]) : null);
        }
        ArrangeRows();
        if (rows.Count == 0) Devices.Children.Add(new TextBlock { Text = "未发现 WASAPI 音频设备，请连接设备后刷新。" });
    }

    internal bool TrySave(Window owner)
    {
        if (!populated) return true;
        var value = new AudioOutputs(EnabledBox.IsChecked == true, Selected());
        var current = MultiAudio.Options;
        if (value.Enabled == current.Enabled && value.Routes.SequenceEqual(current.Routes)) return true;
        if (!value.Valid) { MessageBox.Show(owner, "请至少选择两个不同的音频设备，或关闭多音频输出。"); return false; }
        try { MultiAudio.Save(value); return true; }
        catch (Exception ex) { MessageBox.Show(owner, ex.Message); return false; }
    }
}
