namespace Jellyfin.Plugin.Watchwise.Engine;

/// <summary>
/// The genre-diverse seed walk: picks Because You Watched Seed titles from one
/// user's watch history. Pure — no Jellyfin types. The walk semantics are the
/// UI prototype's seed-walk decision (spec #1), ported exactly: newest-first
/// walk, at most <see cref="EngineSettings.SeedsPerGenreCap"/> seeds per genre
/// (a seed counts toward every genre it carries), blocked seeds skipped with
/// the walk continuing, and no padding — if diversity cannot fill
/// <see cref="EngineSettings.MaxBecauseYouWatchedRows"/>, fewer rows show.
/// </summary>
/// <remarks>
/// <para>
/// Eligible seeds are the user's Watched library items with a last-played
/// timestamp inside the lookback window (inclusive at the window's edge,
/// matching the Taste profile) — seeds come from recent viewing only (spec
/// #1, story 18). Playback without a timestamp cannot be placed on the
/// recency list and is skipped, exactly as the Taste profile skips it.
/// </para>
/// <para>
/// Ordering is deterministic: last-played descending, then name ascending
/// case-insensitively, then id ascending — engine A's tie-break convention.
/// Degenerate knobs clamp to their lower bounds: the genre cap clamps to 1
/// and the row cap clamps to 0 (no Because You Watched rows), matching the
/// For You planner's clamping pattern.
/// </para>
/// </remarks>
public static class SeedWalk
{
    /// <summary>
    /// Selects the user's Because You Watched Seed titles, newest first,
    /// genre-diverse and capped at the configured row maximum.
    /// </summary>
    /// <param name="history">The user's watch-history snapshot.</param>
    /// <param name="library">The candidate library, supplying each seed's genres and persons.</param>
    /// <param name="settings">The engine settings; lookback, seeds-per-genre cap, and max Because You Watched rows are consumed.</param>
    /// <param name="now">Current time: the recency reference and lookback window edge.</param>
    /// <returns>The selected Seed titles, in walk order (newest first).</returns>
    public static IReadOnlyList<CandidateSnapshot> Select(
        WatchHistorySnapshot history,
        IReadOnlyCollection<CandidateSnapshot> library,
        EngineSettings settings,
        DateTime now)
    {
        var watched = WatchedPolicy.Compute(history, library);
        var itemsById = library.ToDictionary(item => item.Id);
        var lookbackStart = now.AddDays(-Math.Max(settings.LookbackDays, 1));

        // The recency list: watched library items with a timestamp inside the
        // window, newest first, deterministic tie-breaks.
        var recent = watched.LastPlayedById
            .Where(entry => entry.Value >= lookbackStart && itemsById.ContainsKey(entry.Key))
            .Select(entry => (Item: itemsById[entry.Key], LastPlayed: entry.Value))
            .OrderByDescending(entry => entry.LastPlayed)
            .ThenBy(entry => entry.Item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Item.Id)
            .Select(entry => entry.Item)
            .ToList();

        return Walk(recent, settings);
    }

    /// <summary>
    /// The genre-diverse walk over the recency-ordered seed list — the UI
    /// prototype's seed-walk decision, ported exactly. Walks newest-first,
    /// stopping at <see cref="EngineSettings.MaxBecauseYouWatchedRows"/> picks
    /// (no padding). A seed is skipped only when every genre it carries is
    /// already exhausted — at the per-genre cap — so a seed with at least one
    /// fresh genre still shows, and a genre-less seed is skipped by the same
    /// rule (zero genres, zero blocked, equal). Taking a seed counts it toward
    /// every genre it carries.
    /// </summary>
    private static List<CandidateSnapshot> Walk(IReadOnlyList<CandidateSnapshot> recent, EngineSettings settings)
    {
        var cap = Math.Max(settings.SeedsPerGenreCap, 1);
        var maxRows = Math.Max(settings.MaxBecauseYouWatchedRows, 0);
        var genreCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var picked = new List<CandidateSnapshot>();

        foreach (var seed in recent)
        {
            if (picked.Count >= maxRows)
            {
                break;
            }

            // The seed's distinct genres, case-insensitively: it counts once
            // toward each genre it carries, whatever the casing drift.
            var genres = seed.Genres.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            // Blocked only when every genre it carries is already exhausted;
            // a genre-less seed hits the same branch (0 === 0) and is skipped.
            var blockedCount = genres.Count(genre => genreCounts.GetValueOrDefault(genre) >= cap);
            if (blockedCount == genres.Count)
            {
                continue;
            }

            foreach (var genre in genres)
            {
                genreCounts[genre] = genreCounts.GetValueOrDefault(genre) + 1;
            }

            picked.Add(seed);
        }

        return picked;
    }
}
