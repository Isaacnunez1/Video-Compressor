using System.Windows;

namespace Leve.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, x) =>
        {
            if (SelfCheck.Running) return; // the check reports it
            x.Handled = true;
            MessageBox.Show($"Something went wrong: {x.Exception.Message}", "Leve", MessageBoxButton.OK, MessageBoxImage.Warning);
        };
        var window = new MainWindow();
        MainWindow = window;
        if (e.Args is ["--check", ..])
        {
            SelfCheck.Start(window, e.Args[1..]);
            return;
        }
        window.Show();
        window.Add(e.Args); // videos dropped on Leve's icon
        _ = window.CheckForUpdateAsync(asked: false);
    }
}
