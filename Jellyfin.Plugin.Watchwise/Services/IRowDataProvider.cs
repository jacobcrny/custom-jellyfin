using Jellyfin.Plugin.Watchwise.Engine;

namespace Jellyfin.Plugin.Watchwise.Services;

/// <summary>
/// One user's engine inputs, gathered at the Jellyfin boundary: the user's
/// watch-history snapshot, the candidate library the run considers (queried
/// as the requesting user), and the engine settings from configuration. Pure
/// data — the seam between the Jellyfin adapter and the pure engine.
/// </summary>
/// <param name="History">The requesting user's watch history.</param>
/// <param name="Library">Movies and series the user can access.</param>
/// <param name="Settings">The engine settings mapped from plugin configuration.</param>
public sealed record RowEngineInputs(
    WatchHistorySnapshot History,
    IReadOnlyCollection<CandidateSnapshot> Library,
    EngineSettings Settings);

/// <summary>
/// The row service's boundary to Jellyfin: builds one user's engine inputs.
/// The real implementation queries the library as the requesting user
/// (strict per-user scoping, ADR-0001); tests fake this boundary to count
/// builds and pin the cache contract without a server.
/// </summary>
public interface IRowDataProvider
{
    /// <summary>
    /// Builds the engine inputs for one user: their watch history, the
    /// candidate library they can access, and the configured engine settings.
    /// </summary>
    /// <param name="userId">The requesting user's id.</param>
    /// <returns>The engine inputs for the run.</returns>
    RowEngineInputs Build(Guid userId);
}