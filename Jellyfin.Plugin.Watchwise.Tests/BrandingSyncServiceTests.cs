using Jellyfin.Plugin.Watchwise.Branding;
using Jellyfin.Plugin.Watchwise.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Model.Branding;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Serialization;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.Watchwise.Tests;

/// <summary>
/// Seam A (pure) for the branding sync service: a fake
/// <see cref="IServerConfigurationManager"/> stands in for the server's config
/// store, and a stub plugin supplies the toggle through the injected
/// configuration accessor (the repo's established pattern —
/// <see cref="Services.PlaybackRefreshHook"/>). Pins what the read-modify-write
/// must guarantee on the server's "branding" config: only CustomCss changes,
/// the other BrandingOptions fields ride along untouched (the clobber PR
/// #13756 warns about), an in-sync state never rewrites, and a failing config
/// store degrades to a logged error instead of crashing the host.
/// </summary>
[Collection("WatchwisePluginStatic")]
public class BrandingSyncServiceTests : IDisposable
{
    private readonly FakeServerConfigurationManager _configManager = new();
    private readonly BrandingSyncService _service;
    private readonly Plugin _plugin;

    public BrandingSyncServiceTests()
    {
        // The plugin's config file never exists under the stub paths: the lazy
        // BasePlugin load falls back to a fresh PluginConfiguration (toggle
        // off), and the no-op serializer keeps the fallback save hermetic.
        _plugin = new Plugin(new StubApplicationPaths(), new NoOpXmlSerializer());
        _service = new BrandingSyncService(
            _configManager,
            static () => Plugin.Instance?.Configuration ?? new PluginConfiguration(),
            NullLogger<BrandingSyncService>.Instance);
    }

