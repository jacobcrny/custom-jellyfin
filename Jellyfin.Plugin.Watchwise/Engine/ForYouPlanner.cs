namespace Jellyfin.Plugin.Watchwise.Engine;

/// <summary>
/// The For You planner: watch-history snapshot + candidate-library snapshot
/// + settings in, ranked For You Candidates out. Pure — no Jellyfin types.
/// Ported from netflix-for-jellyfin v3's RecommendationPlanner scoring
/// shape, scoped to the single For You row v2 renders (row assembly and
/// cross-row dedup belong to engine B, ticket #6).
/// </summary>
/// <remarks>
/// <para>
/// With a Taste profile that carries signal, candidates are scored against
/// it — <c>3 × the profile's genre weights for shared genres + 2 × the
/// profile's person weights for shared persons</c>, matched
/// case-insensitively — and only candidates scoring above zero that also
/// clear the rating bar surface. Unrated candidates never clear the bar.
/// </para>
/// <para>
/// With no signal at all (no timestamped in-window playback), the planner
/// cold-starts instead: the highest-rated unwatched titles keep the home
/// screen useful, and the rating bar does not apply (spec #1, story 8).
/// A profile with signal but zero overlap yields an empty result — the
/// popularity fallback exists only for genuinely new accounts.
/// </para>
/// <para>
/// Ordering is deterministic throughout: score descending, then rating
/// descending (unrated last), then name ascending case-insensitively, then
/// id ascending. The result is capped at the configured candidates per row.
/// </para>
/// </remarks>
public static class ForYouPlanner
{
    /// <summary>Scoring weight for each shared genre (v3's value).</summary>
    private const int GenreWeight = 3;

    /// <summary>Scoring weight for each shared person (v3's value).</summary>
    private const int PersonWeight = 2;

    /// <summary>
    /// Plans the For You row: watches nothing, ranks unwatched library
    /// items against the user's recency-weighted Taste profile, or falls
    /// back to cold start when the profile carries no signal.
    /// </summary>
    /// <param name="history">The user's watch-history snapshot.</param>
    /// <param name="library">The candidate library: movies and series the run considers.</param>
    /// <param name="settings">The engine settings; lookback, rating bar, and row cap are consumed.</param>
    /// <param name="now">Current time: the recency reference.</param>
    /// <returns>The ranked For You Candidates, capped at the configured row size.</returns>
    public static IReadOnlyList<CandidateSnapshot> Plan(
        WatchHistorySnapshot history,
        IReadOnlyCollection<CandidateSnapshot> library,
        EngineSettings settings,
        DateTime now)
    {
        var perRow = Math.Max(settings.CandidatesPerRow, 1);

        var watched = WatchedPolicy.Compute(history, library);
        var pool = library.Where(item => !watched.WatchedIds.Contains(item.Id)).ToList();
        var profile = TasteProfile.Build(watched, library, settings, now);

        var ranked = profile.HasSignal
            ? ScoredAgainstProfile(profile, pool, settings.RatingBar)
            : ColdStart(pool);

        return ranked.Take(perRow).ToList();
    }

    /// <summary>
    /// Scores the pool against the Taste profile: shared genres and persons
    /// sum their profile weights (genre weight 3, person weight 2), and only
    /// candidates scoring above zero that clear the rating bar survive.
    /// </summary>
    private static List<CandidateSnapshot> ScoredAgainstProfile(
        TasteProfile profile,
        IReadOnlyCollection<CandidateSnapshot> pool,
        float ratingBar) =>
        pool
            .Select(item => (Item: item, Score: Score(profile, item)))
            .Where(entry => entry.Score > 0 && entry.Item.CommunityRating >= ratingBar)
            .OrderByDescending(entry => entry.Score)
            .ThenByDescending(entry => entry.Item.CommunityRating ?? float.NegativeInfinity)
            .ThenBy(entry => entry.Item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Item.Id)
            .Select(entry => entry.Item)
            .ToList();

    /// <summary>
    /// Cold start for accounts with no usable taste signal: the
    /// highest-rated unwatched titles, rating bar ignored, unrated last.
    /// </summary>
    private static List<CandidateSnapshot> ColdStart(IReadOnlyCollection<CandidateSnapshot> pool) =>
        pool
            .OrderByDescending(item => item.CommunityRating ?? float.NegativeInfinity)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Id)
            .ToList();

    /// <summary>
    /// Scores one candidate against the Taste profile: 3 per shared genre
    /// plus 2 per shared person, using the profile's recency weights. The
    /// profile's keys compare case-insensitively, so matching cannot miss
    /// on casing drift.
    /// </summary>
    private static double Score(TasteProfile profile, CandidateSnapshot item)
    {
        var genres = item.Genres.Sum(genre => profile.GenreWeights.GetValueOrDefault(genre));
        var persons = (item.Persons ?? Array.Empty<string>()).Sum(person => profile.PersonWeights.GetValueOrDefault(person));

        return GenreWeight * genres + PersonWeight * persons;
    }
}