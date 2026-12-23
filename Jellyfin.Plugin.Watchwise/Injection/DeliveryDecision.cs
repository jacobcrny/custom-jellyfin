namespace Jellyfin.Plugin.Watchwise.Injection;

/// <summary>
/// The outcome of <see cref="DeliveryDecision.Decide"/>: which delivery path
/// the chain selected, why, and — when a leftover/incompatible File
/// Transformation build was detected — a warning to report (issue #9:
/// "never silently ignored").
/// </summary>
/// <param name="Path">The selected delivery path.</param>
/// <param name="Reason">Human-readable justification, logged at information level.</param>
/// <param name="IncompatibleFileTransformationWarning">Non-null when the File
/// Transformation plugin is present but failed to load; logged at warning level.</param>
public sealed record DeliveryDecisionResult(
    DeliveryPath Path,
    string Reason,
    string? IncompatibleFileTransformationWarning);

/// <summary>
/// Pure decision logic for the injection fallback chain (Seam A — no Jellyfin
/// types, fully unit-testable): File Transformation first, JavaScript Injector
/// second, direct index.html patch as the floor. A community plugin that is
/// merely disabled is skipped without a warning; one that failed to load is
/// skipped with a warning (a leftover wrong-ABI build is the common cause on
/// Jellyfin 12, and must never be silently ignored).
/// </summary>
public static class DeliveryDecision
{
    /// <summary>
    /// Decides the delivery path from the probe observations.
    /// </summary>
    /// <param name="observations">The observed load states of the chain's community plugins.</param>
    /// <returns>The decision: path, reason, and any incompatible-FT warning.</returns>
    /// <exception cref="ArgumentNullException">When <paramref name="observations"/> is null.</exception>
    public static DeliveryDecisionResult Decide(DeliveryObservations observations)
    {
        ArgumentNullException.ThrowIfNull(observations);

        // Issue #9: a leftover File Transformation build that failed to load
        // (wrong ABI is the common cause on Jellyfin 12) must be reported,
        // never silently ignored. A disabled FT is a deliberate admin choice
        // and does not warrant a warning.
        string? incompatibleWarning = observations.FileTransformation == CommunityPluginLoadState.Failed
            ? "The File Transformation plugin is present but failed to load (a leftover build for a different Jellyfin version/ABI is the common cause); Watchwise cannot deliver through it and fell back to the next chain link."
            : null;

        if (observations.FileTransformation == CommunityPluginLoadState.Loaded)
        {
            return new DeliveryDecisionResult(
                DeliveryPath.FileTransformation,
                "File Transformation plugin is loaded; the chain will register through its PluginInterface.",
                incompatibleWarning);
        }

        if (observations.JavaScriptInjector == CommunityPluginLoadState.Loaded)
        {
            var jsiReason = "JavaScript Injector plugin is loaded; the chain will register /Watchwise/widget.js through its PluginInterface.";
            if (observations.FileTransformation == CommunityPluginLoadState.Failed)
            {
                jsiReason += " File Transformation was skipped because it failed to load.";
            }
            else if (observations.FileTransformation == CommunityPluginLoadState.Disabled)
            {
                jsiReason += " File Transformation is disabled by the administrator; the chain moved to JavaScript Injector.";
            }

            return new DeliveryDecisionResult(DeliveryPath.JavaScriptInjector, jsiReason, incompatibleWarning);
        }

        // Neither community plugin can deliver: the direct index.html patch floor.
        string ftClause = observations.FileTransformation switch
        {
            CommunityPluginLoadState.Failed => "File Transformation is present but failed to load",
            CommunityPluginLoadState.Disabled => "File Transformation is disabled by the administrator",
            _ => "File Transformation is not installed",
        };
        string jsiClause = observations.JavaScriptInjector switch
        {
            CommunityPluginLoadState.Failed => "JavaScript Injector is present but failed to load",
            CommunityPluginLoadState.Disabled => "JavaScript Injector is disabled by the administrator",
            _ => "JavaScript Injector is not installed",
        };

        return new DeliveryDecisionResult(
            DeliveryPath.DirectPatch,
            $"{ftClause} and {jsiClause}; using the direct index.html patch floor.",
            incompatibleWarning);
    }
}
