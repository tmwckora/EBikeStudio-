using System.Windows;
using EBike.Core;

namespace EBike.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var selector = new PortSelectWindow();
        bool? ok = selector.ShowDialog();
        if (ok != true || selector.Result is not { } choice)
        {
            Shutdown();
            return;
        }

        var main = new MainWindow(choice);
        MainWindow = main;
        main.Show();

        // The port-select dialog is auto-assigned as MainWindow while it is the
        // first window, so only switch to OnMainWindowClose once the real main
        // window is up (otherwise closing the dialog would end the app).
        ShutdownMode = ShutdownMode.OnMainWindowClose;
    }
}