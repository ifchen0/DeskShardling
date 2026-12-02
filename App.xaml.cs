using System.Windows;

namespace DeskShardling;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // Asset generation: render the icon and exit without showing the toy.
        if (e.Args.Length >= 1 && e.Args[0] == "--export-icon")
        {
            IconExport.Run(e.Args.Length >= 2 ? e.Args[1] : "assets");
            Shutdown();
            return;
        }
        base.OnStartup(e);
        new MainWindow().Show();
    }
}
