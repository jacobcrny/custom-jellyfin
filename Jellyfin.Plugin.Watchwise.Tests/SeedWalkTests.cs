using Jellyfin.Plugin.Watchwise.Engine;

namespace Jellyfin.Plugin.Watchwise.Tests;

/// <summary>
/// External-behaviour tests for the genre-diverse seed walk: watch-history
/// snapshot + candidate-library snapshot + settings in, Because You Watched
/// Seed titles out — newest-first, at most SeedsPerGenreCap seeds per genre,
/// blocked seeds skipped with the walk continuing, and no padding when
/// diversity cannot fill MaxBecauseYouWatchedRows. The semantics are the UI
/// prototype's seed-walk decision (spec #1), ported exactly. Pure records only
/// — no Jellyfin types or mocks are involved.
/// </summary>
public class SeedWalkTests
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

    private static EngineSettings Settings(
        int lookbackDays = EngineSettings.DefaultLookbackDays,
        int seedsPerGenreCap = EngineSettings.DefaultSeedsPerGenreCap,
        int maxBecauseYouWatchedRows = EngineSettings.DefaultMaxBecauseYouWatchedRows) =>
        new(lookbackDays, EngineSettings.DefaultRatingBar, EngineSettings.DefaultCandidatesPerRow, seedsPerGenreCap, maxBecauseYouWatchedRows);

    private static IReadOnlyList<CandidateSnapshot> Select(
        WatchHistorySnapshot history,
        IReadOnlyCollection<CandidateSnapshot> library,
        EngineSettings? settings = null)
    {
        var resolved = settings ?? Settings();
        var inputs = new EngineInputs(history, library, resolved, Now);
        return SeedWalk.Select(EngineRun.For(inputs), resolved);
    }

    [Fact]
    public void Select_ReturnsWatchedSeedsNewestFirst()
    {
        // The tracer bullet: three watched titles in three genres come out as
        // Seed titles ordered by last-played recency — newest first — whatever
        // order the library carries them in.
        var newest = Item(name: "Newest", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var middle = Item(name: "Middle", genres: ["Comedy"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var oldest = Item(name: "Oldest", genres: ["Action"], id: Guid.Parse("33333333-3333-3333-3333-333333333333"));
        var history = History(
            (newest.Id, Now.AddHours(-1)),
            (middle.Id, Now.AddHours(-5)),
            (oldest.Id, Now.AddHours(-9)));

        var result = Select(history, [oldest, middle, newest]);

        Assert.Equal([newest.Id, middle.Id, oldest.Id], result.Select(item => item.Id));
    }

    [Fact]
    public void Select_StopsAtTheMaxBecauseYouWatchedRowsCap()
    {
        // The prototype's MAX_ROWS (default 3): five watched titles in five
        // genres yield only the three newest Seed titles — the walk stops at
        // the cap.
        var seeds = Enumerable.Range(1, 5)
            .Select(index => Item(name: $"Seed {index}", genres: [$"Genre {index}"], id: Guid.Parse($"44444444-4444-4444-4444-44444444444{index}")))
            .ToList();
        var history = History(seeds.Select((seed, index) => (ItemId: seed.Id, LastPlayed: Now.AddHours(-(index + 1)))).ToArray());

        var result = Select(history, seeds);

        Assert.Equal(3, result.Count);
        Assert.Equal(seeds.Take(3).Select(seed => seed.Id), result.Select(item => item.Id));
    }

    [Fact]
    public void Select_IgnoresSeedsOutsideTheLookbackWindow()
    {
        // Seeds come from recent viewing only (spec #1, story 18): the window's
        // edge is inclusive (matching the Taste profile), anything older is not
        // a Seed candidate at all.
        var fresh = Item(name: "Fresh", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var edge = Item(name: "Edge", genres: ["Comedy"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var stale = Item(name: "Stale", genres: ["Action"], id: Guid.Parse("33333333-3333-3333-3333-333333333333"));
        var history = History(
            (fresh.Id, Now.AddDays(-1)),
            (edge.Id, Now.AddDays(-EngineSettings.DefaultLookbackDays)),
            (stale.Id, Now.AddDays(-(EngineSettings.DefaultLookbackDays + 1))));

        var result = Select(history, [fresh, edge, stale]);

        Assert.Equal([fresh.Id, edge.Id], result.Select(item => item.Id));
    }

    [Fact]
    public void Select_SkipsPlaybackWithoutATimestamp()
    {
        // Playback without a last-played timestamp cannot be placed on the
        // newest-first recency list (the Taste profile skips it for the same
        // reason), so it never becomes a Seed title.
        var untimed = Item(name: "Untimed", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var timed = Item(name: "Timed", genres: ["Comedy"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var history = new WatchHistorySnapshot(
            [
                new PlaybackRecord(untimed.Id, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: null),
                new PlaybackRecord(timed.Id, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: Now.AddHours(-1)),
            ],
            []);

        var result = Select(history, [untimed, timed]);

        Assert.Equal([timed.Id], result.Select(item => item.Id));
    }

    [Fact]
    public void Select_BreaksRecencyTiesDeterministically()
    {
        // Seeds played at the same moment fall back to the deterministic
        // tie-breaks: name ascending case-insensitively, then id ascending.
        var zeta = Item(name: "Zeta", genres: ["Comedy"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var alpha = Item(name: "Alpha", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var history = History((zeta.Id, Now.AddHours(-2)), (alpha.Id, Now.AddHours(-2)));

        var result = Select(history, [zeta, alpha]);

        Assert.Equal([alpha.Id, zeta.Id], result.Select(item => item.Id));
    }

    [Fact]
    public void Select_SkipsSeedsWhoseGenreIsAlreadySeeded()
    {
        // The genre cap (default 1): once Drama seeded a row, later Drama
        // seeds are blocked — and the walk continues past them, so the newer
        // Comedy seed still shows. Blocked seeds never consume a row slot.
        var newerDrama = Item(name: "Newer Drama", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var olderDrama = Item(name: "Older Drama", genres: ["Drama"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var olderDramaTwo = Item(name: "Older Drama Two", genres: ["Drama"], id: Guid.Parse("33333333-3333-3333-3333-333333333333"));
        var comedy = Item(name: "Comedy", genres: ["Comedy"], id: Guid.Parse("44444444-4444-4444-4444-444444444444"));
        var history = History(
            (newerDrama.Id, Now.AddHours(-1)),
            (olderDrama.Id, Now.AddHours(-2)),
            (olderDramaTwo.Id, Now.AddHours(-3)),
            (comedy.Id, Now.AddHours(-4)));

        var result = Select(history, [newerDrama, olderDrama, olderDramaTwo, comedy]);

        Assert.Equal([newerDrama.Id, comedy.Id], result.Select(item => item.Id));
    }

    [Fact]
    public void Select_CountsMultiGenreSeedsTowardEveryGenre()
    {
        // A seed counts toward every genre it carries: the Drama+Comedy seed
        // is picked (Comedy is still fresh even though Drama is seeded), and
        // its Comedy claim then blocks the later pure-Comedy seed.
        var drama = Item(name: "Drama Seed", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var dramaComedy = Item(name: "Drama Comedy Seed", genres: ["Drama", "Comedy"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var comedy = Item(name: "Comedy Seed", genres: ["Comedy"], id: Guid.Parse("33333333-3333-3333-3333-333333333333"));
        var history = History(
            (drama.Id, Now.AddHours(-1)),
            (dramaComedy.Id, Now.AddHours(-2)),
            (comedy.Id, Now.AddHours(-3)));

        var result = Select(history, [drama, dramaComedy, comedy]);

        Assert.Equal([drama.Id, dramaComedy.Id], result.Select(item => item.Id));
    }

    [Fact]
    public void Select_HonoursSeedsPerGenreCapAboveOne()
    {
        // The genre cap is configurable: at cap 2, the two newest Drama seeds
        // both show and the third is blocked, while the walk continues to the
        // fresh Comedy genre.
        var first = Item(name: "First", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var second = Item(name: "Second", genres: ["Drama"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var third = Item(name: "Third", genres: ["Drama"], id: Guid.Parse("33333333-3333-3333-3333-333333333333"));
        var comedy = Item(name: "Comedy", genres: ["Comedy"], id: Guid.Parse("44444444-4444-4444-4444-444444444444"));
        var history = History(
            (first.Id, Now.AddHours(-1)),
            (second.Id, Now.AddHours(-2)),
            (third.Id, Now.AddHours(-3)),
            (comedy.Id, Now.AddHours(-4)));

        var result = Select(history, [first, second, third, comedy], Settings(seedsPerGenreCap: 2));

        Assert.Equal([first.Id, second.Id, comedy.Id], result.Select(item => item.Id));
    }

    [Fact]
    public void Select_DoesNotPadWhenDiversityCannotFillTheCap()
    {
        // No padding: five watched titles in one genre yield a single Seed
        // title even though MaxBecauseYouWatchedRows is 3 — fewer rows show
        // when diversity cannot fill the cap.
        var seeds = Enumerable.Range(1, 5)
            .Select(index => Item(name: $"Drama {index}", genres: ["Drama"], id: Guid.Parse($"11111111-1111-1111-1111-11111111111{index}")))
            .ToList();
        var history = History(seeds.Select((seed, index) => (ItemId: seed.Id, LastPlayed: Now.AddHours(-(index + 1)))).ToArray());

        var result = Select(history, seeds);

        Assert.Equal(seeds.Take(1).Select(seed => seed.Id), result.Select(item => item.Id));
    }

    [Fact]
    public void Select_NeverPicksSeedsWithoutGenres()
    {
        // A genre-less seed is blocked by the walk's own rule — every one of
        // its zero genres is already exhausted (the prototype's 0 === 0
        // branch) — so it never anchors a row even when newest.
        var genreless = Item(name: "Genreless", genres: [], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var drama = Item(name: "Drama", genres: ["Drama"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var history = History(
            (genreless.Id, Now.AddHours(-1)),
            (drama.Id, Now.AddHours(-2)));

        var result = Select(history, [genreless, drama]);

        Assert.Equal([drama.Id], result.Select(item => item.Id));
    }

    [Fact]
    public void Select_MatchesGenresCaseInsensitively()
    {
        // Genre keys compare case-insensitively, matching the scoring side:
        // "drama" and "Drama" are the same genre for the cap.
        var lower = Item(name: "Lower", genres: ["drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var upper = Item(name: "Upper", genres: ["Drama"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var history = History(
            (lower.Id, Now.AddHours(-1)),
            (upper.Id, Now.AddHours(-2)));

        var result = Select(history, [lower, upper]);

        Assert.Equal([lower.Id], result.Select(item => item.Id));
    }

    [Fact]
    public void Select_ClampsDegenerateKnobsToTheirLowerBounds()
    {
        // Degenerate knobs clamp rather than misbehave: a zero genre cap
        // becomes 1 (one seed per genre still shows), and a zero row cap
        // selects nothing — the walk never goes negative.
        var first = Item(name: "First", genres: ["Drama"], id: Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var second = Item(name: "Second", genres: ["Drama"], id: Guid.Parse("22222222-2222-2222-2222-222222222222"));
        var history = History(
            (first.Id, Now.AddHours(-1)),
            (second.Id, Now.AddHours(-2)));

        var clampedCap = Select(history, [first, second], Settings(seedsPerGenreCap: 0, maxBecauseYouWatchedRows: 5));
        Assert.Equal([first.Id], clampedCap.Select(item => item.Id));

        var noRows = Select(history, [first, second], Settings(maxBecauseYouWatchedRows: 0));
        Assert.Empty(noRows);
    }
}
