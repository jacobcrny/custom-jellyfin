namespace Jellyfin.Plugin.Watchwise.Engine;

/// <summary>
/// One playback fact for one item in the user's watch history.
/// Partial/resumable playback is represented as a resume position or a play
/// count without the completed flag; the watched policy counts it as played.
/// </summary>
/// <param name="ItemId">Identifier of the played item — a movie, a series, or an episode.</param>
/// <param name="Played">Whether playback is marked completed.</param>
/// <param name="PlayCount">Number of times the item has been played.</param>
/// <param name="PlaybackPositionTicks">Resume position in ticks; greater than zero for partial playback.</param>
/// <param name="LastPlayedDate">When the item was last played, if known.</param>
public sealed record PlaybackRecord(
    Guid ItemId,
    bool Played,
    int PlayCount,
    long PlaybackPositionTicks,
    DateTime? LastPlayedDate);

/// <summary>
/// Maps an episode to the series it belongs to, for the episode-to-series
/// rollup. Jellyfin records playback on episodes rather than on the series
/// itself, so the adapter supplies this mapping alongside the records.
/// </summary>
/// <param name="EpisodeId">Identifier of the episode whose playback is recorded.</param>
/// <param name="SeriesId">Identifier of the series the episode belongs to.</param>
public sealed record EpisodeRollup(Guid EpisodeId, Guid SeriesId);

/// <summary>
/// One user's watch history as ingested by the engine: the playback records
/// plus the episode-to-series rollup mapping. Strictly the requesting
/// user's own history — v2 never blends households (ADR-0001). Contains no
/// Jellyfin types.
/// </summary>
/// <param name="PlaybackRecords">The user's playback records, one per played item.</param>
/// <param name="EpisodeToSeries">Episode-to-series mappings for the rollup; empty when the history holds no episodes.</param>
public sealed record WatchHistorySnapshot(
    IReadOnlyCollection<PlaybackRecord> PlaybackRecords,
    IReadOnlyCollection<EpisodeRollup> EpisodeToSeries);