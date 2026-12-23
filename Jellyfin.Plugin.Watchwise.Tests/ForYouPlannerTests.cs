using Jellyfin.Plugin.Watchwise.Engine;

namespace Jellyfin.Plugin.Watchwise.Tests;

/// <summary>
/// External-behaviour tests for the For You planner: watch-history snapshot +
/// candidate-library snapshot + settings in, ranked For You Candidates out.
/// Covers the scoring shape ported from v3's RecommendationPlannerTests
/// (genre/person weights, rating bar, caps, deterministic tie-breaks), the
/// recency-weighted Taste profile, the lookback window, the episode-aggregated
/// watched policy, and the cold-start fallback. Pure records only — no
/// Jellyfin types or mocks are involved.
/// </summary>
public class ForYouPlannerTests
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
        int candidatesPerRow = EngineSettings.DefaultCandidatesPerRow) =>
        new(lookbackDays, ratingBar, candidatesPerRow, EngineSettings.DefaultSeedsPerGenreCap, EngineSettings.DefaultMaxBecauseYouWatchedRows);

    private static IReadOnlyList<CandidateSnapshot> Plan(
        WatchHistorySnapshot history,
        IReadOnlyCollection<CandidateSnapshot> library,
        EngineSettings? settings = null)
    {
        var inputs = new EngineInputs(history, library, settings ?? Settings(), Now);
        return ForYouPlanner.Plan(inputs, EngineRun.For(inputs));
    }

    [Fact]
    public void Plan_RanksAnUnwatchedMatchAgainstTheTasteProfile()
    {
        // The tracer bullet: one recent watched title, one similar unwatched
        // match — the For You ranking surfaces the match.
        var seed = Item(name: "Dark Matter", genres: ["Drama"], id: Guid.Parse("77777777-7777-7777-7777-777777777777"));
        var match = Item(name: "Interstellar", genres: ["Drama", "Sci-Fi"]);
        var history = History((seed.Id, Now.AddHours(-3)));

        var result = Plan(history, [seed, match]);

        Assert.Equal([match.Id], result.Select(item => item.Id));
    }

    [Fact]
    public void Plan_NeverSurfacesWatchedTitles()
    {
        // Watched titles leave the Candidate pool: the user's own history
        // never ranks against them again.
        var watched = Item(name: "Watched", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var fresh = Item(name: "Fresh", genres: ["Drama"]);
        var history = History((watched.Id, Now.AddHours(-1)));

        var result = Plan(history, [watched, fresh]);

        Assert.Equal([fresh.Id], result.Select(item => item.Id));
        Assert.DoesNotContain(watched.Id, result.Select(item => item.Id));
    }

    [Fact]
    public void Plan_NeverSurfacesEpisodes()
    {
        // Episode playback rolls up to its series: the series counts as
        // Watched and never surfaces as episodes; an unwatched series from
        // another show still ranks as a Candidate.
        var watchedSeries = Item(name: "Watched Series", genres: ["Drama"], kind: ItemKind.Series, id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var freshSeries = Item(name: "Fresh Series", genres: ["Drama"], kind: ItemKind.Series, id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var episodeId = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var history = HistoryWithEpisodes(
            [(episodeId, Now.AddHours(-1))],
            [new EpisodeRollup(episodeId, watchedSeries.Id)]);

        var result = Plan(history, [watchedSeries, freshSeries]);

        Assert.Equal([freshSeries.Id], result.Select(item => item.Id));
        Assert.DoesNotContain(episodeId, result.Select(item => item.Id));
    }

    [Fact]
    public void Plan_TreatsAnUnwatchedSeriesLikeAMovie()
    {
        // Series expand into Candidates the same way movies do: an unwatched
        // series sharing the Taste profile's genre ranks on its overlap.
        var seed = Item(name: "Seed", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var series = Item(name: "Series Match", genres: ["Drama"], kind: ItemKind.Series);
        var history = History((seed.Id, Now.AddHours(-1)));

        var result = Plan(history, [seed, series]);

        Assert.Equal([series.Id], result.Select(item => item.Id));
    }

    [Fact]
    public void Plan_RanksBySharedGenreOverlap()
    {
        // More shared genres means a higher score: the two-genre candidate
        // outranks the one-genre candidate.
        var seed = Item(name: "Seed", genres: ["Action", "Sci-Fi"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var twoGenres = Item(name: "Two", genres: ["Action", "Sci-Fi", "Drama"]);
        var oneGenre = Item(name: "One", genres: ["Action"]);
        var history = History((seed.Id, Now.AddHours(-1)));

        var result = Plan(history, [seed, twoGenres, oneGenre]);

        Assert.Equal([twoGenres.Id, oneGenre.Id], result.Select(item => item.Id));
    }

    [Fact]
    public void Plan_DropsCandidatesWithoutAnyOverlap()
    {
        // A candidate sharing neither genre nor person with the Taste profile
        // scores zero and never surfaces, while grounded candidates do.
        var seed = Item(name: "Seed", genres: ["Drama"], persons: ["Alice"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var grounded = Item(name: "Grounded", genres: ["Drama"]);
        var unrelated = Item(name: "Unrelated", genres: ["Comedy"], persons: ["Bob"]);
        var history = History((seed.Id, Now.AddHours(-1)));

        var result = Plan(history, [seed, grounded, unrelated]);

        Assert.Equal([grounded.Id], result.Select(item => item.Id));
    }

    [Fact]
    public void Plan_RanksBySharedPersonAlone()
    {
        // Shared cast is a signal on its own: with no genre overlap, two
        // shared persons outrank one, and a non-shared person grounds nothing.
        var seed = Item(name: "Seed", genres: ["Drama"], persons: ["Alice", "Bob"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var twoShared = Item(name: "Two", persons: ["Alice", "Bob"]);
        var oneShared = Item(name: "One", persons: ["Bob"]);
        var noneShared = Item(name: "None", persons: ["Carol"]);
        var history = History((seed.Id, Now.AddHours(-1)));

        var result = Plan(history, [seed, twoShared, oneShared, noneShared]);

        Assert.Equal([twoShared.Id, oneShared.Id], result.Select(item => item.Id));
    }

    [Fact]
    public void Plan_WeightsGenreOverlapAbovePersonOverlap()
    {
        // Scores pin the weights (genre = 3, person = 2): one genre + one
        // person = 5 beats two persons = 4 beats one genre = 3.
        var seed = Item(name: "Seed", genres: ["Drama"], persons: ["Alice", "Bob"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var genreAndPerson = Item(name: "GP", genres: ["Drama"], persons: ["Alice"]);
        var twoPersons = Item(name: "PP", persons: ["Alice", "Bob"]);
        var oneGenre = Item(name: "OG", genres: ["Drama"]);
        var history = History((seed.Id, Now.AddHours(-1)));

        var result = Plan(history, [seed, genreAndPerson, twoPersons, oneGenre]);

        Assert.Equal([genreAndPerson.Id, twoPersons.Id, oneGenre.Id], result.Select(item => item.Id));
    }

    [Fact]
    public void Plan_MatchesGenresAndPersonsCaseInsensitively()
    {
        var seed = Item(name: "Seed", genres: ["action"], persons: ["Jane Doe"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var candidate = Item(name: "Candidate", genres: ["Action"], persons: ["jane doe"]);
        var history = History((seed.Id, Now.AddHours(-1)));

        var result = Plan(history, [seed, candidate]);

        Assert.Equal([candidate.Id], result.Select(item => item.Id));
    }

    [Fact]
    public void Plan_EnforcesTheRatingBar()
    {
        // The 7.0 bar is strict: a candidate below it — or unrated — never
        // surfaces even with full genre overlap; exactly 7.0 clears it.
        var seed = Item(name: "Seed", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var below = Item(name: "Below", genres: ["Drama"], communityRating: 6.9f);
        var atBar = Item(name: "At Bar", genres: ["Drama"], communityRating: 7.0f);
        var unrated = Item(name: "Unrated", genres: ["Drama"], communityRating: null);
        var history = History((seed.Id, Now.AddHours(-1)));

        var result = Plan(history, [seed, below, atBar, unrated]);

        Assert.Equal([atBar.Id], result.Select(item => item.Id));
    }

    [Fact]
    public void Plan_WeighsRecentTasteAboveOldTaste()
    {
        // The recency-weighted Taste profile decides between overlapping
        // candidates: a drama watched two days ago outweighs a comedy
        // watched twenty days ago, so the drama match ranks first even
        // though both matches share the same rating.
        var recentSeed = Item(name: "Recent Drama Seed", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var olderSeed = Item(name: "Older Comedy Seed", genres: ["Comedy"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var dramaMatch = Item(name: "Drama Match", genres: ["Drama"], communityRating: 8.0f);
        var comedyMatch = Item(name: "Comedy Match", genres: ["Comedy"], communityRating: 8.0f);
        var history = History(
            (recentSeed.Id, Now.AddDays(-2)),
            (olderSeed.Id, Now.AddDays(-20)));

        var result = Plan(history, [recentSeed, olderSeed, dramaMatch, comedyMatch]);

        Assert.Equal([dramaMatch.Id, comedyMatch.Id], result.Select(item => item.Id));
    }

    [Fact]
    public void Plan_FallsBackToColdStartWhenHistoryIsOutsideTheLookbackWindow()
    {
        // The lookback window scopes the Taste profile, not the watched
        // policy: history that is all older than the window leaves the
        // profile without signal, so the planner falls back to cold start
        // even though watch history exists.
        var stale = Item(name: "Stale Watch", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var comedy = Item(name: "Comedy High", genres: ["Comedy"], communityRating: 9.0f);
        var drama = Item(name: "Drama Match", genres: ["Drama"], communityRating: 7.5f);
        var history = History((stale.Id, Now.AddDays(-31)));

        var result = Plan(history, [stale, comedy, drama]);

        Assert.Equal([comedy.Id, drama.Id], result.Select(item => item.Id));
    }

    [Fact]
    public void Plan_ReturnsHighestRatedUnwatchedTitlesOnColdStart()
    {
        // Spec #1, story 8: with no usable history the home screen stays
        // useful — cold start returns the highest-rated unwatched titles,
        // with unrated titles last.
        var top = Item(name: "Top", genres: ["Drama"], communityRating: 9.5f);
        var second = Item(name: "Second", genres: ["Drama"], communityRating: 8.5f);
        var third = Item(name: "Third", genres: ["Drama"], communityRating: 7.0f);
        var unrated = Item(name: "Unrated", genres: ["Drama"], communityRating: null);

        var result = Plan(History(), [top, second, third, unrated]);

        Assert.Equal([top.Id, second.Id, third.Id, unrated.Id], result.Select(item => item.Id));
    }

    [Fact]
    public void Plan_ColdStartIgnoresTheRatingBar()
    {
        // A brand-new account has no history to build taste from; cold
        // start still returns useful candidates even when every title
        // sits below the rating bar.
        var best = Item(name: "Best", genres: ["Drama"], communityRating: 6.5f);
        var worse = Item(name: "Worse", genres: ["Drama"], communityRating: 5.0f);

        var result = Plan(History(), [best, worse]);

        Assert.Equal([best.Id, worse.Id], result.Select(item => item.Id));
    }

    [Fact]
    public void Plan_DoesNotColdStartWhenTheProfileHasSignal()
    {
        // Cold start only fires when there is no usable history. Once the
        // Taste profile carries signal, a candidate with no overlap scores
        // zero and stays out — there is no popularity fallback.
        var seed = Item(name: "Seed", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var unrelated = Item(name: "Unrelated", genres: ["Comedy"], communityRating: 9.5f);
        var history = History((seed.Id, Now.AddDays(-1)));

        var result = Plan(history, [seed, unrelated]);

        Assert.Empty(result);
    }

    [Fact]
    public void Plan_CapsAtCandidatesPerRow()
    {
        // The row cap (default 8) truncates the ranked list: with ten
        // equal candidates only the first eight surface.
        var seed = Item(name: "Seed", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var candidates = Enumerable.Range(1, 10)
            .Select(index => Item(name: $"Candidate {index:D2}", genres: ["Drama"]))
            .ToList();
        var history = History((seed.Id, Now.AddDays(-1)));

        var result = Plan(history, [seed, .. candidates]);

        Assert.Equal(8, result.Count);
        Assert.Equal(
            ["Candidate 01", "Candidate 02", "Candidate 03", "Candidate 04", "Candidate 05", "Candidate 06", "Candidate 07", "Candidate 08"],
            result.Select(item => item.Name));
    }

    [Fact]
    public void Plan_BreaksTiesByRatingThenNameThenId()
    {
        // Equal scores fall through to the deterministic tie-breaks:
        // rating descending, then name ascending case-insensitively, then
        // id ascending.
        var seed = Item(name: "Seed", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var higher = Item(name: "Higher", genres: ["Drama"], communityRating: 8.5f);
        var sameOne = Item(name: "Same", genres: ["Drama"], id: Guid.Parse("00000000-0000-0000-0000-000000000003"));
        var sameTwo = Item(name: "Same", genres: ["Drama"], id: Guid.Parse("00000000-0000-0000-0000-000000000004"));
        var lower = Item(name: "Lower", genres: ["Drama"], communityRating: 7.5f);
        var history = History((seed.Id, Now.AddDays(-1)));

        var result = Plan(history, [seed, higher, sameOne, sameTwo, lower]);

        Assert.Equal([higher.Id, sameOne.Id, sameTwo.Id, lower.Id], result.Select(item => item.Id));
    }

    [Fact]
    public void Plan_ClampsDegenerateSettingsToTheirLowerBounds()
    {
        // Degenerate settings clamp rather than misbehave: a zero-day
        // lookback window becomes one day — so two-day-old history shapes
        // nothing and cold start fires — and the row cap still applies.
        var seed = Item(name: "Seed", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var comedy = Item(name: "Comedy High", genres: ["Comedy"], communityRating: 9.0f);
        var drama = Item(name: "Drama Match", genres: ["Drama"], communityRating: 7.5f);
        var history = History((seed.Id, Now.AddDays(-2)));

        var result = Plan(
            history,
            [seed, comedy, drama],
            Settings(lookbackDays: 0, candidatesPerRow: 1));

        Assert.Equal([comedy.Id], result.Select(item => item.Id));
    }
}