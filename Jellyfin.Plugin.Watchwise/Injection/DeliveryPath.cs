namespace Jellyfin.Plugin.Watchwise.Injection;

/// <summary>
/// The delivery paths of Watchwise's injection fallback chain (issue #9), in
/// preference order:
/// <list type="number">
/// <item>
/// <description><b>File Transformation</b> — the community File Transformation
/// plugin transforms jellyfin-web's index.html at request time; no disk writes.</description>
/// </item>
/// <item>
/// <description><b>JavaScript Injector</b> — the community JavaScript Injector
/// plugin injects a loader that pulls /Watchwise/widget.js through its script
/// endpoints.</description>
/// </item>
/// <item>
/// <description><b>Direct patch (floor)</b> — the plugin patches jellyfin-web's
/// index.html on disk itself (the same canonical block
/// scripts/injection/apply_patch.py writes), used when no community plugin can
/// deliver.</description>
/// </item>
/// </list>
/// All three paths load the identical <c>/Watchwise/widget.js</c>, so the
/// rendered Rows are the same wherever the chain lands.
/// </summary>
public enum DeliveryPath
{
    /// <summary>The File Transformation plugin is loaded and was registered with.</summary>
    FileTransformation,

    /// <summary>The JavaScript Injector plugin is loaded and was registered with.</summary>
    JavaScriptInjector,

    /// <summary>No usable community plugin: the direct index.html patch floor is active.</summary>
    DirectPatch,
}
