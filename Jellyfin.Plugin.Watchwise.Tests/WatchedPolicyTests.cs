using Jellyfin.Plugin.Watchwise.Engine;

namespace Jellyfin.Plugin.Watchwise.Tests;

/// <summary>
/// External-behaviour tests for the watched policy: which items count as
/// Watched for the user and when each was last played, as decided by
/// <see cref="WatchedPolicy"/>. Pure records only — no Jellyfin types or
/// mocks are involved. Ported from netflix-for-jellyfin v3's
/// WatchedPolicyTests, reduced to single-user semantics: v2 is strictly
/// per-user (ADR-0001), so the policy consumes one user's watch-history
/// snapshot rather than a household of records.
/// </summary>
public class WatchedPolicyTests
{
    private static CandidateSnapshot Item(ItemKind kind = ItemKind.Movie) =>
        new(Guid.NewGuid(), kind, "Title", [], Persons: null);

    private static WatchHistorySnapshot History(
        params PlaybackRecord[] records) =>
        new(records, []);

    [Fact]
    public void Compute_MarksACandidateWatchedWhenTheUserPlayedIt()
    {
        var movie = Item();
        var played = new DateTime(2026, 3, 1, 10, 30, 0, DateTimeKind.Utc);

        var state = WatchedPolicy.Compute(
            History(new PlaybackRecord(movie.Id, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: played)),
            [movie]);

        Assert.Contains(movie.Id, state.WatchedIds);
        Assert.Equal(played, state.LastPlayedById[movie.Id]);
    }

    [Fact]
    public void Compute_CountsPartialPlaybackAsWatched()
    {
        // Once the user has started a title, it is Watched for them: a
        // resume position or a play count without the completed flag still
        // counts as played.
        var resumed = Item();
        var playedThroughCount = Item(ItemKind.Series);

        var state = WatchedPolicy.Compute(
            History(
                new PlaybackRecord(resumed.Id, Played: false, PlayCount: 0, PlaybackPositionTicks: 12345, LastPlayedDate: null),
                new PlaybackRecord(playedThroughCount.Id, Played: false, PlayCount: 2, PlaybackPositionTicks: 0, LastPlayedDate: null)),
            [resumed, playedThroughCount]);

        Assert.Contains(resumed.Id, state.WatchedIds);
        Assert.Contains(playedThroughCount.Id, state.WatchedIds);
    }

    [Fact]
    public void Compute_RollsUpEpisodePlaybackToTheSeries()
    {
        // Jellyfin records playback on episodes rather than on the series
        // itself: one played episode makes the series Watched — and the
        // episode never surfaces as a watched item of its own.
        var series = Item(ItemKind.Series);
        var episodeId = Guid.NewGuid();
        var played = new DateTime(2026, 5, 4, 20, 0, 0, DateTimeKind.Utc);

        var state = WatchedPolicy.Compute(
            new WatchHistorySnapshot(
                [new PlaybackRecord(episodeId, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: played)],
                [new EpisodeRollup(episodeId, series.Id)]),
            [series]);

        Assert.Contains(series.Id, state.WatchedIds);
        Assert.DoesNotContain(episodeId, state.WatchedIds);
        Assert.Equal(played, state.LastPlayedById[series.Id]);
    }

    [Fact]
    public void Compute_MarksADirectlyPlayedSeriesWatched()
    {
        // Playback recorded on the series itself counts directly, without
        // any episode rollup.
        var series = Item(ItemKind.Series);

        var state = WatchedPolicy.Compute(
            History(new PlaybackRecord(series.Id, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: null)),
            [series]);

        Assert.Contains(series.Id, state.WatchedIds);
    }

    [Fact]
    public void Compute_DoesNotRollUpEpisodesOfSeriesOutsideTheLibrary()
    {
        var episodeId = Guid.NewGuid();
        var otherSeriesId = Guid.NewGuid();

        var state = WatchedPolicy.Compute(
            new WatchHistorySnapshot(
                [new PlaybackRecord(episodeId, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: null)],
                [new EpisodeRollup(episodeId, otherSeriesId)]),
            []);

        Assert.Empty(state.WatchedIds);
    }

