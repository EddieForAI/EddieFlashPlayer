// Modified by EddieForAI for EddieFlashPlayer on 2027-01-01.

using System.Windows;

namespace MpvNet.Windows.WPF;

public class WpfApplication
{
    public static void Init()
    {
        new Application();

        Application.Current!.ShutdownMode = ShutdownMode.OnExplicitShutdown;

        Application.Current!.DispatcherUnhandledException += (sender, e) => Terminal.WriteError(e.Exception);

        Application.Current?.Resources.MergedDictionaries.Add(
            Application.LoadComponent(new Uri("EddieFlashPlayer;component/WPF/Resources.xaml",
                UriKind.Relative)) as ResourceDictionary);
    }
}
