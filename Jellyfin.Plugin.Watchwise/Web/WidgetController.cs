using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Watchwise.Web;

/// <summary>
/// Serves the plugin's injected widget JavaScript (<c>Web/widget.js</c>) from
/// an embedded resource, so the widget travels inside the plugin assembly and
/// needs no community-plugin dependency and no writes into jellyfin-web's
/// served files. The direct index.html patch
/// (scripts/injection/apply_patch.py) loads it with a script tag; see
/// injection-helpers.md for why embedded-resource delivery is the most
/// self-contained option.
/// </summary>
[ApiController]
[Route("Watchwise")]
[AllowAnonymous]
public class WidgetController : ControllerBase
{
    /// <summary>
    /// The embedded resource's logical name (assembly RootNamespace + path).
    /// </summary>
    private const string WidgetResourceName = "Jellyfin.Plugin.Watchwise.Web.widget.js";

    /// <summary>
    /// Gets the widget JavaScript. Anonymous on purpose: the injected
    /// &lt;script&gt; tag cannot carry an auth header, and the tracer widget
    /// only renders hardcoded placeholder data (ticket #4). The real rows
    /// endpoint stays authenticated (ADR-0001); ticket #8's widget fetches it
    /// through ApiClient once the script has loaded.
    /// </summary>
    /// <returns>The widget script, or 404 when the embedded resource is missing.</returns>
    [HttpGet("widget.js")]
    public ActionResult GetWidgetScript()
    {
        var stream = typeof(WidgetController).Assembly.GetManifestResourceStream(WidgetResourceName);
        if (stream is null)
        {
            return NotFound();
        }

        // Unversioned URL, so revalidate instead of caching long-term (same
        // reasoning as the JavaScript Injector plugin's asset endpoints).
        Response.Headers.CacheControl = "no-cache";
        return new FileStreamResult(stream, "application/javascript");
    }
}
