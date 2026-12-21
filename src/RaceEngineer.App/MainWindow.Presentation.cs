using System.Windows;

namespace RaceEngineer.App;

public partial class MainWindow
{
    // Decorative artwork yields space to the actual interaction state on short windows.
    private void ShellSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (RadioMotif is null || RadioControlHint is null) return;
        var compact = ActualHeight < 780;
        RadioMotif.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        RadioControlHint.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
    }
}
