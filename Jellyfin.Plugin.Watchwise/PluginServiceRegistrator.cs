using Jellyfin.Plugin.Watchwise.Adapter;
using Jellyfin.Plugin.Watchwise.Branding;
using Jellyfin.Plugin.Watchwise.Configuration;
using Jellyfin.Plugin.Watchwise.Injection;
using Jellyfin.Plugin.Watchwise.Services;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Watchwise;

/// <summary>
/// Registers the plugin's services. The controller (<see cref="Jellyfin.Plugin.Watchwise.Api.RowsController"/>)
/// and the scheduled task (<see cref="Jellyfin.Plugin.Watchwise.Tasks.WatchwiseRowsTask"/>) are
/// discovered automatically — Jellyfin adds each plugin assembly as an MVC
/// application part and scans plugin assemblies for scheduled-task exports —
/// so only the singleton graph and the playback hook need registration here.
/// </summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<RowCache>();

        // JellyfinRowDataProvider reads the plugin configuration on every
        // row build (PlaybackRefreshHook builds the same factory inline);
        // register it so DI can activate the provider without a restart.
        serviceCollection.AddSingleton<Func<PluginConfiguration>>(
            static serviceProvider => static () =>
                Plugin.Instance?.Configuration ?? new PluginConfiguration());

        serviceCollection.AddSingleton<IRowDataProvider, JellyfinRowDataProvider>();
        serviceCollection.AddSingleton<RowService>();

        // The watchlist store (ticket #8): per-user item-id sets persisted
        // under the plugin data directory. IApplicationPaths is registered by
        // the server; the directory is resolved lazily so the store activates
        // only when the watchlist endpoints are first hit.
        serviceCollection.AddSingleton<WatchlistStore>(serviceProvider =>
            new WatchlistStore(
                Path.Combine(
                    serviceProvider.GetRequiredService<IApplicationPaths>().DataPath,
                    WatchlistStore.DataDirectoryName)));

        // The post-playback refresh hook, opt-in via configuration (OFF by
        // default); it reads the current configuration on every event, so
        // admin edits apply without a restart.
        serviceCollection.AddSingleton<IHostedService>(serviceProvider =>
            new PlaybackRefreshHook(
                serviceProvider.GetRequiredService<IUserDataManager>(),
                serviceProvider.GetRequiredService<RowService>(),
                static () => Plugin.Instance?.Configuration ?? new PluginConfiguration()));

        // The injection fallback chain (issue #9): probe the community plugins,
        // pick the delivery path, register the widget, and manage the direct
        // index.html patch floor. Plugin instances (and therefore the community
        // plugins' PluginInterfaces) are created before any hosted service
        // starts, and plugin hosted services start before the web host begins
        // listening, so no request can observe a half-set-up chain.
        serviceCollection.AddSingleton<WatchwiseDeliveryService>();
        serviceCollection.AddSingleton<IHostedService>(serviceProvider =>
            serviceProvider.GetRequiredService<WatchwiseDeliveryService>());

        // The branding-CSS sync (issue #11): converges the hide-stock-rows
        // marker block inside the server's branding CustomCss at startup and
        // on every plugin configuration save. IServerConfigurationManager is
        // registered by the server; the service subscribes to
        // Plugin.ConfigurationSaved itself when it starts. The configuration
        // accessor mirrors the one above, so the toggle is read live.
        serviceCollection.AddSingleton<IHostedService>(serviceProvider =>
            new BrandingSyncService(
                serviceProvider.GetRequiredService<IServerConfigurationManager>(),
                static () => Plugin.Instance?.Configuration ?? new PluginConfiguration(),
                serviceProvider.GetRequiredService<ILogger<BrandingSyncService>>()));
    }
}