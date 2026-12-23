namespace Jellyfin.Plugin.Watchwise.Injection;

/// <summary>
/// What the floor patch manager did to jellyfin-web's index.html during
/// startup (see <see cref="WatchwiseDeliveryService"/>).
/// </summary>
public enum FloorPatchState
{
    /// <summary>The canonical block was inserted (floor path chosen, patch was missing).</summary>
    Applied,

    /// <summary>The canonical block was already present; nothing to do.</summary>
    AlreadyApplied,

    /// <summary>
    /// A community path is active; a leftover floor patch was removed so the
    /// widget script loads exactly once (issue #9: the chain never
    /// double-injects).
    /// </summary>
    RemovedLeftoverPatch,

    /// <summary>A community path is active and no floor patch was present.</summary>
    NotNeeded,

    /// <summary>The web root could not be determined; the floor patch was skipped.</summary>
    SkippedNoWebRoot,

    /// <summary>The web root has no index.html; the floor patch was skipped.</summary>
    SkippedNoIndexHtml,

    /// <summary>index.html has no closing body tag anchor; the floor patch was skipped.</summary>
    SkippedNoCloseBody,

    /// <summary>The index.html write failed (read-only web root?); details in the server log.</summary>
    Failed,
}

/// <summary>
/// The observable delivery state served at <c>GET /Watchwise/DeliveryStatus</c>
/// (admin-only) and logged at startup: which path the chain selected, why,
/// what the community plugins' load states were, and what the floor patch
/// manager did. Issue #9 requires path selection to be logged/observable and
/// incompatible-FT detections to be reported.
/// </summary>
/// <param name="Path">The selected delivery path.</param>
/// <param name="Reason">Human-readable justification.</param>
/// <param name="IncompatibleFileTransformationWarning">Non-null when a leftover/incompatible File Transformation build was detected.</param>
/// <param name="FileTransformationState">Observed load state of the File Transformation plugin.</param>
/// <param name="JavaScriptInjectorState">Observed load state of the JavaScript Injector plugin.</param>
/// <param name="FloorPatch">What the floor patch manager did to index.html.</param>
public sealed record DeliveryStatusInfo(
    DeliveryPath Path,
    string Reason,
    string? IncompatibleFileTransformationWarning,
    CommunityPluginLoadState FileTransformationState,
    CommunityPluginLoadState JavaScriptInjectorState,
    FloorPatchState FloorPatch);
