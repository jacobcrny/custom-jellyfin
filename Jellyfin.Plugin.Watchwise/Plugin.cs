using System.Globalization;
using Jellyfin.Plugin.Watchwise.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.Watchwise;

/// <summary>
/// Watchwise: personalized per-user home rows for Jellyfin 12. A For You row
/// ranked by the viewer's Taste profile, plus Because You Watched rows anchored
/// to recent Seed titles. Rows are computed server-side and exposed through the
/// plugin's own API; no Jellyfin Collections are used (ADR-0001).
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>
    /// Gets the Watchwise plugin GUID. A fresh identity replacing
    /// netflix-for-jellyfin v3, so configuration starts clean (spec #1).
    /// </summary>
    public static readonly Guid PluginId = Guid.Parse("e81f7a1e-24ab-44b5-9d77-3e99a087fd07");

    /// <summary>
    /// Initializes a new instance of the <see cref="Plugin"/> class.
    /// </summary>
    /// <param name="applicationPaths">Instance of the <see cref="IApplicationPaths"/> interface.</param>
    /// <param name="xmlSerializer">Instance of the <see cref="IXmlSerializer"/> interface.</param>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    /// <inheritdoc />
    public override string Name => "Watchwise";

    /// <inheritdoc />
    public override Guid Id => PluginId;

    /// <summary>
    /// Gets the static plugin instance, or <see langword="null"/> before the
    /// plugin has loaded.
    /// </summary>
    public static Plugin? Instance { get; private set; }

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        return
        [
            new PluginPageInfo
            {
                Name = Name,
                EmbeddedResourcePath = string.Format(CultureInfo.InvariantCulture, "{0}.Configuration.configPage.html", GetType().Namespace)
            }
        ];
    }

    /// <summary>
    /// Raised after <see cref="BasePlugin{TConfiguration}.UpdateConfiguration"/>
    /// has persisted a configuration saved through the plugin configuration API
    /// (POST /Plugins/{id}/Configuration — the config page's Save button).
    /// Watchwise's branding sync subscribes to this to converge the
    /// hide-stock-rows CSS block (issue #11); the plugin instance itself holds
    /// no service references, so the notification is static.
    /// </summary>
    public static event EventHandler? ConfigurationSaved;

    /// <inheritdoc />
    public override void UpdateConfiguration(BasePluginConfiguration configuration)
    {
        base.UpdateConfiguration(configuration);
        ConfigurationSaved?.Invoke(this, EventArgs.Empty);
    }
}
