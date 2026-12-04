using System;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace ArtifactVNManager.Views;

public class WorkWindow : Window
{
    private MainWindow? _mainWindow;

    public WorkWindow() => WindowStartupLocation = WindowStartupLocation.CenterScreen;

    internal virtual bool PreventsClosing => false;

    internal Task ShowAsync(MainWindow mainWindow)
    {
        _mainWindow = mainWindow;
        return mainWindow.ShowWorkWindowAsync(this);
    }

    internal async Task ShowNextStepAsync(WorkWindow next, Func<bool>? restorePrevious = null)
    {
        var mainWindow = _mainWindow ?? throw new InvalidOperationException("The wizard must be opened from the main window.");
        Hide();
        try
        {
            await next.ShowAsync(mainWindow);
        }
        finally
        {
            if (PlatformImpl is not null && (restorePrevious?.Invoke() ?? true))
                Show();
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (PreventsClosing)
            e.Cancel = true;
        base.OnClosing(e);
    }
}
