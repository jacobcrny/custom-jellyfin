using Jellyfin.Plugin.Watchwise.Engine;

namespace Jellyfin.Plugin.Watchwise.Tests;

/// <summary>
/// External-behaviour tests for row assembly: watch-history snapshot +
/// candidate-library snapshot + settings in, assembled Rows out — the For You
/// row first (from the For You planner), then Because You Watched rows in
/// seed-recency order, fixed headings, cross-row dedup with For You winning
/// ties, per-row caps, the rating bar, and empty-row suppression. Pure
/// records only — no Jellyfin types or mocks are involved.
/// </summary>
public class RowAssemblerTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 3, 0, 0, DateTimeKind.Utc);

    private static CandidateSnapshot Item(
        string name = "",
        string[]? genres = null,
        string[]? persons = null,
        Guid? id = null,
        ItemKind kind = ItemKind.Movie,
        float? communityRating = 8.0f) => new(
            id ?? Guid.NewGuid(),
            kind,
            name,
            genres ?? [],
            persons,
            communityRating);

    private static WatchHistorySnapshot History(params (Guid ItemId, DateTime LastPlayed)[] played) =>
        new(
            played
                .Select(entry => new PlaybackRecord(entry.ItemId, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: entry.LastPlayed))
                .ToList(),
            []);

    private static WatchHistorySnapshot HistoryWithEpisodes(
        (Guid ItemId, DateTime LastPlayed)[] played,
        EpisodeRollup[] rollups) =>
        new(
            played
                .Select(entry => new PlaybackRecord(entry.ItemId, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: entry.LastPlayed))
                .ToList(),
            rollups);

    private static EngineSettings Settings(
        int lookbackDays = EngineSettings.DefaultLookbackDays,
        float ratingBar = EngineSettings.DefaultRatingBar,
        int candidatesPerRow = EngineSettings.DefaultCandidatesPerRow,
        int seedsPerGenreCap = EngineSettings.DefaultSeedsPerGenreCap,
        int maxBecauseYouWatchedRows = EngineSettings.DefaultMaxBecauseYouWatchedRows) =>
        new(lookbackDays, ratingBar, candidatesPerRow, seedsPerGenreCap, maxBecauseYouWatchedRows);

    private static IReadOnlyList<Row> Assemble(
        WatchHistorySnapshot history,
        IReadOnlyCollection<CandidateSnapshot> library,
        EngineSettings? settings = null) =>
        RowAssembler.Assemble(history, library, settings ?? Settings(), Now);

    [Fact]
    public void Assemble_PutsForYouFirstThenBecauseYouWatchedRowsInSeedRecencyOrder()
    {
        // The tracer bullet: the For You row leads, then one Because You
        // Watched row per Seed title in seed-recency order (newest seed
        // first) — whatever order the library carries them in. With a
        // candidates-per-row cap of 1, the For You row takes the newest
        // Drama match and the Because You Watched rows show what is left.
        var dramaSeed = Item(name: "Drama Seed", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var comedySeed = Item(name: "Comedy Seed", genres: ["Comedy"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var dramaOne = Item(name: "Drama One", genres: ["Drama"]);
        var dramaTwo = Item(name: "Drama Two", genres: ["Drama"]);
        var comedyOne = Item(name: "Comedy One", genres: ["Comedy"]);
        var history = History(
            (dramaSeed.Id, Now.AddHours(-1)),
            (comedySeed.Id, Now.AddHours(-2)));

        var result = Assemble(history, [comedySeed, dramaOne, comedyOne, dramaSeed, dramaTwo], Settings(candidatesPerRow: 1));

        Assert.Equal(
            ["For You", "Because You Watched — Drama Seed", "Because You Watched — Comedy Seed"],
            result.Select(row => row.Heading));
        Assert.Equal([dramaOne.Id], result[0].Candidates.Select(item => item.Id));
        Assert.Equal([dramaTwo.Id], result[1].Candidates.Select(item => item.Id));
        Assert.Equal([comedyOne.Id], result[2].Candidates.Select(item => item.Id));
    }

    [Fact]
    public void Assemble_ColdStartProducesTheForYouRowOnly()
    {
        // Spec #1, story 8: with no watch history there are no Seed titles,
        // so the page is the cold-start For You row alone — highest-rated
        // unwatched titles first.
        var top = Item(name: "Top", genres: ["Drama"], communityRating: 9.5f);
        var second = Item(name: "Second", genres: ["Drama"], communityRating: 8.5f);

        var result = Assemble(History(), [top, second]);

        Assert.Single(result);
        Assert.Equal("For You", result[0].Heading);
        Assert.Equal([top.Id, second.Id], result[0].Candidates.Select(item => item.Id));
    }
}
