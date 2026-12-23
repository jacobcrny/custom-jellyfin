namespace Jellyfin.Plugin.Watchwise.Engine;

/// <summary>
/// One engine run's inputs: the requesting user's watch-history snapshot,
/// the candidate library the run considers, the engine settings, and the
/// current time. Pure — no Jellyfin types; the row service bundles the
/// provider's inputs with its clock into this shape.
/// </summary>
/// <param name="History">The user's watch-history snapshot.</param>
/// <param name="Library">The candidate library: movies and series the run considers.</param>
/// <param name="Settings">The engine settings; all knobs are consumed across the planner, seed walk, and row ranking.</param>
/// <param name="Now">Current time: the recency reference and lookback window edge.</param>
public sealed record EngineInputs(
    WatchHistorySnapshot History,
    IReadOnlyCollection<CandidateSnapshot> Library,
    EngineSettings Settings,
    DateTime Now);