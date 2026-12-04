using Avalonia;
using Avalonia.Headless;

namespace ArtifactVNManager.Desktop.Tests;

public static class HeadlessTestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => Build(overlayPopups: true);

    internal static AppBuilder Build(bool overlayPopups) => AppBuilder.Configure<App>()
        .UseSkia()
        .WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions
        {
            UseHeadlessDrawing = false,
            OverlayPopups = overlayPopups
        });
}

public static class HeadlessPopupRootAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => HeadlessTestAppBuilder.Build(overlayPopups: false);
}
