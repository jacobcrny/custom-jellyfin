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
        int maxBecauseYouWatchedRows = EngineSettings.DefaultMaxBecauseYouWatchedRows,
        bool enableForYou = true,
        bool enableBecauseYouWatched = true) =>
        new(lookbackDays, ratingBar, candidatesPerRow, seedsPerGenreCap, maxBecauseYouWatchedRows, enableForYou, enableBecauseYouWatched);

    private static IReadOnlyList<Row> Assemble(
        WatchHistorySnapshot history,
        IReadOnlyCollection<CandidateSnapshot> library,
        EngineSettings? settings = null) =>
        RowAssembler.Assemble(new EngineInputs(history, library, settings ?? Settings(), Now));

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

    [Fact]
    public void Assemble_NeverPlacesWatchedTitlesInAnyRow()
    {
        // Watched titles are excluded everywhere: the highly-rated watched
        // Drama title would top every row if it were eligible, but only the
        // unwatched Drama match shows — in the For You row, and the Drama
        // Seed's row is suppressed once nothing unplaced remains.
        var seedDrama = Item(name: "Seed Drama", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"), communityRating: 9.5f);
        var watchedTop = Item(name: "Watched Top", genres: ["Drama"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"), communityRating: 9.9f);
        var freshDrama = Item(name: "Fresh Drama", genres: ["Drama"], communityRating: 8.5f);
        var history = History(
            (seedDrama.Id, Now.AddHours(-1)),
            (watchedTop.Id, Now.AddHours(-2)));

        var result = Assemble(history, [seedDrama, watchedTop, freshDrama]);

        Assert.DoesNotContain(watchedTop.Id, result.SelectMany(row => row.Candidates).Select(item => item.Id));
        Assert.Equal([freshDrama.Id], result.SelectMany(row => row.Candidates).Select(item => item.Id));
    }

    [Fact]
    public void Assemble_PlacesATitleInAtMostOneRowWithForYouWinning()
    {
        // Cross-row dedup: the bridge title matches the Taste profile AND
        // both seeds, but the For You row claims it first (cap 1) and the
        // Because You Watched rows show what is left — the bridge never
        // repeats, and each row respects the cap.
        var seedDrama = Item(name: "Seed Drama", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var seedComedy = Item(name: "Seed Comedy", genres: ["Comedy"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var bridge = Item(name: "Bridge", genres: ["Drama", "Comedy"], communityRating: 8.5f);
        var dramaOnly = Item(name: "Drama Only", genres: ["Drama"], communityRating: 8.2f);
        var comedyOnly = Item(name: "Comedy Only", genres: ["Comedy"], communityRating: 8.0f);
        var history = History(
            (seedDrama.Id, Now.AddHours(-1)),
            (seedComedy.Id, Now.AddHours(-2)));

        var result = Assemble(history, [seedDrama, seedComedy, bridge, dramaOnly, comedyOnly], Settings(candidatesPerRow: 1));

        Assert.Equal(
            ["For You", "Because You Watched — Seed Drama", "Because You Watched — Seed Comedy"],
            result.Select(row => row.Heading));
        Assert.Equal([bridge.Id], result[0].Candidates.Select(item => item.Id));
        Assert.Equal([dramaOnly.Id], result[1].Candidates.Select(item => item.Id));
        Assert.Equal([comedyOnly.Id], result[2].Candidates.Select(item => item.Id));
        var placements = result.SelectMany(row => row.Candidates).Select(item => item.Id).ToList();
        Assert.Equal(placements.Count, placements.Distinct().Count());
    }

    [Fact]
    public void Assemble_AppliesTheRatingBarIncludingTheBoundaryAndDropsUnrated()
    {
        // The rating bar is strict and inclusive at the boundary: a 7.0
        // Drama title clears it, a 6.9 does not, and an unrated title never
        // clears an active bar — in the For You row or a Because You
        // Watched row.
        var seedDrama = Item(name: "Seed Drama", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var top = Item(name: "Top", genres: ["Drama"], communityRating: 9.0f);
        var boundary = Item(name: "Boundary", genres: ["Drama"], communityRating: 7.0f);
        var below = Item(name: "Below", genres: ["Drama"], communityRating: 6.9f);
        var unrated = Item(name: "Unrated", genres: ["Drama"], communityRating: null);
        var history = History((seedDrama.Id, Now.AddHours(-1)));

        var result = Assemble(history, [seedDrama, top, boundary, below, unrated]);

        var ids = result.SelectMany(row => row.Candidates).Select(item => item.Id).ToList();
        Assert.DoesNotContain(below.Id, ids);
        Assert.DoesNotContain(unrated.Id, ids);
        Assert.Contains(boundary.Id, ids);
        Assert.Equal([top.Id, boundary.Id], result[0].Candidates.Select(item => item.Id));
    }

    [Fact]
    public void Assemble_CapsEachRowAtCandidatesPerRow()
    {
        // The per-row cap truncates each row independently: with a cap of 2
        // the For You row carries the two highest-rated Drama matches and
        // the Because You Watched row carries the third — no row exceeds
        // the cap, and the ordering inside each row is stable.
        var seedDrama = Item(name: "Seed Drama", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var first = Item(name: "First", genres: ["Drama"], communityRating: 9.0f);
        var second = Item(name: "Second", genres: ["Drama"], communityRating: 8.5f);
        var third = Item(name: "Third", genres: ["Drama"], communityRating: 8.0f);
        var history = History((seedDrama.Id, Now.AddHours(-1)));

        var result = Assemble(history, [seedDrama, first, second, third], Settings(candidatesPerRow: 2));

        Assert.Equal([first.Id, second.Id], result[0].Candidates.Select(item => item.Id));
        Assert.Equal([third.Id], result[1].Candidates.Select(item => item.Id));
    }

    [Fact]
    public void Assemble_StopsBecauseYouWatchedRowsAtTheConfiguredMaximum()
    {
        // The max Because You Watched rows knob gates the seed walk at
        // assembly level: with a maximum of 1 row, only the newest seed's
        // Because You Watched row shows even though a second fresh genre is
        // available — and the For You row still leads.
        var seedDrama = Item(name: "Seed Drama", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var seedComedy = Item(name: "Seed Comedy", genres: ["Comedy"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var dramaA = Item(name: "Drama A", genres: ["Drama"], communityRating: 9.0f);
        var dramaB = Item(name: "Drama B", genres: ["Drama"], communityRating: 8.0f);
        var comedyA = Item(name: "Comedy A", genres: ["Comedy"], communityRating: 8.5f);
        var history = History(
            (seedDrama.Id, Now.AddHours(-1)),
            (seedComedy.Id, Now.AddHours(-2)));

        var result = Assemble(history, [seedDrama, seedComedy, dramaA, dramaB, comedyA], Settings(candidatesPerRow: 1, maxBecauseYouWatchedRows: 1));

        Assert.Equal(["For You", "Because You Watched — Seed Drama"], result.Select(row => row.Heading));
        Assert.Equal([dramaA.Id], result[0].Candidates.Select(item => item.Id));
        Assert.Equal([dramaB.Id], result[1].Candidates.Select(item => item.Id));
    }

    [Fact]
    public void Assemble_DisablingBecauseYouWatchedSuppressesEverySeedRow()
    {
        // Spec #1, story 15 (ticket #10): with the Because You Watched
        // toggle off the seed loop is skipped entirely — the page is the
        // For You row alone even though a fresh Seed title is available
        // and Foxtrot would ground its row.
        var omega = Item(name: "Omega", genres: ["Sci-Fi", "Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"), communityRating: 8.5f);
        var delta = Item(name: "Delta", genres: ["Sci-Fi"], communityRating: 8.0f);
        var echo = Item(name: "Echo", genres: ["Sci-Fi"], communityRating: 7.5f);
        var foxtrot = Item(name: "Foxtrot", genres: ["Drama"], communityRating: 7.2f);
        var history = History((omega.Id, Now.AddHours(-1)));

        var result = Assemble(history, [omega, delta, echo, foxtrot], Settings(candidatesPerRow: 2, enableBecauseYouWatched: false));

        var row = Assert.Single(result);
        Assert.Equal(Row.ForYouHeading, row.Heading);
        Assert.Equal([delta.Id, echo.Id], row.Candidates.Select(item => item.Id));
    }

    [Fact]
    public void Assemble_DisablingBothTogglesYieldsNoRows()
    {
        // Composition pin for ticket #10: the two toggles gate independent
        // blocks, so disabling both assembles nothing — the admin can
        // shape the home screen down to an empty Watchwise page (spec #1,
        // story 15).
        var omega = Item(name: "Omega", genres: ["Sci-Fi"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"), communityRating: 8.5f);
        var delta = Item(name: "Delta", genres: ["Sci-Fi"], communityRating: 8.0f);
        var history = History((omega.Id, Now.AddHours(-1)));

        var result = Assemble(history, [omega, delta], Settings(enableForYou: false, enableBecauseYouWatched: false));

        Assert.Empty(result);
    }

    [Fact]
    public void Assemble_DisablingForYouSuppressesTheRowAndFreesItsTitlesForBecauseYouWatched()
    {
        // Spec #1, story 15 (ticket #10): with the For You toggle off the
        // For You row is never assembled — and because its titles never
        // enter the placed set either, the Seed's row can carry them: Delta
        // and Echo, which the For You row would have claimed, now fill the
        // Because You Watched row instead of being displaced by it.
        var omega = Item(name: "Omega", genres: ["Sci-Fi", "Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"), communityRating: 8.5f);
        var delta = Item(name: "Delta", genres: ["Sci-Fi"], communityRating: 8.0f);
        var echo = Item(name: "Echo", genres: ["Sci-Fi"], communityRating: 7.5f);
        var foxtrot = Item(name: "Foxtrot", genres: ["Drama"], communityRating: 7.2f);
        var history = History((omega.Id, Now.AddHours(-1)));

        var result = Assemble(history, [omega, delta, echo, foxtrot], Settings(candidatesPerRow: 2, enableForYou: false));

        var row = Assert.Single(result);
        Assert.Equal(Row.BecauseYouWatchedHeading("Omega"), row.Heading);
        Assert.Equal([delta.Id, echo.Id], row.Candidates.Select(item => item.Id));
    }

    [Fact]
    public void Assemble_SuppressesUngroundedSeedRowsWithoutBackfill()
    {
        // An ungrounded Seed shows no row: the Horror seed has no candidate
        // to ground a row with, and the Drama seed's only match is already
        // placed in the For You row — so neither Because You Watched row
        // appears, and nothing is padded in with arbitrary unwatched titles
        // (the mystery title matches nothing and stays out).
        var seedDrama = Item(name: "Seed Drama", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var seedHorror = Item(name: "Seed Horror", genres: ["Horror"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var dramaOk = Item(name: "Drama Ok", genres: ["Drama"], communityRating: 8.0f);
        var mysteryFresh = Item(name: "Mystery Fresh", genres: ["Mystery"], communityRating: 9.5f);
        var history = History(
            (seedDrama.Id, Now.AddHours(-1)),
            (seedHorror.Id, Now.AddHours(-2)));

        var result = Assemble(history, [seedDrama, seedHorror, dramaOk, mysteryFresh]);

        Assert.Single(result);
        Assert.Equal("For You", result[0].Heading);
        Assert.Equal([dramaOk.Id], result[0].Candidates.Select(item => item.Id));
        Assert.DoesNotContain(mysteryFresh.Id, result.SelectMany(row => row.Candidates).Select(item => item.Id));
    }

    [Fact]
    public void Assemble_RollsUpEpisodePlaybackToItsSeriesSeed()
    {
        // Jellyfin records playback on episodes, not on the series itself:
        // a played episode with a rollup mapping makes its series Watched,
        // and the series — not the episode — becomes the Because You
        // Watched seed, grounding the row under the series' title. The
        // episode never surfaces as a candidate of its own.
        var seriesSeed = Item(name: "Series Seed", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"), kind: ItemKind.Series);
        var episodeId = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var dramaA = Item(name: "Drama A", genres: ["Drama"], communityRating: 9.0f);
        var dramaB = Item(name: "Drama B", genres: ["Drama"], communityRating: 8.0f);
        var history = HistoryWithEpisodes(
            [(episodeId, Now.AddHours(-1))],
            [new EpisodeRollup(episodeId, seriesSeed.Id)]);

        var result = Assemble(history, [seriesSeed, dramaA, dramaB], Settings(candidatesPerRow: 1));

        Assert.Equal(["For You", "Because You Watched — Series Seed"], result.Select(row => row.Heading));
        Assert.Equal([dramaA.Id], result[0].Candidates.Select(item => item.Id));
        Assert.Equal([dramaB.Id], result[1].Candidates.Select(item => item.Id));
        var ids = result.SelectMany(row => row.Candidates).Select(item => item.Id).ToList();
        Assert.DoesNotContain(episodeId, ids);
        Assert.DoesNotContain(seriesSeed.Id, ids);
    }
}