    public void Dispose()
    {
        // Unsubscribe from the static event so later tests never observe this
        // instance's sync passes.
        _service.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Startup_with_the_toggle_on_adds_the_block_and_preserves_the_other_fields()
    {
        _configManager.Branding = new BrandingOptions
        {
            LoginDisclaimer = "keep me",
            CustomCss = null,
            SplashscreenEnabled = true,
        };
        _plugin.UpdateConfiguration(new PluginConfiguration { HideStockHomeRows = true });

        await _service.StartAsync(CancellationToken.None);

        var saved = _configManager.LastSaved;
        Assert.NotNull(saved);
        Assert.Contains(BrandingCssBlock.BeginMarker, saved!.CustomCss!, StringComparison.Ordinal);
        Assert.Contains(BrandingCssBlock.EndMarker, saved.CustomCss, StringComparison.Ordinal);
        Assert.Equal("keep me", saved.LoginDisclaimer);
        Assert.True(saved.SplashscreenEnabled);
        Assert.Equal(1, _configManager.SaveCount);
    }

    [Fact]
    public async Task Startup_with_the_toggle_off_removes_only_the_block()
    {
        _configManager.Branding = new BrandingOptions
        {
            CustomCss = "body { color: white; }\n\n" + BrandingCssBlock.Block,
            SplashscreenEnabled = false,
        };

        await _service.StartAsync(CancellationToken.None);

        var saved = _configManager.LastSaved;
        Assert.NotNull(saved);
        Assert.Equal("body { color: white; }\n", saved!.CustomCss);
        Assert.False(saved.SplashscreenEnabled);
        Assert.Equal(1, _configManager.SaveCount);
    }

    [Fact]
    public async Task Config_save_events_converge_on_and_off_without_rewriting_an_in_sync_state()
    {
        await _service.StartAsync(CancellationToken.None);
        Assert.Equal(0, _configManager.SaveCount); // toggle off, no block: strict no-op

        // Admin saves the page with the toggle on: the event fires the sync.
        _plugin.UpdateConfiguration(new PluginConfiguration { HideStockHomeRows = true });
        Assert.NotNull(_configManager.LastSaved);
        Assert.Contains(BrandingCssBlock.BeginMarker, _configManager.LastSaved!.CustomCss!, StringComparison.Ordinal);
        Assert.Equal(1, _configManager.SaveCount);

        // Saving again with the same wanted state: byte-identical, no rewrite.
        _plugin.UpdateConfiguration(new PluginConfiguration { HideStockHomeRows = true });
        Assert.Equal(1, _configManager.SaveCount);

        // Saving with the toggle off: the block leaves, the rest stays.
        _plugin.UpdateConfiguration(new PluginConfiguration { HideStockHomeRows = false });
        Assert.Equal(string.Empty, _configManager.LastSaved!.CustomCss);
        Assert.Equal(2, _configManager.SaveCount);
    }

    [Fact]
    public async Task Admin_css_outside_the_markers_survives_both_transitions()
    {
        const string admin = "/* my own branding */\n.logo { filter: saturate(1.1); }\n";
        _configManager.Branding = new BrandingOptions { CustomCss = admin, LoginDisclaimer = "hello" };

        await _service.StartAsync(CancellationToken.None);
        _plugin.UpdateConfiguration(new PluginConfiguration { HideStockHomeRows = true });
        var withBlock = _configManager.LastSaved!;
        Assert.StartsWith(admin, withBlock.CustomCss!, StringComparison.Ordinal);
        Assert.Equal("hello", withBlock.LoginDisclaimer);

        _plugin.UpdateConfiguration(new PluginConfiguration { HideStockHomeRows = false });
        var withoutBlock = _configManager.LastSaved!;
        Assert.Equal(admin, withoutBlock.CustomCss);
        Assert.Equal("hello", withoutBlock.LoginDisclaimer);
    }

    [Fact]
    public async Task StopAsync_unsubscribes_from_configuration_saved()
    {
        await _service.StartAsync(CancellationToken.None);
        _plugin.UpdateConfiguration(new PluginConfiguration { HideStockHomeRows = true });
        var savesAfterStart = _configManager.SaveCount;
        Assert.Equal(1, savesAfterStart);

        await _service.StopAsync(CancellationToken.None);
        _plugin.UpdateConfiguration(new PluginConfiguration { HideStockHomeRows = false });

        Assert.Equal(savesAfterStart, _configManager.SaveCount); // no sync after stop
    }

    [Fact]
    public async Task Save_paths_mirror_the_server_event_surface()
    {
        var events = new List<string>();
        _configManager.NamedConfigurationUpdating += (_, e) => events.Add("updating:" + e.Key);
        _configManager.NamedConfigurationUpdated += (_, e) => events.Add("updated:" + e.Key);
        _configManager.ConfigurationUpdated += (_, _) => events.Add("configuration-updated");

        await _service.StartAsync(CancellationToken.None); // toggle off, no block: no save
        _plugin.UpdateConfiguration(new PluginConfiguration { HideStockHomeRows = true });

        // The server's SaveConfiguration(key, obj) fires the named pair around
        // the write and never the plain ConfigurationUpdated event.
        Assert.Equal(new[] { "updating:branding", "updated:branding" }, events);
        Assert.Equal(1, _configManager.SaveCount);

        // The parameterless save is the path that raises ConfigurationUpdated.
        events.Clear();
        _configManager.SaveConfiguration();
        Assert.Equal(new[] { "configuration-updated" }, events);
    }

    [Fact]
    public async Task A_failing_config_store_degrades_to_a_logged_error_and_never_crashes_the_host()
    {
        _configManager.ThrowOnRead = true;

        // Startup convergence must not throw out of StartAsync...
        await _service.StartAsync(CancellationToken.None);
        Assert.Equal(0, _configManager.SaveCount);

        // ...nor out of a configuration-save event.
        _plugin.UpdateConfiguration(new PluginConfiguration { HideStockHomeRows = true });
        Assert.Equal(0, _configManager.SaveCount);
    }

    /// <summary>
    /// Fake server config store: only the "branding" key is real; members the
    /// fake does not model throw (the sync never touches them). Mirrors the
    /// server's event semantics (BaseConfigurationManager): a named save fires
    /// the updating/updated pair around the write, and the parameterless save
    /// raises ConfigurationUpdated.
    /// </summary>
    private sealed class FakeServerConfigurationManager : IServerConfigurationManager
    {
        public BrandingOptions? Branding { get; set; }

        public int SaveCount { get; private set; }

        public BrandingOptions? LastSaved { get; private set; }

        public bool ThrowOnRead { get; set; }

        public object GetConfiguration(string key)
        {
            if (ThrowOnRead)
            {
                throw new InvalidOperationException("fake config store failure");
            }

            if (!string.Equals(key, "branding", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Configuration with key " + key + " not found.");
            }

            return Branding ??= new BrandingOptions();
        }

        public void SaveConfiguration(string key, object configuration)
        {
            if (!string.Equals(key, "branding", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Configuration with key " + key + " not found.");
            }

            if (configuration is not BrandingOptions options)
            {
                throw new ArgumentException("Expected configuration type is BrandingOptions");
            }

            // The server's named save fires the updating event before the
            // write and the updated event after it; mirror that pair so the
            // fake's event surface matches the server's.
            NamedConfigurationUpdating?.Invoke(this, new ConfigurationUpdateEventArgs(key, configuration));

            SaveCount++;
            LastSaved = options;
            Branding = options;

            NamedConfigurationUpdated?.Invoke(this, new ConfigurationUpdateEventArgs(key, configuration));
        }

        public event EventHandler<EventArgs>? ConfigurationUpdated;

        public event EventHandler<ConfigurationUpdateEventArgs>? NamedConfigurationUpdating;

        public event EventHandler<ConfigurationUpdateEventArgs>? NamedConfigurationUpdated;

        public IApplicationPaths CommonApplicationPaths => throw new NotImplementedException();

        public BaseApplicationConfiguration CommonConfiguration => throw new NotImplementedException();

        public IServerApplicationPaths ApplicationPaths => throw new NotImplementedException();

        public ServerConfiguration Configuration => throw new NotImplementedException();

        public void SaveConfiguration()
        {
            // The server's parameterless save persists every configuration and
            // raises ConfigurationUpdated; mirror the observable behavior (the
            // fake has nothing further to persist).
            ConfigurationUpdated?.Invoke(this, EventArgs.Empty);
        }

        public void ReplaceConfiguration(BaseApplicationConfiguration newConfiguration) => throw new NotImplementedException();

        public void RegisterConfiguration<T>()
            where T : IConfigurationFactory => throw new NotImplementedException();

        public ConfigurationStore[] GetConfigurationStores() => throw new NotImplementedException();

        public Type GetConfigurationType(string key) => throw new NotImplementedException();

        public void AddParts(IEnumerable<IConfigurationFactory> factories) => throw new NotImplementedException();
    }

    /// <summary>
    /// Minimal <see cref="IApplicationPaths"/> (same shape as the identity
    /// tests'): every path points at a throwaway temp directory.
    /// </summary>
    private sealed class StubApplicationPaths : IApplicationPaths
    {
        private static string Temp => Path.Combine(Path.GetTempPath(), "watchwise-branding-sync-tests");

        public string ProgramDataPath => Temp;

        public string WebPath => Temp;

        public string ProgramSystemPath => Temp;

        public string DataPath => Temp;

        public string ImageCachePath => Temp;

        public string PluginsPath => Temp;

        public string PluginConfigurationsPath => Temp;

        public string LogDirectoryPath => Temp;

        public string ConfigurationDirectoryPath => Temp;

        public string SystemConfigurationFilePath => Path.Combine(Temp, "system.xml");

        public string CachePath => Temp;

        public string TempDirectory => Temp;

        public string VirtualDataPath => Temp;

        public string TrickplayPath => Temp;

        public string BackupPath => Temp;

        public void MakeSanityCheckOrThrow()
        {
        }

        public void CreateAndCheckMarker(string fileName, string expectedMarker, bool overwrite)
        {
        }
    }

    /// <summary>
    /// Minimal <see cref="IXmlSerializer"/>: reads always fail (the stub plugin's
    /// config file does not exist, so BasePlugin falls back to defaults) and
    /// writes are dropped, keeping the test hermetic.
    /// </summary>
    private sealed class NoOpXmlSerializer : IXmlSerializer
    {
        public object? DeserializeFromStream(Type returnType, Stream stream) => throw new NotImplementedException();

        public void SerializeToStream(object? value, Stream stream) => throw new NotImplementedException();

        public void SerializeToFile(object? value, string file)
        {
        }

        public object? DeserializeFromFile(Type returnType, string file) => throw new NotImplementedException();

        public object? DeserializeFromBytes(Type returnType, byte[] bytes) => throw new NotImplementedException();
    }
}
