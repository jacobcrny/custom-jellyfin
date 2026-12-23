using Jellyfin.Plugin.Watchwise.Engine;

namespace Jellyfin.Plugin.Watchwise.Tests;

/// <summary>
/// External-behaviour tests for the Taste profile: how watch history becomes
/// recency-weighted genre and person weights, as decided by
/// <see cref="TasteProfile.Build"/>. Pure records only — no Jellyfin types
/// or mocks are involved. The behavioural contract is ordering and inclusion
/// (recent activity outweighs old, the lookback window cuts, undated
/// playback contributes nothing), not the decay formula's exact numbers.
/// </summary>
public class TasteProfileTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 3, 0, 0, DateTimeKind.Utc);

    private static CandidateSnapshot Item(string name, string[] genres, string[]? persons = null) =>
        new(Guid.NewGuid(), ItemKind.Movie, name, genres, persons);

    private static WatchHistorySnapshot History(params (Guid ItemId, DateTime? LastPlayed)[] played) =>
        new(
            played.Select(entry => new PlaybackRecord(
                entry.ItemId,
                Played: true,
                PlayCount: 1,
                PlaybackPositionTicks: 0,
                LastPlayedDate: entry.LastPlayed)).ToList(),
            []);

    private static TasteProfile Build(
        WatchHistorySnapshot history,
        IReadOnlyCollection<CandidateSnapshot> library,
        EngineSettings? settings = null)
    {
        var inputs = new EngineInputs(history, library, settings ?? EngineSettings.Default, Now);
        return TasteProfile.Build(EngineRun.For(inputs), Now);
    }

    [Fact]
    public void Build_WeighsRecentActivityAboveOlderActivity()
    {
        // Spec #1, story 6: recommendations track current taste, so a genre
        // watched two days ago outweighs the same-shaped history watched
        // twenty days ago inside the same window.
        var recent = Item("Recent Drama", ["Drama"]);
        var older = Item("Older Comedy", ["Comedy"]);
        var history = History((recent.Id, Now.AddDays(-2)), (older.Id, Now.AddDays(-20)));

        var profile = Build(history, [recent, older]);

        Assert.True(profile.GenreWeights["Drama"] > 0);
        Assert.True(profile.GenreWeights["Drama"] > profile.GenreWeights["Comedy"]);
    }

    [Fact]
    public void Build_ExcludesPlaybackOutsideTheLookbackWindow()
    {
        // The lookback window (default 30 days) scopes the Taste profile:
        // playback older than the window shapes nothing.
        var agedOut = Item("Aged Out", ["Drama"]);
        var history = History((agedOut.Id, Now.AddDays(-31)));

        var profile = Build(history, [agedOut]);

        Assert.False(profile.HasSignal);
        Assert.Empty(profile.GenreWeights);
        Assert.Empty(profile.PersonWeights);
    }

    [Fact]
    public void Build_TreatsTheLookbackWindowEdgeAsInclusive()
    {
        // The window's edge is inclusive, matching v3's seed semantics:
        // exactly 30 days old still counts, one minute past does not.
        var atEdge = Item("At Edge", ["Drama"]);
        var justOutside = Item("Just Outside", ["Comedy"]);
        var history = History((atEdge.Id, Now.AddDays(-30)), (justOutside.Id, Now.AddDays(-30).AddMinutes(-1)));

        var profile = Build(history, [atEdge, justOutside]);

        Assert.True(profile.GenreWeights.ContainsKey("Drama"));
        Assert.DoesNotContain("Comedy", profile.GenreWeights.Keys);
    }

    [Fact]
    public void Build_SkipsWatchedItemsWithoutATimestamp()
    {
        // Playback without a last-played timestamp cannot be recency-ranked,
        // so it contributes no weight — it still marks the item Watched.
        var noDate = Item("No Date", ["Drama"]);
        var history = History((noDate.Id, null));

        var profile = Build(history, [noDate]);

        Assert.False(profile.HasSignal);
    }

    [Fact]
    public void Build_WeightsEveryGenreAndPersonOfAWatchedItemEqually()
    {
        // One watched item spreads its recency weight across all of its
        // genres and persons: they receive the same weight, above zero.
        var item = Item("Binge", ["Drama", "Sci-Fi"], ["Alice", "Bob"]);
        var history = History((item.Id, Now.AddDays(-1)));

        var profile = Build(history, [item]);

        Assert.Equal(profile.GenreWeights["Drama"], profile.GenreWeights["Sci-Fi"]);
        Assert.Equal(profile.PersonWeights["Alice"], profile.PersonWeights["Bob"]);
        Assert.True(profile.GenreWeights["Drama"] > 0);
        Assert.True(profile.PersonWeights["Alice"] > 0);
    }

    [Fact]
    public void Build_SumsWeightsAcrossWatchedItemsSharingAGenre()
    {
        // Two watched items sharing a genre compound its weight: the profile
        // built from both outweighs the profile built from either alone.
        var first = Item("First", ["Drama"]);
        var second = Item("Second", ["Drama"]);
        var history = History((first.Id, Now.AddDays(-1)), (second.Id, Now.AddDays(-3)));

        var profile = Build(history, [first, second]);
        var alone = Build(History((first.Id, Now.AddDays(-1))), [first]);

        Assert.True(profile.GenreWeights["Drama"] > alone.GenreWeights["Drama"]);
    }

    [Fact]
    public void Build_MatchesGenresAndPersonsCaseInsensitively()
    {
        // Genre and person keys compare case-insensitively, so scoring
        // lookups cannot miss on casing drift.
        var item = Item("Title", ["drama"], ["Jane Doe"]);
        var history = History((item.Id, Now.AddDays(-1)));

        var profile = Build(history, [item]);

        Assert.True(profile.GenreWeights.ContainsKey("Drama"));
        Assert.True(profile.PersonWeights.ContainsKey("jane doe"));
    }
}