    [Fact]
    public void Compute_DoesNotRollUpEpisodesToNonSeriesCandidates()
    {
        // The rollup is episode→series: a candidate that is not a series
        // never receives rolled-up episode playback.
        var movie = Item();
        var episodeId = Guid.NewGuid();

        var state = WatchedPolicy.Compute(
            new WatchHistorySnapshot(
                [new PlaybackRecord(episodeId, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: null)],
                [new EpisodeRollup(episodeId, movie.Id)]),
            [movie]);

        Assert.DoesNotContain(movie.Id, state.WatchedIds);
    }

    [Fact]
    public void Compute_IgnoresRecordsWithoutAnyPlayback()
    {
        var movie = Item();

        var state = WatchedPolicy.Compute(
            History(new PlaybackRecord(movie.Id, Played: false, PlayCount: 0, PlaybackPositionTicks: 0, LastPlayedDate: null)),
            [movie]);

        Assert.Empty(state.WatchedIds);
        Assert.Empty(state.LastPlayedById);
    }

    [Fact]
    public void Compute_KeepsTheMaximumLastPlayedAcrossEpisodes()
    {
        var series = Item(ItemKind.Series);
        var firstEpisodeId = Guid.NewGuid();
        var secondEpisodeId = Guid.NewGuid();
        var later = new DateTime(2026, 7, 10, 19, 45, 0, DateTimeKind.Utc);
        var earlier = new DateTime(2026, 7, 3, 21, 0, 0, DateTimeKind.Utc);

        var state = WatchedPolicy.Compute(
            new WatchHistorySnapshot(
                [
                    new PlaybackRecord(firstEpisodeId, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: later),
                    new PlaybackRecord(secondEpisodeId, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: earlier),
                ],
                [new EpisodeRollup(firstEpisodeId, series.Id), new EpisodeRollup(secondEpisodeId, series.Id)]),
            [series]);

        Assert.Equal(later, state.LastPlayedById[series.Id]);
    }

    [Fact]
    public void Compute_TreatsUnspecifiedTimestampsAsUtc()
    {
        // Jellyfin stores naive timestamps as UTC: an Unspecified value is
        // normalized to the same instant, tagged UTC, so recency compares soundly.
        var movie = Item();
        var naive = new DateTime(2026, 8, 14, 9, 5, 0, DateTimeKind.Unspecified);

        var state = WatchedPolicy.Compute(
            History(new PlaybackRecord(movie.Id, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: naive)),
            [movie]);

        var stored = state.LastPlayedById[movie.Id];
        Assert.Equal(DateTimeKind.Utc, stored.Kind);
        Assert.Equal(new DateTime(2026, 8, 14, 9, 5, 0, DateTimeKind.Utc), stored);
    }

    [Fact]
    public void Compute_NormalizesLocalTimestampsToUtc()
    {
        var movie = Item();
        var local = new DateTime(2026, 9, 1, 18, 30, 0, DateTimeKind.Local);

        var state = WatchedPolicy.Compute(
            History(new PlaybackRecord(movie.Id, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: local)),
            [movie]);

        var stored = state.LastPlayedById[movie.Id];
        Assert.Equal(DateTimeKind.Utc, stored.Kind);
        Assert.Equal(local.ToUniversalTime(), stored);
    }

    [Fact]
    public void Compute_LeavesLastPlayedUnknownWhenNoTimestampIsKnown()
    {
        // Playback without a timestamp is simply not recency-ranked; the
        // Taste profile then weighs nothing for such an item.
        var movie = Item();

        var state = WatchedPolicy.Compute(
            History(new PlaybackRecord(movie.Id, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: null)),
            [movie]);

        Assert.Contains(movie.Id, state.WatchedIds);
        Assert.Empty(state.LastPlayedById);
    }
}