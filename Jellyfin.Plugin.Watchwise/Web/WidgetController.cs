using Jellyfin.Plugin.Watchwise.Branding;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Watchwise.Web;

/// <summary>
/// Serves the plugin's injected widget JavaScript (<c>Web/widget.js</c>) from
/// an embedded resource, so the widget travels inside the plugin assembly and
/// needs no community-plugin dependency and no writes into jellyfin-web's
/// served files. The direct index.html patch
/// (scripts/injection/apply_patch.py) loads it with a script tag; see
/// docs/research/injection-helpers.md for why embedded-resource delivery is the most
/// self-contained option. Also serves the hide-stock-rows Branding-CSS
/// snippet (<see cref="BrandingCssBlock.Block"/>) for admins who want to
/// paste it into the server branding CSS by hand (issue #11).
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
    /// &lt;script&gt; tag cannot carry an auth header. The shipped widget
    /// (ticket #8) reads jellyfin-web's persisted credentials itself and
    /// fetches /Watchwise/Rows via raw fetch() with a hand-built
    /// Authorization header; the rows endpoint stays authenticated
    /// (ADR-0001).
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

    /// <summary>
    /// Gets the hide-stock-rows Branding-CSS snippet: the exact marker block
    /// <see cref="BrandingSyncService"/> writes into the server branding CSS
    /// when the plugin's Hide Stock Home Rows toggle is on. Anonymous on
    /// purpose — CSS carries no user data — so an admin can copy it into the
    /// branding CSS by hand (Dashboard &#8594; General &#8594; Branding)
    /// without enabling the plugin's automatic sync (issue #11).
    /// </summary>
    /// <returns>The canonical snippet, byte-identical to the synced block.</returns>
    [HttpGet("BrandingSnippet.css")]
    public ActionResult GetBrandingSnippet()
    {
        Response.Headers.CacheControl = "no-cache";
        return Content(BrandingCssBlock.Block, "text/css");
    }
}
