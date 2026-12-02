using System;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Core.Plugins;

namespace ArtifactVNManager.Plugin.Rss;

public sealed class RssPlugin : IVnPlugin
{
    public static PluginInfo Info { get; } =
        new("rss", "RSS 订阅", "启用 RSS 订阅入口。订阅管理将在后续阶段提供。", new Version(0, 1, 0), "RSS 订阅");

    public Task OnActivatedAsync(CancellationToken lifetime) => Task.CompletedTask;
    public Task OnDeactivatedAsync() => Task.CompletedTask;
}
