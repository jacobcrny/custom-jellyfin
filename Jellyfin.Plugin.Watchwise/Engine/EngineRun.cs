namespace Jellyfin.Plugin.Watchwise.Engine;

/// <summary>
/// A watched library item inside the lookback window, paired with its
/// last-played timestamp — the shape the Taste profile and the seed walk
/// consume from one run's watch facts.
/// </summary>
/// <param name="Item">The watched library item.</param>
/// <param name="LastPlayed">When the item was last played, normalized to UTC.</param>
public sealed record RecentWatch(CandidateSnapshot Item, DateTime LastPlayed);

/// <summary>
/// The watch facts one engine run derives once: the user's Watched state
/// plus the watched items inside the lookback window (inclusive at the
/// window's edge), in watch-history order. <see cref="For"/> computes them
/// from one run's inputs — the watched policy and the lookback-window shape
/// are evaluated once per assembly and shared by the row assembler, the For
/// You planner, and the seed walk. Pure — no Jellyfin types.
/// </summary>
/// <param name="Watched">The user's Watched state.</param>
/// <param name="RecentInWindow">The watched items inside the lookback window that the library carries, in the order the watch history records them.</param>
public sealed record EngineRun(
    WatchedState Watched,
    IReadOnlyList<RecentWatch> RecentInWindow)
{
    /// <summary>
    /// Derives one run's watch facts: computes the Watched state, then
    /// collects the watched items inside the lookback window that the
    /// library carries.
    /// </summary>
    /// <param name="inputs">The inputs of the run.</param>
    /// <returns>The run's watch facts.</returns>
    public static EngineRun For(EngineInputs inputs)
    {
        var watched = WatchedPolicy.Compute(inputs.History, inputs.Library);
        var itemsById = inputs.Library.ToDictionary(item => item.Id);
        var lookbackStart = inputs.Now.AddDays(-Math.Max(inputs.Settings.LookbackDays, 1));

        // The window's edge is inclusive, matching v3's seed semantics;
        // items the library does not carry cannot contribute.
        var recent = watched.LastPlayedById
            .Where(entry => entry.Value >= lookbackStart && itemsById.ContainsKey(entry.Key))
            .Select(entry => new RecentWatch(itemsById[entry.Key], entry.Value))
            .ToList();

        return new EngineRun(watched, recent);
    }
}