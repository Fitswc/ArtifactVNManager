using Avalonia;
using System;
#if DEBUG
using System.Diagnostics;
using System.Text;
#endif

namespace ArtifactVNManager;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static int Main(string[] args)
    {
#if DEBUG
        if (Console.IsOutputRedirected)
            Console.OutputEncoding = Encoding.UTF8;

        using var console = new ConsoleTraceListener();
        Trace.Listeners.Add(console);
        try
        {
            Trace.TraceInformation("Starting ArtifactVNManager (Debug)");
            int exitCode = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            Trace.TraceInformation($"ArtifactVNManager exited with code {exitCode}");
            return exitCode;
        }
        catch (Exception error)
        {
            Trace.TraceError($"ArtifactVNManager exited because of an unhandled exception.{Environment.NewLine}{error}");
            throw;
        }
        finally
        {
            Trace.Listeners.Remove(console);
        }
#else
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
#endif
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
