using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using ArtifactVNManager.Infrastructure;
using ArtifactVNManager.Infrastructure.Data;
using ArtifactVNManager.ViewModels;
using ArtifactVNManager.Views;
using Microsoft.Extensions.DependencyInjection;
#if FEATURE_RSS
using ArtifactVNManager.Plugin.Rss;
#endif

#if FEATURE_GIT_BACKUP
using ArtifactVNManager.Plugin.GitBackup;
#endif

namespace ArtifactVNManager;

public partial class App : Application
{
    static App() => Window.WindowOpenedEvent.AddClassHandler<Window>(static (window, _) => TextOptions.SetTextRenderingMode(window, TextRenderingMode.Antialias));

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var portable = Array.Exists(desktop.Args ?? Array.Empty<string>(), argument => argument == "--portable");
            var services = new ServiceCollection()
                .AddArtifactVNManagerInfrastructure(AppDataPaths.ForDesktop(portable))
                .AddSingleton<MainViewModel>();
#if FEATURE_RSS
            services.AddArtifactVNManagerPlugin(RssPlugin.Info, static _ => new RssPlugin());
#endif
#if FEATURE_GIT_BACKUP
            services.AddArtifactVNManagerPlugin(GitBackupPlugin.Info, static _ => new GitBackupPlugin());
#endif
            var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
            var shutdown = new CancellationTokenSource();
            var shutdownToken = shutdown.Token;
            var viewModel = provider.GetRequiredService<MainViewModel>();
            var window = new MainWindow { DataContext = viewModel };
            window.Opened += (_, _) => window.RequestAnimationFrame(elapsed => Dispatcher.UIThread.Post(
                () => _ = viewModel.InitializeAsync(shutdownToken), DispatcherPriority.Background));
            desktop.Exit += (_, args) =>
            {
                shutdown.Cancel();
                try
                {
                    // 退出事件会同步等待。在后台启动异步释放，避免续体等待被阻塞的 UI 线程。
                    Task.Run(async () => await provider.DisposeAsync()).GetAwaiter().GetResult();
                }
                catch (Exception error)
                {
                    Trace.TraceError(error.ToString());
                    args.ApplicationExitCode = 1;
                }
                finally
                {
                    shutdown.Dispose();
                }
            };
            desktop.MainWindow = window;
        }

        base.OnFrameworkInitializationCompleted();
    }
}
