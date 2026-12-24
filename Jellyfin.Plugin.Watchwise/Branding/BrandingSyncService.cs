using Jellyfin.Plugin.Watchwise.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Model.Branding;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Watchwise.Branding;

/// <summary>
/// Converges Watchwise's hide-stock-rows snippet (<see cref="BrandingCssBlock"/>)
/// inside the server's branding CustomCss (issue #11). Two triggers:
/// <list type="bullet">
/// <item><description>an admin saving the plugin configuration page —
/// <see cref="Plugin.ConfigurationSaved"/> fires after the save is persisted;</description></item>
/// <item><description>server startup — the block persists in branding.xml, and a
/// convergence pass at startup also repairs an externally edited file or a
/// plugin upgrade that landed while the toggle was on.</description></item>
/// </list>
/// The write is a read-modify-write through <see cref="IServerConfigurationManager"/>
/// — the same config manager the server's own branding endpoint uses — mutating
/// only <see cref="BrandingOptions.CustomCss"/>, so the other fields
/// (LoginDisclaimer, SplashscreenEnabled, SplashscreenLocation) ride along
/// untouched (the clobber PR #13756 warns about). Nothing in this service may
/// crash the host: every failure degrades to a logged error (File Transformation
/// #10 lesson).
/// </summary>
public sealed class BrandingSyncService : IHostedService
{
    /// <summary>The named configuration key the server's branding subsystem owns.</summary>
    private const string BrandingConfigurationKey = "branding";

    private readonly IServerConfigurationManager _serverConfigurationManager;
    private readonly Func<PluginConfiguration> _configuration;
    private readonly ILogger<BrandingSyncService> _logger;
    private readonly object _gate = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="BrandingSyncService"/> class.
    /// </summary>
    /// <param name="serverConfigurationManager">The server's configuration manager, for the branding read-modify-write.</param>
    /// <param name="configuration">Reads the current plugin configuration (the toggle lives there); injected so tests can pin it, exactly like <see cref="Services.PlaybackRefreshHook"/>.</param>
    /// <param name="logger">The plugin logger.</param>
    public BrandingSyncService(
        IServerConfigurationManager serverConfigurationManager,
        Func<PluginConfiguration> configuration,
        ILogger<BrandingSyncService> logger)
    {
        _serverConfigurationManager = serverConfigurationManager;
        _configuration = configuration;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        Plugin.ConfigurationSaved += OnPluginConfigurationSaved;
        SyncNow("server startup");
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        Plugin.ConfigurationSaved -= OnPluginConfigurationSaved;
        return Task.CompletedTask;
    }

    private void OnPluginConfigurationSaved(object? sender, EventArgs e) => SyncNow("plugin configuration update");

    /// <summary>
    /// Reads the current branding options, converges CustomCss toward the
    /// toggle's wanted block state, and saves only when the converged text
    /// differs from the current one (an in-sync state never rewrites
    /// branding.xml, which also keeps the save event loop-free).
    /// </summary>
    /// <param name="trigger">What started the pass; recorded in the log lines.</param>
    private void SyncNow(string trigger)
    {
        try
        {
            lock (_gate)
            {
                var hideEnabled = _configuration().HideStockHomeRows;

                var options = _serverConfigurationManager.GetConfiguration<BrandingOptions>(BrandingConfigurationKey);
                var current = options.CustomCss ?? string.Empty;
                var desired = BrandingCssBlock.Sync(current, hideEnabled);

                if (string.Equals(desired, current, StringComparison.Ordinal))
                {
                    return; // already in sync — no write, no event
                }

                // Read-modify-write: mutate only CustomCss on the loaded
                // instance; every other BrandingOptions field is preserved.
                options.CustomCss = desired;
                _serverConfigurationManager.SaveConfiguration(BrandingConfigurationKey, options);

                _logger.LogInformation(
                    "[Watchwise] {Trigger}: hide-stock-rows {State} in the branding CSS ({Bytes} bytes total).",
                    trigger,
                    hideEnabled ? "enabled" : "removed",
                    desired.Length);
            }
        }
#pragma warning disable CA1031 // Do not catch general exception types
        catch (Exception ex)
#pragma warning restore CA1031 // Do not catch general exception types
        {
            _logger.LogError(ex, "[Watchwise] Branding CSS sync failed ({Trigger}); the branding CSS is unchanged.", trigger);
        }
    }
}
