using System;
using ArtifactVNManager.Core.Plugins;
using ArtifactVNManager.Infrastructure.Data;
using ArtifactVNManager.Infrastructure.Metadata;
using ArtifactVNManager.Infrastructure.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace ArtifactVNManager.Infrastructure;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddArtifactVNManagerInfrastructure(this IServiceCollection services, AppDataPaths paths)
    {
        services.AddSingleton(paths);
        services.AddSingleton<LocalDatabases>();
        services.AddSingleton<GameRepository>();
        services.AddSingleton(_ => new VndbClient());
        services.AddSingleton<VndbScraper>();
        services.AddSingleton(_ => new BangumiScraper());
        services.AddSingleton(_ => new YmgalScraper());
        services.AddSingleton<ScraperManager>();
        services.AddSingleton<OpeningVideos>();
        services.AddSingleton(_ => new SteamStoreClient());
        services.AddSingleton<JsonConfigStore>();
        services.AddSingleton<IPluginHost>(provider => new PluginHostService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<JsonConfigStore>(),
            provider.GetServices<PluginRegistration>()));
        return services;
    }

    public static IServiceCollection AddArtifactVNManagerPlugin<TPlugin>(this IServiceCollection services, PluginInfo info,
        Func<IServiceProvider, TPlugin> create)
        where TPlugin : class, IVnPlugin
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(info.Id);
        services.AddScoped(create);
        services.AddSingleton(new PluginRegistration(info, provider => provider.GetRequiredService<TPlugin>()));
        return services;
    }
}
