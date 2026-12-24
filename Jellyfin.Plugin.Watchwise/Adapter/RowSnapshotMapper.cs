using Jellyfin.Data.Enums;
using Jellyfin.Plugin.Watchwise.Configuration;
using Jellyfin.Plugin.Watchwise.Engine;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;

namespace Jellyfin.Plugin.Watchwise.Adapter;

/// <summary>
/// The adapter's pure mapping layer: Jellyfin types in, engine snapshots out.
/// Keeps the mapping semantics — which item kinds become Candidates, how
/// playback facts and episode rollups are carried, how configuration becomes
/// <see cref="EngineSettings"/> — testable without a running server, while
/// the Jellyfin query glue around it stays thin.
/// </summary>
/// <remarks>
/// Episodes never map to Candidates: episodes exist only inside the watch
/// history (playback records plus the episode-to-series rollup), so a series
/// is the only form a TV title can take in a Candidate list — a series
/// renders as itself, never as episodes (spec #1, story 4; ADR-0001).
/// </remarks>
public static class RowSnapshotMapper
{
    /// <summary>
    /// Maps one accessible library item to a Candidate snapshot: movies and
    /// series map with their kind preserved; every other item kind — notably
    /// episodes — maps to <see langword="null"/> and never becomes a
    /// Candidate.
    /// </summary>
    /// <param name="item">The library item the user can access.</param>
    /// <param name="personNames">Credited person names per item id, or null when the lookup ran without credits.</param>
    /// <returns>The Candidate snapshot, or null when the item is not a movie or series.</returns>
    public static CandidateSnapshot? ToCandidate(BaseItem item, IReadOnlyDictionary<Guid, IReadOnlyList<string>>? personNames)
    {
        var kind = item.GetBaseItemKind() switch
        {
            BaseItemKind.Movie => ItemKind.Movie,
            BaseItemKind.Series => ItemKind.Series,
            _ => (ItemKind?)null,
        };

        if (kind is null)
        {
            return null;
        }

        var persons = personNames is not null && personNames.TryGetValue(item.Id, out var credited) ? credited : null;

        return new CandidateSnapshot(
            item.Id,
            kind.Value,
            item.Name,
            item.Genres ?? [],
            persons,
            item.CommunityRating,
            item.ProductionYear,
            item.SortName);
    }

    /// <summary>
    /// Maps one item's user data to a playback record, carrying the facts
    /// verbatim: the watched policy (partial playback counts as played) and
    /// the episode rollup decide what the record means.
    /// </summary>
    /// <param name="itemId">Identifier of the played item.</param>
    /// <param name="userData">The user's data for the item.</param>
    /// <returns>The playback record.</returns>
    public static PlaybackRecord ToPlaybackRecord(Guid itemId, UserItemData userData) =>
        new(
            itemId,
            userData.Played,
            userData.PlayCount,
            userData.PlaybackPositionTicks,
            userData.LastPlayedDate);

    /// <summary>
    /// Maps one episode to its episode-to-series rollup entry: playback
    /// recorded on the episode rolls up to the series it belongs to.
    /// </summary>
    /// <param name="episode">The episode whose playback may be recorded.</param>
    /// <returns>The rollup entry.</returns>
    public static EpisodeRollup ToEpisodeRollup(Episode episode) =>
        new(episode.Id, episode.SeriesId);

    /// <summary>
    /// Maps the plugin configuration onto the engine settings, knob for knob.
    /// </summary>
    /// <param name="configuration">The plugin configuration.</param>
    /// <returns>The engine settings.</returns>
    public static EngineSettings ToEngineSettings(PluginConfiguration configuration) =>
        new(
            configuration.LookbackDays,
            configuration.RatingBar,
            configuration.CandidatesPerRow,
            configuration.SeedsPerGenreCap,
            configuration.MaxBecauseYouWatchedRows,
            configuration.EnableForYou,
            configuration.EnableBecauseYouWatched);
}