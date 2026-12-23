namespace Jellyfin.Plugin.Watchwise.Engine;

/// <summary>
/// A weighted summary of one user's watched titles: per-genre and per-person
/// weights built from the user's watch history, in which recent activity
/// weighs more than old activity (spec #1, story 6; GLOSSARY: Taste profile).
/// Contains no Jellyfin types.
/// </summary>
/// <remarks>
/// <para>
/// Recency weighting is exponential decay: each watched item inside the
/// lookback window contributes <c>0.5^(age in days / half-life)</c> weight
/// to every genre and every person it carries, so an item watched today
/// weighs 1.0 and the same item watched one half-life ago weighs 0.5.
/// Playback outside the lookback window shapes nothing, and playback
/// without a last-played timestamp cannot be recency-ranked and is skipped
/// — it still marks its item Watched, it just contributes no taste.
/// </para>
/// <para>
/// Genre and person keys compare case-insensitively, matching the scoring
/// side's case-insensitive matching (v3's Rule: genres and persons are
/// matched case-insensitively).
/// </para>
/// </remarks>
/// <param name="GenreWeights">Per-genre recency weights, case-insensitive keys; empty when nothing usable was watched.</param>
/// <param name="PersonWeights">Per-person recency weights, case-insensitive keys.</param>
public sealed record TasteProfile(
    IReadOnlyDictionary<string, double> GenreWeights,
    IReadOnlyDictionary<string, double> PersonWeights)
{
    /// <summary>
    /// The recency half-life in days: an item watched this many days ago
    /// weighs half as much as one watched today. With the default 30-day
    /// lookback window the profile spans roughly four half-lives.
    /// </summary>
    public const double RecencyHalfLifeDays = 7.0;

    /// <summary>
    /// Gets a value indicating whether the profile carries any taste signal
    /// at all — the cold-start test for the For You planner.
    /// </summary>
    public bool HasSignal => GenreWeights.Count > 0 || PersonWeights.Count > 0;

    /// <summary>
    /// Builds the Taste profile from one run's watch facts: every watched
    /// item inside the lookback window (inclusive at the window's edge) in
    /// <see cref="EngineRun.RecentInWindow"/> contributes its decay weight
    /// to each of its genres and persons. Items the library does not carry
    /// cannot contribute genres or persons and are already absent from the
    /// run's recent list.
    /// </summary>
    /// <param name="run">The run's watch facts from <see cref="EngineRun.For"/>.</param>
    /// <param name="now">Current time: the recency reference.</param>
    /// <returns>The weighted Taste profile.</returns>
    public static TasteProfile Build(EngineRun run, DateTime now)
    {
        var genreWeights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var personWeights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        foreach (var watch in run.RecentInWindow)
        {
            var ageDays = Math.Max((now - watch.LastPlayed).TotalDays, 0);
            var weight = Math.Pow(0.5, ageDays / RecencyHalfLifeDays);

            foreach (var genre in watch.Item.Genres)
            {
                genreWeights[genre] = genreWeights.GetValueOrDefault(genre) + weight;
            }

            foreach (var person in watch.Item.Persons ?? Array.Empty<string>())
            {
                personWeights[person] = personWeights.GetValueOrDefault(person) + weight;
            }
        }

        return new TasteProfile(genreWeights, personWeights);
    }
}