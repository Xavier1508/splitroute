using System;
using System.Linq;
using System.Windows;

namespace SplitRoute.Setup;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
        if (e.Args.Any(a => string.Equals(a, "--uninstall", StringComparison.OrdinalIgnoreCase)))
            window.Dispatcher.BeginInvoke(new Action(window.RequestUninstall));
    }
}
