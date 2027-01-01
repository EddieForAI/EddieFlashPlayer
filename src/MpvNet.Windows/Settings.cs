// Modified by EddieForAI for EddieFlashPlayer on 2027-01-01.

using System.Windows;

namespace MpvNet.Windows;

public abstract class Setting
{
    public string? Default { get; set; }
    public string? File { get; set; }
    public string? Directory { get; set; }
    public string? Help { get; set; }
    public string? Name { get; set; }

    /// <summary>中文显示名（editor_conf.txt 的 cname 键；V0.5.2-R1 配置界面中文化）。</summary>
    public string? ChineseName { get; set; }

    /// <summary>标题显示：有中文名时"中文名（原始键名）"，否则原始键名。
    /// 原始键名保留在显示文本中，保证按英文键名搜索仍可用。</summary>
    public string DisplayTitle =>
        string.IsNullOrEmpty(ChineseName) ? Name ?? "" : ChineseName + "（" + Name + "）";

    public string? StartValue { get; set; }
    public string? Type { get; set; }
    public string? URL { get; set; }
    public string? Value { get; set; }

    public int Width { get; set; }
    public int OptionNameWidth { get; set; } = 100;

    public ConfItem? ConfItem { get; set; }
}

public class StringSetting : Setting
{
}

public class OptionSetting : Setting
{
    public List<OptionSettingOption> Options { get; } = new List<OptionSettingOption>();
}

public class OptionSettingOption
{
    string? _text;

    public string? Name { get; set; }
    public string? Help { get; set; }
    public int Width { get => OptionSetting!.OptionNameWidth; }

    public OptionSetting? OptionSetting { get; set; }

    public string? Text
    {
        get => _text ?? Name;
        set => _text = value;
    }

    public bool Checked
    {
        get => OptionSetting?.Value == Name;
        set
        {
            if (value)
                OptionSetting!.Value = Name;
        }
    }

    public Visibility Visibility
    {
        get => string.IsNullOrEmpty(Help) ? Visibility.Collapsed : Visibility.Visible;
    }
}
