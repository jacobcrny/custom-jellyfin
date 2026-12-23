namespace Jellyfin.Plugin.Watchwise.Injection;

/// <summary>
/// How a community plugin involved in Watchwise's delivery chain fared at
/// probe time (see <see cref="WatchwiseDeliveryService"/>).
/// </summary>
public enum CommunityPluginLoadState
{
    /// <summary>No such plugin was found among the registered/loaded plugins.</summary>
    NotInstalled,

    /// <summary>The plugin loaded successfully and can be asked to inject.</summary>
    Loaded,

    /// <summary>
    /// The plugin is present but failed to load (wrong ABI, corrupt build,
    /// ...) — e.g. a leftover File Transformation build for another Jellyfin
    /// major version. Never silently ignored: the delivery decision reports it.
    /// </summary>
    Failed,

    /// <summary>
    /// The plugin is deliberately disabled by the administrator; this is not
    /// an error and produces no warning.
    /// </summary>
    Disabled,
}

/// <summary>
/// The probe results the delivery decision is made from. Pure data — no
/// Jellyfin types — so <see cref="DeliveryDecision"/> is unit-testable
/// (Seam A).
/// </summary>
/// <param name="FileTransformation">Load state of the File Transformation plugin.</param>
/// <param name="JavaScriptInjector">Load state of the JavaScript Injector plugin.</param>
public sealed record DeliveryObservations(
    CommunityPluginLoadState FileTransformation,
    CommunityPluginLoadState JavaScriptInjector);
