using Newtonsoft.Json.Linq;

namespace Jellyfin.Plugin.Watchwise.Injection;

/// <summary>
/// Builds the registration payloads the community plugins' PluginInterface
/// methods expect. Both plugins deserialize the JObject with Newtonsoft
/// (case-insensitive property matching against their payload models), so the
/// keys below are pinned exactly as their models declare them —
/// InjectionDeliveryTests pins the key sets.
/// </summary>
public static class InjectionPayloads
{
    /// <summary>
    /// Watchwise's stable File Transformation transformation id. File
    /// Transformation keys transformations by (path, id) and ignores a
    /// re-registration with the same id, so a fixed id keeps restarts
    /// idempotent. Distinct from the known plugin GUIDs (FT:
    /// 5e87cc92-571a-4d8d-8d98-d2d4147f9f90, JSI: f5a34f7b-...,
    /// netflix-for-jellyfin v3: f5ea0a45-...).
    /// </summary>
    public static Guid FileTransformationId { get; } = Guid.Parse("3d9b0c58-64f1-4a6a-89c4-02e6f51a7d93");

    /// <summary>
    /// The anchored regex matching only jellyfin-web's index.html. File
    /// Transformation normalizes patterns with TrimStart('/') and matches the
    /// relative path after /web/ (e.g. "index.html"). Anchored on purpose:
    /// FT issue #86 — unanchored patterns collide with other plugins'
    /// transforms.
    /// </summary>
    public const string FileTransformationPattern = @"^index\.html$";

    /// <summary>
    /// The stable JavaScript Injector script id. JSI persists registrations in
    /// its plugin configuration and updates in place on a re-registration with
    /// the same id, so restarts never accumulate duplicates.
    /// </summary>
    public const string JavaScriptInjectorScriptId = "watchwise-rows";

    /// <summary>The widget URL every delivery path loads.</summary>
    public const string WidgetUrl = "/Watchwise/widget.js";

    /// <summary>
    /// Builds the File Transformation <c>RegisterTransformation</c> payload:
    /// an assembly-reflection callback into <see cref="FtRowInjector"/>.
    /// </summary>
    /// <returns>The JObject payload.</returns>
    public static JObject BuildFileTransformationPayload() => new()
    {
        ["id"] = FileTransformationId.ToString(),
        ["fileNamePattern"] = FileTransformationPattern,

        // FT resolves the callback assembly by exact Assembly.FullName across
        // all load contexts; computing it from our own assembly keeps the
        // version/culture/token part correct across releases.
        ["callbackAssembly"] = typeof(FtRowInjector).Assembly.FullName,
        ["callbackClass"] = typeof(FtRowInjector).FullName,
        ["callbackMethod"] = nameof(FtRowInjector.TransformIndexHtml),
    };

    /// <summary>
    /// Builds the JavaScript Injector <c>RegisterScript</c> payload: the
    /// widget as a root-relative src script. requiresAuthentication stays
    /// false by decision (ticket #8): the widget gates its own rendering on
    /// the auth state it reads from localStorage (jellyfin_credentials) and
    /// sends the MediaBrowser auth header itself, so its behavior is
    /// identical on every delivery path — File Transformation and the direct
    /// index.html patch have no auth-gating concept at all, and flipping this
    /// flag would make the JSI path diverge (InjectionDeliveryTests pins
    /// RequiresAuthentication as false).
    /// </summary>
    /// <returns>The JObject payload.</returns>
    public static JObject BuildJavaScriptInjectorPayload() => new()
    {
        ["id"] = JavaScriptInjectorScriptId,
        ["name"] = "Watchwise Rows Widget",
        ["src"] = WidgetUrl,
        ["module"] = false,
        ["enabled"] = true,
        ["requiresAuthentication"] = false,
        ["pluginId"] = Plugin.PluginId.ToString(),
        ["pluginName"] = "Watchwise",
        ["pluginVersion"] = typeof(Plugin).Assembly.GetName().Version?.ToString(3) ?? "0.0.0",
    };
}
