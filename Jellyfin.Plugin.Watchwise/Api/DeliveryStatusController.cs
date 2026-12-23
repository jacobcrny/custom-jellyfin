using Jellyfin.Plugin.Watchwise.Injection;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Watchwise.Api;

/// <summary>
/// Observability endpoint for Watchwise's injection fallback chain (issue #9):
/// <c>GET /Watchwise/DeliveryStatus</c> reports which delivery path the chain
/// selected, why, what the community plugins' load states were, and what the
/// direct patch floor manager did to index.html. Admin-only — the response
/// describes server-side plugin state. Enums are serialized as strings.
/// </summary>
[ApiController]
[Route("Watchwise")]
[Authorize(Policy = Policies.RequiresElevation)]
public class DeliveryStatusController : ControllerBase
{
    private readonly WatchwiseDeliveryService _deliveryService;

    /// <summary>
    /// Initializes a new instance of the <see cref="DeliveryStatusController"/> class.
    /// </summary>
    /// <param name="deliveryService">The delivery service that owns the status.</param>
    public DeliveryStatusController(WatchwiseDeliveryService deliveryService)
    {
        _deliveryService = deliveryService;
    }

    /// <summary>
    /// Gets the delivery status. Answers 503 while the status is undetermined
    /// (the server is still starting, or the delivery setup failed — see the
    /// server log), so scripts can distinguish "not ready yet" from a real
    /// answer.
    /// </summary>
    /// <returns>The delivery status, or 503 while undetermined.</returns>
    [HttpGet("DeliveryStatus")]
    [ProducesResponseType(typeof(DeliveryStatusResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public IActionResult GetDeliveryStatus()
    {
        var status = _deliveryService.Status;
        if (status is null)
        {
            return StatusCode(
                StatusCodes.Status503ServiceUnavailable,
                new { error = "Watchwise delivery status is not yet determined (server still starting or delivery setup failed; see the server log)." });
        }

        return Ok(new DeliveryStatusResponse(
            status.Path.ToString(),
            status.Reason,
            status.IncompatibleFileTransformationWarning,
            status.FileTransformationState.ToString(),
            status.JavaScriptInjectorState.ToString(),
            status.FloorPatch.ToString()));
    }
}

/// <summary>
/// The wire shape of <c>GET /Watchwise/DeliveryStatus</c>: the delivery path,
/// the reason, any incompatible-File-Transformation warning, the community
/// plugins' observed load states, and the floor patch state — all enums as
/// strings, so the JSON is stable across releases.
/// </summary>
/// <param name="Path">The selected delivery path (FileTransformation, JavaScriptInjector, DirectPatch).</param>
/// <param name="Reason">Human-readable justification.</param>
/// <param name="IncompatibleFileTransformationWarning">Non-null when a leftover/incompatible File Transformation build was detected.</param>
/// <param name="FileTransformationState">Observed load state of the File Transformation plugin.</param>
/// <param name="JavaScriptInjectorState">Observed load state of the JavaScript Injector plugin.</param>
/// <param name="FloorPatch">What the floor patch manager did to index.html.</param>
public sealed record DeliveryStatusResponse(
    string Path,
    string Reason,
    string? IncompatibleFileTransformationWarning,
    string FileTransformationState,
    string JavaScriptInjectorState,
    string FloorPatch);