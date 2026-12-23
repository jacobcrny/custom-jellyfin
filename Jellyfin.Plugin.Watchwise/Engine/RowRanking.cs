namespace Jellyfin.Plugin.Watchwise.Engine;

/// <summary>
/// A candidate paired with the values the deterministic row ordering
/// consumes — its overlap score and its community rating — so the ordering
/// chain lives in one place. Internal: the engine's public surface keeps
/// returning plain candidates.
/// </summary>
/// <param name="Item">The candidate.</param>
/// <param name="Score">The candidate's overlap score against the Taste profile or its Seed title.</param>
/// <param name="Rating">The candidate's community rating, if any.</param>
internal readonly record struct RankedCandidate(CandidateSnapshot Item, double Score, float? Rating);

/// <summary>
/// The engine's shared scoring constants and deterministic row ordering,
/// used by the For You planner and the Because You Watched ranking.
/// </summary>
internal static class RowRanking
{
    /// <summary>Scoring weight for each shared genre (v3's value).</summary>
    internal const int GenreWeight = 3;

    /// <summary>Scoring weight for each shared person (v3's value).</summary>
    internal const int PersonWeight = 2;

    /// <summary>
    /// Orders ranked candidates deterministically: score descending, then
    /// rating descending (unrated last), then name ascending
    /// case-insensitively, then id ascending.
    /// </summary>
    internal static IOrderedEnumerable<RankedCandidate> OrderDescending(this IEnumerable<RankedCandidate> candidates) =>
        candidates
            .OrderByDescending(candidate => candidate.Score)
            .ThenByDescending(candidate => candidate.Rating ?? float.NegativeInfinity)
            .ThenBy(candidate => candidate.Item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(candidate => candidate.Item.Id);
}