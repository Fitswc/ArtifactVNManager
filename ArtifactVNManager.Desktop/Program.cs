using Avalonia;
using ArtifactVNManager.Infrastructure.Data;
using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
#if DEBUG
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
            int exitCode = BuildAvaloniaApp(ReadGpuAccelerationPreference(args)).StartWithClassicDesktopLifetime(args);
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
        return BuildAvaloniaApp(ReadGpuAccelerationPreference(args)).StartWithClassicDesktopLifetime(args);
#endif
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp() => BuildAvaloniaApp(gpuAccelerationEnabled: true);

    private static AppBuilder BuildAvaloniaApp(bool gpuAccelerationEnabled)
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
        if (gpuAccelerationEnabled)
            return builder;

        // Avalonia picks the graphics backend before it creates any windows.
        return builder
            .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] })
            .With(new AvaloniaNativePlatformOptions { RenderingMode = [AvaloniaNativeRenderingMode.Software] })
            .With(new X11PlatformOptions { RenderingMode = [X11RenderingMode.Software] });
    }

    internal static AppDataPaths GetDataPaths(string[]? args) =>
        AppDataPaths.ForDesktop(args is not null && Array.IndexOf(args, "--portable") >= 0);

    private static bool ReadGpuAccelerationPreference(string[] args)
    {
        try
        {
            var config = new JsonConfigStore(GetDataPaths(args));
            return config.ReadSettingsAsync().GetAwaiter().GetResult().GpuAccelerationEnabled;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            Trace.TraceWarning($"无法读取启动渲染设置。{error.Message}");
            return true;
        }
    }
}
