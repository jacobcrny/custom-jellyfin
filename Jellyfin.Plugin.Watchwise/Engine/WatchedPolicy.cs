namespace Jellyfin.Plugin.Watchwise.Engine;

/// <summary>
/// The user's Watched state for one engine run: the ids of items the user
/// has watched, plus each item's last-played timestamp — the maximum across
/// the user's records and, for series, across episodes — when known.
/// </summary>
/// <param name="WatchedIds">Ids of the Watched items.</param>
/// <param name="LastPlayedById">Last-played timestamp per item, normalized to UTC; items played without a timestamp are absent.</param>
public sealed record WatchedState(
    IReadOnlyCollection<Guid> WatchedIds,
    IReadOnlyDictionary<Guid, DateTime> LastPlayedById);

/// <summary>
/// The watched policy: turns one user's watch-history snapshot into Watched
/// state. Pure — no Jellyfin types. Ported from netflix-for-jellyfin v3's
/// WatchedPolicy, reduced to the single-user shape v2 needs (ADR-0001: the
/// API queries the library as the requesting user, so the engine only ever
/// sees one user's history).
/// </summary>
/// <remarks>
/// Two rules carry over from v3 unchanged: the counts-as-played rule (a
/// resume position or a play count without the completed flag still counts
/// as played) and the episode-to-series rollup (Jellyfin records playback
/// on episodes rather than on the series itself, so a played episode makes
/// its series Watched — but only when that series is in the candidate
/// library). Timestamps are normalized to UTC: Jellyfin stores naive
/// timestamps as UTC, so Unspecified values are treated as UTC and Local
/// values are converted.
/// </remarks>
public static class WatchedPolicy
{
    /// <summary>
    /// Computes the user's Watched state for the candidate library: the ids
    /// of items the user has watched, plus each item's last-played timestamp
    /// — the maximum across the user's records and, for series, across
    /// episodes — normalized to UTC when known.
    /// </summary>
    /// <param name="history">The user's watch-history snapshot.</param>
    /// <param name="library">The candidate library: movies and series the run considers. Only these items can become Watched, and only these series receive the episode rollup.</param>
    /// <returns>The user's Watched state.</returns>
    public static WatchedState Compute(WatchHistorySnapshot history, IReadOnlyCollection<CandidateSnapshot> library)
    {
        var watched = new HashSet<Guid>();
        var lastPlayed = new Dictionary<Guid, DateTime>();
        var libraryIds = library.Select(item => item.Id).ToHashSet();
        var seriesIds = library
            .Where(item => item.Kind == ItemKind.Series)
            .Select(item => item.Id)
            .ToHashSet();
        var seriesIdByEpisodeId = history.EpisodeToSeries.ToDictionary(rollup => rollup.EpisodeId, rollup => rollup.SeriesId);

        foreach (var record in history.PlaybackRecords)
        {
            if (!CountsAsPlayback(record))
            {
                continue;
            }

            // Direct playback of a library item — a movie, or a series whose
            // playback was recorded on the series itself.
            if (libraryIds.Contains(record.ItemId))
            {
                MarkWatched(watched, lastPlayed, record.ItemId, record.LastPlayedDate);
                continue;
            }

            // Episode-to-series rollup: a played episode makes its series
            // Watched — but only when that series is in the library, and the
            // episode never surfaces as a watched item of its own.
            if (seriesIdByEpisodeId.TryGetValue(record.ItemId, out var seriesId)
                && seriesIds.Contains(seriesId))
            {
                MarkWatched(watched, lastPlayed, seriesId, record.LastPlayedDate);
            }
        }

        return new WatchedState(watched, lastPlayed);
    }

    /// <summary>
    /// Whether a playback record counts as played. Partial/resumable playback
    /// counts as played — the same rule v3 applied to every watch semantic.
    /// </summary>
    private static bool CountsAsPlayback(PlaybackRecord record) =>
        record.Played || record.PlayCount > 0 || record.PlaybackPositionTicks > 0;

    /// <summary>
    /// Marks an item Watched and records its last-played timestamp as the
    /// maximum seen so far. Jellyfin stores naive timestamps as UTC; Local
    /// values are converted, Unspecified values are treated as UTC. Playback
    /// without a timestamp is simply not recency-ranked.
    /// </summary>
    private static void MarkWatched(
        HashSet<Guid> watched,
        Dictionary<Guid, DateTime> lastPlayed,
        Guid itemId,
        DateTime? lastPlayedDate)
    {
        watched.Add(itemId);
        if (lastPlayedDate is not { } played)
        {
            return;
        }

        var utc = played.Kind switch
        {
            DateTimeKind.Local => played.ToUniversalTime(),
            DateTimeKind.Unspecified => DateTime.SpecifyKind(played, DateTimeKind.Utc),
            _ => played
        };

        if (!lastPlayed.TryGetValue(itemId, out var current) || utc > current)
        {
            lastPlayed[itemId] = utc;
        }
    }
}