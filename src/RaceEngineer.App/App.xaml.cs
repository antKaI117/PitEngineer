using System.Configuration;
using System.Data;
using System.Windows;

namespace RaceEngineer.App;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : System.Windows.Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Length == 5 && e.Args[0] == "--direct-voice-self-test")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            base.OnStartup(e);
            Shutdown(await DirectVoiceDiagnostics.RunAsync(System.IO.Path.GetFullPath(e.Args[1]),
                System.IO.Path.GetFullPath(e.Args[2]), System.IO.Path.GetFullPath(e.Args[3]), System.IO.Path.GetFullPath(e.Args[4])));
            return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--package-self-test")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            base.OnStartup(e);
            Shutdown(await PackageDiagnostics.RunAsync(System.IO.Path.GetFullPath(e.Args[1])));
            return;
        }
        StartupUri = new Uri("MainWindow.xaml", UriKind.Relative);
        base.OnStartup(e);
    }
}

