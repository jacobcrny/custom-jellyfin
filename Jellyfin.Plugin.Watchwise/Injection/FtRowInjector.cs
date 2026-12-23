using Newtonsoft.Json;

namespace Jellyfin.Plugin.Watchwise.Injection;

/// <summary>
/// The callback the File Transformation plugin invokes when it intercepts
/// jellyfin-web's index.html (registered by <see cref="WatchwiseDeliveryService"/>
/// through FT's <c>PluginInterface.RegisterTransformation</c>). File
/// Transformation resolves the callback by reflection — a static method whose
/// first parameter is deserialized from its <c>{"contents": ...}</c> JObject —
/// so the request POCO and this class must keep their shapes stable.
/// </summary>
public static class FtRowInjector
{
    /// <summary>The opening marker comment of the canonical injection block.</summary>
    public const string BeginMarker = "<!-- BEGIN Watchwise injection -->";

    /// <summary>The closing marker comment of the canonical injection block.</summary>
    public const string EndMarker = "<!-- END Watchwise injection -->";

    /// <summary>The script tag that loads the widget; identical on every delivery path.</summary>
    public const string WidgetScriptTag = "<script src=\"/Watchwise/widget.js\"></script>";

    /// <summary>The HTML anchor the injection block is inserted before.</summary>
    public const string CloseBody = "</body>";

    /// <summary>
    /// The canonical injection block: a leading newline, the marker comments,
    /// and the widget script tag, inserted immediately before the closing body
    /// tag. Byte-identical to what scripts/injection/apply_patch.py writes —
    /// the floor patch and the File Transformation path must produce the same
    /// served HTML (InjectionDeliveryTests pins the two sources together).
    /// </summary>
    public static string InjectionBlock => $"\n{BeginMarker}\n{WidgetScriptTag}\n{EndMarker}\n";

    /// <summary>
    /// Transforms jellyfin-web's index.html by inserting the widget script tag
    /// before the closing body tag. Idempotent and marker-aware: content that
    /// already carries the block (or even the bare script tag — the direct
    /// floor patch may already be on disk) is returned unchanged, so the chain
    /// can never double-inject. Content without a closing body tag anchor is
    /// returned unchanged (File Transformation serves the original).
    /// </summary>
    /// <param name="request">The transformation request; File Transformation
    /// populates <see cref="FtTransformationRequest.Contents"/> from its
    /// <c>contents</c> JSON property.</param>
    /// <returns>The transformed HTML, the unchanged HTML, or null (which makes
    /// File Transformation serve the original content).</returns>
    public static string? TransformIndexHtml(FtTransformationRequest? request)
    {
        var contents = request?.Contents;
        if (contents is null)
        {
            return null;
        }

        if (contents.Contains(BeginMarker, StringComparison.Ordinal)
            || contents.Contains(WidgetScriptTag, StringComparison.Ordinal))
        {
            return contents;
        }

        var closeIndex = contents.IndexOf(CloseBody, StringComparison.Ordinal);
        if (closeIndex < 0)
        {
            return contents;
        }

        return string.Concat(contents.AsSpan(0, closeIndex), InjectionBlock, contents.AsSpan(closeIndex));
    }
}

/// <summary>
/// The parameter shape File Transformation's reflection callback expects: its
/// <c>{"contents": ...}</c> JObject is deserialized into this type (Newtonsoft
/// matches the <c>contents</c> JSON property to <see cref="Contents"/>).
/// </summary>
public sealed class FtTransformationRequest
{
    /// <summary>Gets or sets the intercepted file contents (index.html).</summary>
    [JsonProperty("contents")]
    public string? Contents { get; set; }
}
