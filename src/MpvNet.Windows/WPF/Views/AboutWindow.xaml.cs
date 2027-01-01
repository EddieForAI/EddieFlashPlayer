// Modified by EddieForAI for EddieFlashPlayer on 2027-01-01.

using MpvNet.Windows.WPF.ViewModels;

namespace MpvNet.Windows.WPF.Views;

public partial class AboutWindow
{

    private void OpenGitHub(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        MpvNet.Help.ProcessHelp.ShellExecute(e.Uri.AbsoluteUri);
        e.Handled = true;
    }

    public AboutWindow()
    {
        InitializeComponent();
        var helper = new System.Windows.Interop.WindowInteropHelper(this);
        SourceInitialized += (_, _) => WinForms.MainForm.ApplyCaption(helper.Handle, IsActive);
        Activated += (_, _) => WinForms.MainForm.ApplyCaption(helper.Handle, true);
        Deactivated += (_, _) => WinForms.MainForm.ApplyCaption(helper.Handle, false);
        var vm = new AboutViewModel();
        DataContext = vm;
        vm.CloseAction = Close;
    }
}
