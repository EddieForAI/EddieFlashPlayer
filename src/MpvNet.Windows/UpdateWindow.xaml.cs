using System.Windows;
using System.Threading;
using static MpvNet.Windows.EngineWindow;

namespace MpvNet.Windows;

internal partial class UpdateWindow : Window
{
    public bool Skip { get; private set; }
    CancellationTokenSource? running;

    internal UpdateWindow(PlayerRelease release)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => WinForms.MainForm.ApplyCaption(new System.Windows.Interop.WindowInteropHelper(this).Handle, true);
        Product.Text = "EddieFlashPlayer   ·   v" + AppInfo.Informational + "   →   " + release.Tag;
        Heading.Text = Localize("发现新版本 ", "Update available  ") + release.Tag;
        Caption.Text = Localize("本次更新", "What’s new");
        SizeLabel.Text = $"GitHub Releases   ·   {release.Size / 1048576d:F1} MiB";
        Notes.Text = release.Notes.Length > 0 ? release.Notes : Localize("此版本未提供更新说明。", "No release notes provided.");
        Hint.Text = Localize("下载完成后将关闭并重启播放器。安装位置、快捷方式和个人设置保持不变。",
            "The player will restart after download. Your shortcuts and settings will stay in place.");
        SkipButton.Content = Localize("跳过此版本", "Skip this version");
        Later.Content = Localize("稍后提醒", "Remind me later");
        Install.Content = Localize("立即更新", "Update now");
        SkipButton.Click += (_, _) => { Skip = true; Close(); };
        Later.Click += (_, _) => Close();
        Closing += (_, e) => { if (running != null) { e.Cancel = true; running.Cancel(); } };
        Install.Click += async (_, _) =>
        {
            using var cancel = running = new CancellationTokenSource();
            Install.IsEnabled = SkipButton.IsEnabled = false;
            Later.Content = Localize("取消", "Cancel");
            Bar.Visibility = Visibility.Visible;
            Hint.Text = Localize("正在连接 GitHub…", "Connecting to GitHub…");
            try
            {
                await PlayerUpdates.Fetch(release, new Progress<int>(value =>
                {
                    if (running == null) return;
                    Bar.Value = value;
                    Hint.Text = Localize("正在下载并校验  ", "Downloading and verifying  ") + value + "%";
                }), cancel.Token);
                running = null;
                Close();
            }
            catch (Exception ex)
            {
                running = null;
                if (cancel.IsCancellationRequested) { Close(); return; }
                Hint.Text = Localize("更新失败，原版本未改变。", "Update failed. Nothing changed. ") + ex.Message;
                Bar.Visibility = Visibility.Collapsed;
                Install.IsEnabled = SkipButton.IsEnabled = true;
                Later.Content = Localize("稍后提醒", "Remind me later");
            }
        };
    }
}
