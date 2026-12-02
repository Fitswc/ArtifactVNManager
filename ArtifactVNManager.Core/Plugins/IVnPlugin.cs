using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ArtifactVNManager.Core.Plugins;

public sealed record PluginInfo(string Id, string Name, string Description, Version Version, string NavigationTitle);

public sealed record PluginState(PluginInfo Info, bool IsEnabled);

public interface IVnPlugin
{
    // The token is cancelled before deactivation, including during application shutdown.
    Task OnActivatedAsync(CancellationToken lifetime);
    Task OnDeactivatedAsync();
}

public interface IPluginHost
{
    IReadOnlyList<PluginState> Plugins { get; }
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task SetEnabledAsync(string id, bool enabled, CancellationToken cancellationToken = default);
}
