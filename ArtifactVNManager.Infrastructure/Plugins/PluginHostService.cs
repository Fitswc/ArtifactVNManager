using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Core.Plugins;
using ArtifactVNManager.Infrastructure.Data;
using Microsoft.Extensions.DependencyInjection;

namespace ArtifactVNManager.Infrastructure.Plugins;

internal sealed record PluginRegistration(PluginInfo Info, Func<IServiceProvider, IVnPlugin> Resolve);

internal sealed class PluginHostService : IPluginHost, IAsyncDisposable
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly JsonConfigStore _config;
    private readonly Dictionary<string, PluginRegistration> _registrations;
    private readonly Dictionary<string, ActivePlugin> _active = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1);
    private readonly CancellationTokenSource _shutdown = new();
    private IReadOnlyList<PluginState> _plugins;
    private Dictionary<string, bool>? _preferences;
    private int _disposed;

    internal PluginHostService(IServiceScopeFactory scopeFactory, JsonConfigStore config,
        IEnumerable<PluginRegistration> registrations)
    {
        _scopeFactory = scopeFactory;
        _config = config;
        _registrations = registrations.ToDictionary(plugin => plugin.Info.Id, StringComparer.Ordinal);
        _plugins = Snapshot();
    }

    public IReadOnlyList<PluginState> Plugins => Volatile.Read(ref _plugins);

    public Task InitializeAsync(CancellationToken cancellationToken = default) => RunExclusiveAsync(async () =>
    {
        if (_preferences is not null)
            return;

        var preferences = await _config.ReadPluginsAsync(cancellationToken).ConfigureAwait(false);
        foreach (var registration in _registrations.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (preferences.GetValueOrDefault(registration.Info.Id) && !_active.ContainsKey(registration.Info.Id))
                _active.Add(registration.Info.Id, await ActivateAsync(registration).ConfigureAwait(false));
        }
        _preferences = preferences;
    }, cancellationToken);

    public Task SetEnabledAsync(string id, bool enabled, CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(() => SetEnabledCoreAsync(id, enabled, cancellationToken), cancellationToken);

    private async Task SetEnabledCoreAsync(string id, bool enabled, CancellationToken cancellationToken)
    {
        var preferences = _preferences ?? throw new InvalidOperationException("The plugin host has not initialized.");
        var registration = _registrations[id];
        var active = _active.GetValueOrDefault(id);
        if ((active is not null) == enabled)
            return;

        var updated = new Dictionary<string, bool>(preferences, StringComparer.Ordinal) { [id] = enabled };
        if (enabled)
        {
            // 先保存启用偏好，再在宿主状态中标记为已启用。保存失败时停用刚启动的实例。
            var activated = await ActivateAsync(registration).ConfigureAwait(false);
            try
            {
                await _config.WritePluginsAsync(updated, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception writeError)
            {
                await StopAfterFailureAsync(activated, writeError).ConfigureAwait(false);
                throw;
            }
            _active.Add(id, activated);
            _preferences = updated;
            return;
        }

        await _config.WritePluginsAsync(updated, cancellationToken).ConfigureAwait(false);
        // 偏好已写入，此后即使清理失败也保持停用状态，避免重启后再次启用。
        _active.Remove(id);
        _preferences = updated;
        await active!.StopAsync().ConfigureAwait(false);
    }

    // 两个公开操作共用同一把宿主锁：进入时检查释放状态，退出时刷新快照再放锁。
    private async Task RunExclusiveAsync(Func<Task> work, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await work().ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _plugins, Snapshot());
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        List<Exception> failures = [];
        try
        {
            await _shutdown.CancelAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failures.Add(error);
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var plugin in _active.Values)
            {
                try
                {
                    await plugin.StopAsync().ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    failures.Add(error);
                }
            }
            _active.Clear();
            Volatile.Write(ref _plugins, Snapshot());
        }
        finally
        {
            _shutdown.Dispose();
            _gate.Release();
        }

        if (failures.Count != 0)
            throw new AggregateException("Plugin shutdown failed.", failures);
    }

    private async Task<ActivePlugin> ActivateAsync(PluginRegistration registration)
    {
        var scope = _scopeFactory.CreateAsyncScope();
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        var active = new ActivePlugin(scope, lifetime);
        try
        {
            lifetime.Token.ThrowIfCancellationRequested();
            active.Instance = registration.Resolve(scope.ServiceProvider);
            await active.Instance.OnActivatedAsync(lifetime.Token).ConfigureAwait(false);
            lifetime.Token.ThrowIfCancellationRequested();
            return active;
        }
        catch (Exception activationError)
        {
            await StopAfterFailureAsync(active, activationError).ConfigureAwait(false);
            throw;
        }
    }

    private static async Task StopAfterFailureAsync(ActivePlugin plugin, Exception cause)
    {
        try
        {
            await plugin.StopAsync().ConfigureAwait(false);
        }
        catch (Exception stopError)
        {
            throw new AggregateException(cause, stopError);
        }
    }

    private IReadOnlyList<PluginState> Snapshot() => Array.AsReadOnly(_registrations.Values
        .Select(plugin => new PluginState(plugin.Info, _active.ContainsKey(plugin.Info.Id))).ToArray());

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed != 0, this);

    private sealed class ActivePlugin(AsyncServiceScope scope, CancellationTokenSource lifetime)
    {
        public IVnPlugin? Instance { get; set; }

        public async Task StopAsync()
        {
            try
            {
                try
                {
                    await lifetime.CancelAsync().ConfigureAwait(false);
                }
                finally
                {
                    if (Instance is not null)
                        await Instance.OnDeactivatedAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                lifetime.Dispose();
                await scope.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
