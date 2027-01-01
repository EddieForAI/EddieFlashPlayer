// Modified by EddieForAI for EddieFlashPlayer on 2027-01-01.

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

using CommunityToolkit.Mvvm.Input;

using MpvNet.Help;
using MpvNet.Windows.UI;
using MpvNet.Windows.WPF.Controls;
using MpvNet.Windows.WPF.ViewModels;

namespace MpvNet.Windows.WPF;

public partial class ConfWindow : Window, INotifyPropertyChanged
{
    List<Setting> _settings = Conf.LoadConf(Properties.Resources.editor_conf.TrimEnd());
    List<ConfItem> _confItems = new List<ConfItem>();
    string _initialContent;
    string _themeConf = GetThemeConf();
    string? _searchText;
    List<NodeViewModel>? _nodes;
    bool _shown;
    int _useSpace;
    int _useNoSpace;

    public event PropertyChangedEventHandler? PropertyChanged;

    AudioOutputsControl? audioOutputs;
    readonly SeekControl seekControl = new();
    readonly ShortcutControl shortcutControl = new();

    public void SelectShortcuts() => SearchText = "快捷键:";

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel)
        {
            try { seekControl.Save(); }
            catch (Exception error)
            {
                e.Cancel = true;
                SearchText = "播放/时间跨度:";
                MessageBox.Show(this, error.Message);
            }
        }
        if (!e.Cancel && audioOutputs != null && !audioOutputs.TrySave(this))
        {
            e.Cancel = true;
            SearchText = audioOutputs.Setting.Directory + ":";
            audioOutputs.BringIntoView();
        }
    }

    public ConfWindow()
    {
        InitializeComponent();
        DataContext = this;

        // V0.5.2-R1 需求1：配置编辑器界面外壳中文化（gettext 机制，保留多语言切换）
        Title = _("Config Editor");
        SearchControl.HintText = _("Find a setting (Ctrl+F)");
        MenuTextBlock.Text = _("Menu");
        LocalizeContextMenu();

        LoadConf(Player.ConfPath);
        LoadConf(App.ConfPath);
        LoadLibplaceboConf();
        LoadSettings();
        foreach (var control in new UserControl[] { seekControl, shortcutControl })
        {
            FilterStrings.Add(((ISettingControl)control).Setting.Directory!);
            control.Visibility = Visibility.Collapsed;
            MainStackPanel.Children.Add(control);
        }
        _initialContent = GetCompareString();

        if (string.IsNullOrEmpty(App.Settings.ConfigEditorSearch))
            SearchText = FilterStrings.Count > 0 ? FilterStrings[0] + ":" : "";
        else
            SearchText = MapLegacyFilter(App.Settings.ConfigEditorSearch);

        foreach (var node in Nodes)
            SelectNodeFromSearchText(node);

        foreach (var node in Nodes)
            node.IsExpanded = true;
    }

    // V0.5.2-R1：旧版英文分类名 → 中文分类名（配置界面中文化后兼容历史搜索值）
    static readonly Dictionary<string, string> LegacyDirectoryMap = new()
    {
        ["General"] = "常规",
        ["Video"] = "视频",
        ["Video/Render Options"] = "视频/渲染选项",
        ["Video/Render Options/Scaling"] = "视频/渲染选项/缩放",
        ["Video/libplacebo"] = "视频/libplacebo",
        ["Video/libplacebo/Color Adjustment"] = "视频/libplacebo/色彩调整",
        ["Video/libplacebo/Color Mapping"] = "视频/libplacebo/色彩映射",
        ["Video/libplacebo/Debanding"] = "视频/libplacebo/去色带",
        ["Video/libplacebo/HDR Peak Detection"] = "视频/libplacebo/HDR 峰值检测",
        ["Video/libplacebo/Scaling"] = "视频/libplacebo/缩放",
        ["Video/libplacebo/Sigmoidization"] = "视频/libplacebo/S 形曲线",
        ["Video/Screenshot"] = "视频/截图",
        ["Audio"] = "音频",
        ["Subtitle"] = "字幕",
        ["Window"] = "窗口",
        ["Playback"] = "播放",
        ["Program Behavior"] = "程序行为",
        ["Input"] = "输入",
        ["Appearance"] = "外观",
        ["Cache"] = "缓存",
        ["Demuxer"] = "解封装",
    };

    string MapLegacyFilter(string saved)
    {
        if (saved.EndsWith(":"))
        {
            string baseName = saved[..^1];

            if (FilterStrings.Contains(baseName))
                return saved;

            if (LegacyDirectoryMap.TryGetValue(baseName, out string? mapped) &&
                FilterStrings.Contains(mapped))
                return mapped + ":";
        }

        return FilterStrings.Count > 0 ? FilterStrings[0] + ":" : saved;
    }

    void LocalizeContextMenu()
    {
        string[] headers =
        {
            _("Show EddieFlashPlayer options"),
            _("Preview mpv.conf"),
            _("Preview mpvnet.conf"),
            _("Show mpv manual"),
            _("Show mpv.net manual"),
        };

        int index = 0;

        foreach (var item in MainContextMenu.Items.OfType<System.Windows.Controls.MenuItem>())
            if (index < headers.Length)
                item.Header = headers[index++];
    }

    public ObservableCollection<string> FilterStrings { get; } = new();

    public Theme? Theme => Theme.Current;

    public string SearchText
    {
        get => _searchText ?? "";
        set
        {
            _searchText = value;
            SearchTextChanged();
            OnPropertyChanged();
        }
    }

    public List<NodeViewModel> Nodes
    {
        get
        {
            if (_nodes == null)
            {
                var rootNode = new TreeNode();

                foreach (Setting setting in _settings)
                    AddNode(rootNode.Children, setting.Directory!);

                AddNode(rootNode.Children, "播放/时间跨度");
                AddNode(rootNode.Children, "快捷键");
                _nodes = new NodeViewModel(rootNode).Children;
            }

            return _nodes;
        }
    }

    public static TreeNode? AddNode(IList<TreeNode> nodes, string path)
    {
        if (string.IsNullOrEmpty(path))
            return null;

        string[] parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);

        for (int x = 0; x < parts.Length; x++)
        {
            bool found = false;
 
            foreach (var node in nodes)
            {
                if (x < parts.Length - 1)
                {
                    if (node.Name == parts[x])
                    {
                        found = true;
                        nodes = node.Children;
                    }
                }
                else if (x == parts.Length - 1 && node.Name == parts[x])
                {
                    found = true;
                }
            }

            if (!found)
            {
                if (x == parts.Length - 1)
                {
                    var item = new TreeNode() { Name = parts[x] };
                    nodes?.Add(item);
                    return item;
                }
            }
        }

        return null;
    }

    void LoadSettings()
    {
        foreach (Setting setting in _settings)
        {
            setting.StartValue = setting.Value;

            if (!FilterStrings.Contains(setting.Directory!))
                FilterStrings.Add(setting.Directory!);

            foreach (ConfItem item in _confItems)
            {
                if (setting.Name == item.Name &&
                    setting.File == item.File &&
                    item.Section == "" && !item.IsSectionItem)
                {
                    setting.Value = item.Value;
                    setting.StartValue = setting.Value;
                    setting.ConfItem = item;
                    item.SettingBase = setting;
                }
            }

            if (setting.Name == "audio-device")
            {
                audioOutputs = new AudioOutputsControl(setting.Directory) { Visibility = Visibility.Collapsed };
                MainStackPanel.Children.Add(audioOutputs);
            }

            switch (setting)
            {
                case StringSetting s:
                    MainStackPanel.Children.Add(new StringSettingControl(s) { Visibility = Visibility.Collapsed });
                    break;
                case OptionSetting s:
                    if (s.Options.Count > 3)
                        MainStackPanel.Children.Add(new ComboBoxSettingControl(s) { Visibility = Visibility.Collapsed });
                    else
                        MainStackPanel.Children.Add(new OptionSettingControl(s) { Visibility = Visibility.Collapsed });
                    break;
            }
        }
    }

    static string GetThemeConf() => Theme.DarkMode + App.DarkTheme + App.LightTheme;

    string GetCompareString() => string.Join("", _settings.Select(item => item.Name + item.Value).ToArray());

    void LoadConf(string file)
    {
        if (!File.Exists(file))
            return;

        string comment = "";
        string section = "";

        bool isSectionItem = false;

        foreach (string it in File.ReadAllLines(file))
        {
            string line = it.Trim();

            if (line.StartsWith("-"))
                line = line.TrimStart('-');

            if (line == "")
                comment += "\r\n";
            else if (line.StartsWith("#"))
                comment += line.Trim() + "\r\n";
            else if (line.StartsWith("[") && line.Contains(']'))
            {
                if (!isSectionItem && comment != "" && comment != "\r\n")
                    _confItems.Add(new ConfItem() {
                        Comment = comment, File = Path.GetFileNameWithoutExtension(file)});

                section = line.Substring(0, line.IndexOf("]") + 1);
                comment = "";
                isSectionItem = true;
            }
            else if (line.Contains('=') || Regex.Match(line, "^[\\w-]+$").Success)
            {
                if (!line.Contains('='))
                {
                    if (line.StartsWith("no-"))
                    {
                        line = line.Substring(3);
                        line += "=no";
                    }
                    else
                        line += "=yes";
                }

                if (line.Contains(" =") || line.Contains("= "))
                    _useSpace += 1;
                else
                    _useNoSpace += 1;

                ConfItem item = new();
                item.File = Path.GetFileNameWithoutExtension(file);
                item.IsSectionItem = isSectionItem;
                item.Comment = comment;
                comment = "";
                item.Section = section;
                section = "";

                if (line.Contains('#') && !line.Contains('\'') && !line.Contains('"'))
                {
                    item.LineComment = line.Substring(line.IndexOf("#")).Trim();
                    line = line.Substring(0, line.IndexOf("#")).Trim();
                }

                int pos = line.IndexOf("=");
                string left = line.Substring(0, pos).Trim().ToLower().TrimStart('-');
                string right = line.Substring(pos + 1).Trim();
                
                if (right.StartsWith('\'') && right.EndsWith('\''))
                    right = right.Trim('\'');

                if (right.StartsWith('"') && right.EndsWith('"'))
                    right = right.Trim('"');

                if (left == "fs")
                    left = "fullscreen";

                if (left == "loop")
                    left = "loop-file";

                item.Name = left;
                item.Value = right;
                _confItems.Add(item);
            }
        }
    }

    string GetKeyValueContent(string filename)
    {
        List<string> pairs = new();

        foreach (Setting setting in _settings)
        {
            if (filename != setting.File)
                continue;

            if ((setting.Value ?? "") != setting.Default)
                pairs.Add(setting.Name + "=" + EscapeValue(setting.Value!));
        }

        return string.Join(',', pairs);
    }

    void LoadLibplaceboConf()
    {
        foreach (ConfItem item in _confItems.ToArray())
            if (item.Name == "libplacebo-opts")
                LoadKeyValueList(item.Value, "libplacebo");
    }

    void LoadKeyValueList(string options, string file)
    {
        string[] optionStrings = options.Split(",", StringSplitOptions.RemoveEmptyEntries);

        foreach (string pair in optionStrings)
        {
            if (!pair.Contains('='))
                continue;

            int pos = pair.IndexOf("=");
            string left = pair.Substring(0, pos).Trim().ToLower();
            string right = pair.Substring(pos + 1).Trim();

            ConfItem item = new();
            item.Name = left;
            item.Value = right;
            item.File = file;
            _confItems.Add(item);
        }
    }

    string EscapeValue(string value)
    {
        if (value.Contains('\''))
            return '"' + value + '"';

        if (value.Contains('"'))
            return '\'' + value + '\'';

        if (value.Contains('"') || value.Contains('#') || value.StartsWith("%") ||
            value.StartsWith(" ") || value.EndsWith(" "))
        {
            return '\'' + value + '\'';
        }

        return value;
    }

    string GetContent(string filename)
    {
        StringBuilder sb = new StringBuilder();
        List<string> namesWritten = new List<string>();
        string equalString = _useSpace > _useNoSpace ? " = " : "=";

        foreach (ConfItem item in _confItems)
        {
            if (filename != item.File || item.Section != "" || item.IsSectionItem)
                continue;

            if (item.Comment != "")
                sb.Append(item.Comment);

            if (item.SettingBase == null)
            {
                if (item.Name != "")
                {
                    sb.Append(item.Name + equalString + EscapeValue(item.Value));

                    if (item.LineComment != "")
                        sb.Append(" " + item.LineComment);

                    sb.AppendLine();
                    namesWritten.Add(item.Name);
                }
            }
            else if ((item.SettingBase.Value ?? "") != item.SettingBase.Default)
            {
                sb.Append(item.Name + equalString + EscapeValue(item.SettingBase.Value!));

                if (item.LineComment != "")
                    sb.Append(" " + item.LineComment);

                sb.AppendLine();
                namesWritten.Add(item.Name);
            }
        }

        foreach (Setting setting in _settings)
        {
            if (filename != setting.File || namesWritten.Contains(setting.Name!))
                continue;

            if ((setting.Value ?? "") != setting.Default)
                sb.AppendLine(setting.Name + equalString + EscapeValue(setting.Value!));
        }

        foreach (ConfItem item in _confItems)
        {
            if (filename != item.File || (item.Section == "" && !item.IsSectionItem))
                continue;

            if (item.Section != "")
            {
                if (!sb.ToString().EndsWith("\r\n\r\n"))
                    sb.AppendLine();

                sb.AppendLine(item.Section);
            }

            if (item.Comment != "")
                sb.Append(item.Comment);

            sb.Append(item.Name + equalString + EscapeValue(item.Value));

            if (item.LineComment != "")
                sb.Append(" " + item.LineComment);

            sb.AppendLine();
            namesWritten.Add(item.Name);
        }

        return "\r\n" + sb.ToString().Trim() + "\r\n";
    }

    void SearchTextChanged()
    {
        string activeFilter = "";

        foreach (string i in FilterStrings)
            if (SearchText == i + ":")
                activeFilter = i;

        if (activeFilter == "")
        {
            foreach (UIElement i in MainStackPanel.Children)
                if ((i as ISettingControl)!.Contains(SearchText) && SearchText.Length > 1)
                    i.Visibility = Visibility.Visible;
                else
                    i.Visibility = Visibility.Collapsed;

            foreach (var node in Nodes)
                UnselectNode(node);
        }
        else
            foreach (UIElement i in MainStackPanel.Children)
                if ((i as ISettingControl)!.Setting.Directory == activeFilter)
                    i.Visibility = Visibility.Visible;
                else
                    i.Visibility = Visibility.Collapsed;

        MainScrollViewer.ScrollToTop();
    }
    
    void ConfWindow1_Loaded(object sender, RoutedEventArgs e)
    {
        SearchControl.SearchTextBox.SelectAll();
        Keyboard.Focus(SearchControl.SearchTextBox);

        foreach (var i in MainStackPanel.Children.OfType<StringSettingControl>())
            i.Update();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        App.Settings.ConfigEditorSearch = SearchText;

        if (_initialContent == GetCompareString())
            return;

        foreach (Setting setting in _settings)
        {
            if (setting.Name == "libplacebo-opts")
            {
                setting.Value = GetKeyValueContent("libplacebo");
                break;
            }
        }

        File.WriteAllText(Player.ConfPath, GetContent("mpv"));
        File.WriteAllText(App.ConfPath, GetContent("mpvnet"));

        foreach (Setting it in _settings)
        {
            if (it.Value != it.StartValue)
            {
                if (it.File == "mpv")
                {
                    Player.ProcessProperty(it.Name, it.Value);
                    Player.SetPropertyString(it.Name!, it.Value!);
                }
                else if (it.File == "mpvnet")
                    App.ProcessProperty(it.Name ?? "", it.Value ?? "", true);
            }
        }

        Theme.Init();
        Theme.UpdateWpfColors();

        if (_themeConf != GetThemeConf())
            MessageBox.Show(_("Changed theme settings require EddieFlashPlayer being restarted."),
                _("Info"));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        
        if (e.Key == Key.Escape)
            Close();

        if (e.Key == Key.F3 || e.Key == Key.F6 || (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control))
        {
            Keyboard.Focus(SearchControl.SearchTextBox);
            SearchControl.SearchTextBox.SelectAll();
        }
    }

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);

        if (_shown)
            return;

        _shown = true;

        Application.Current.Dispatcher.BeginInvoke(() => {
            SearchControl.SearchTextBox.SelectAll();
        },
        DispatcherPriority.Background);
    }

    void TreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        var node = TreeView.SelectedItem as NodeViewModel;

        if (node == null)
            return;

        Application.Current.Dispatcher.BeginInvoke(() => {
            SearchText = node!.Path + ":";
        },
        DispatcherPriority.Background);
    }

    void SelectNodeFromSearchText(NodeViewModel node)
    {
        if (node.Path + ":" == SearchText)
        {
            node.IsSelected = true;
            node.IsExpanded = true;
            return;
        }

        foreach (var it in node.Children)
            SelectNodeFromSearchText(it);
    }

    void UnselectNode(NodeViewModel node)
    {
        if (node.IsSelected)
            node.IsSelected = false;

        foreach (var it in node.Children)
            UnselectNode(it);
    }

    [RelayCommand] void ShowMpvNetSpecificSettings() => SearchText = "mpv.net";

    [RelayCommand] void PreviewMpvConfFile() => Msg.ShowInfo(GetContent("mpv"));
    
    [RelayCommand] void PreviewMpvNetConfFile() => Msg.ShowInfo(GetContent("mpvnet"));

    [RelayCommand] void ShowMpvManual() => ProcessHelp.ShellExecute("https://mpv.io/manual/master/");
    
    [RelayCommand] void ShowMpvNetManual() => ProcessHelp.ShellExecute("https://github.com/mpvnet-player/mpv.net/blob/main/docs/manual.md");
}
