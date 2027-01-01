// Modified by EddieForAI for EddieFlashPlayer on 2027-01-01.

using System.Windows.Documents;
using System.Windows.Navigation;

using MpvNet.Help;

namespace MpvNet.Windows.WPF;

public class HyperlinkEx : Hyperlink
{
    void HyperLinkEx_RequestNavigate(object sender, RequestNavigateEventArgs e) =>
        ProcessHelp.ShellExecute(e.Uri.AbsoluteUri);

    public void SetURL(string? url)
    {
        if (string.IsNullOrEmpty(url))
            return;

        NavigateUri = new Uri(url);
        RequestNavigate += HyperLinkEx_RequestNavigate;
        Inlines.Clear();
        // V0.5.2-R1 需求1：帮助入口文字中文化（gettext，保留多语言切换）
        Inlines.Add(_("Manual"));
    }
}
