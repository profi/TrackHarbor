using System.Windows;

namespace MusicDownloader.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ThemeManager.StartFollowingWindows();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ThemeManager.StopFollowingWindows();
        base.OnExit(e);
    }
}
