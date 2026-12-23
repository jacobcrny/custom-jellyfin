using Jellyfin.Plugin.Watchwise.Engine;
using Jellyfin.Plugin.Watchwise.Services;

namespace Jellyfin.Plugin.Watchwise.Tests;

/// <summary>
/// Seam: the row service's cache behavior. The Jellyfin query boundary is
/// faked with <see cref="IRowDataProvider"/> — the fake counts builds per
/// user so the tests pin the cache contract: a miss builds once, a hit never
/// rebuilds, entries are keyed strictly per user (no household blending,
/// ADR-0001), invalidation drops exactly one user, and recompute always
/// rebuilds. The engine itself is the real one; its semantics are pinned by
/// the engine tickets.
/// </summary>
public class RowServiceTests
{
    private static readonly DateTime FixedNow = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private static readonly Guid UserA = Guid.NewGuid();
    private static readonly Guid UserB = Guid.NewGuid();
    private static readonly Guid UserC = Guid.NewGuid();

    /// <summary>Fake Jellyfin boundary: per-user fixtures plus build counts.</summary>
    private sealed class FakeRowDataProvider : IRowDataProvider
    {
        public Dictionary<Guid, RowEngineInputs> DataByUser { get; } = new();

        public Dictionary<Guid, int> BuildCounts { get; } = new();

        /// <summary>The settings the fake provider reports as current; tests mutate it to simulate an admin config save.</summary>
        public EngineSettings CurrentSettings { get; set; } = EngineSettings.Default;

        public RowEngineInputs Build(Guid userId)
        {
            BuildCounts[userId] = BuildCounts.GetValueOrDefault(userId) + 1;
            return DataByUser[userId];
        }

        public int BuildsFor(Guid userId) => BuildCounts.GetValueOrDefault(userId);
    }

    private static FakeRowDataProvider Provider(params (Guid User, RowEngineInputs Inputs)[] fixtures)
    {
        var provider = new FakeRowDataProvider();
        foreach (var (user, inputs) in fixtures)
        {
            provider.DataByUser[user] = inputs;
        }

        return provider;
    }

    private static RowService Service(FakeRowDataProvider provider) =>
        new(provider, new RowCache(), () => FixedNow);

    private static CandidateSnapshot Movie(string name, float rating, params string[] genres) =>
        new(Guid.NewGuid(), ItemKind.Movie, name, genres, null, rating);

    private static EngineSettings Settings(int candidatesPerRow = 8) =>
        new(30, 7.0f, candidatesPerRow, 1, 3);

    private static RowEngineInputs ColdStartInputs(params CandidateSnapshot[] library) =>
        new(new WatchHistorySnapshot([], []), library, Settings());

    /// <summary>
    /// User A has no history and three rated movies: the planner cold-starts,
    /// so the For You row ranks them by rating — deterministic and simple.
    /// </summary>
    private static RowEngineInputs UserAFixtures()
    {
        var alpha = Movie("Alpha", 9.0f, "Drama");
        var bravo = Movie("Bravo", 8.0f, "Sci-Fi");
        var charlie = Movie("Charlie", 7.0f, "Drama");
        return ColdStartInputs(alpha, bravo, charlie);
    }

    [Fact]
    public void Cold_miss_builds_the_inputs_once_and_serves_the_cached_rows()
    {
        var provider = Provider((UserA, UserAFixtures()));
        var service = Service(provider);

        var first = service.GetRows(UserA);
        var second = service.GetRows(UserA);

        Assert.Equal(1, provider.BuildsFor(UserA));
        Assert.Same(first, second);

        var row = Assert.Single(first);
        Assert.Equal(Row.ForYouHeading, row.Heading);
        Assert.Equal(["Alpha", "Bravo", "Charlie"], row.Candidates.Select(candidate => candidate.Name));
    }

    [Fact]
    public void Each_user_is_built_and_cached_under_their_own_id()
    {
        var provider = Provider(
            (UserA, UserAFixtures()),
            (UserB, ColdStartInputs(Movie("Delta", 8.5f, "Horror"), Movie("Echo", 7.5f, "Comedy"))));
        var service = Service(provider);

        service.GetRows(UserA);
        service.GetRows(UserB);
        service.GetRows(UserA);
        service.GetRows(UserB);

        Assert.Equal(1, provider.BuildsFor(UserA));
        Assert.Equal(1, provider.BuildsFor(UserB));
    }

    [Fact]
    public void Rows_are_strictly_per_user_with_no_household_blending()
    {
        var provider = Provider(
            (UserA, UserAFixtures()),
            (UserB, ColdStartInputs(Movie("Delta", 8.5f, "Horror"), Movie("Echo", 7.5f, "Comedy"))));
        var service = Service(provider);

        var rowsA = service.GetRows(UserA);
        var rowsB = service.GetRows(UserB);

        var namesA = rowsA.SelectMany(row => row.Candidates).Select(candidate => candidate.Name).ToList();
        var namesB = rowsB.SelectMany(row => row.Candidates).Select(candidate => candidate.Name).ToList();

        Assert.Equal(["Alpha", "Bravo", "Charlie"], namesA);
        Assert.Equal(["Delta", "Echo"], namesB);
        Assert.Empty(namesA.Intersect(namesB));
    }

    [Fact]
    public void Invalidate_drops_exactly_one_user_and_the_next_read_rebuilds_them()
    {
        var provider = Provider(
            (UserA, UserAFixtures()),
            (UserB, ColdStartInputs(Movie("Delta", 8.5f, "Horror"))));
        var service = Service(provider);

        service.GetRows(UserA);
        service.GetRows(UserB);
        service.Invalidate(UserA);
        service.GetRows(UserA);
        service.GetRows(UserB);

        Assert.Equal(2, provider.BuildsFor(UserA));
        Assert.Equal(1, provider.BuildsFor(UserB));
    }

    [Fact]
    public void Recompute_always_rebuilds_and_refreshes_the_cache()
    {
        var provider = Provider((UserA, UserAFixtures()));
        var service = Service(provider);

        service.GetRows(UserA);
        var recomputed = service.Recompute(UserA);
        service.GetRows(UserA);

        Assert.Equal(2, provider.BuildsFor(UserA));
        Assert.Same(recomputed, service.GetRows(UserA));
    }

    [Fact]
    public void A_config_change_invalidates_cached_rows_and_the_next_read_reflects_the_new_settings()
    {
        // Ticket #10: a settings-page save must take effect without waiting
        // for the nightly refresh. The fake simulates an admin save the way
        // the real provider experiences it: the current settings and the
        // inputs Build would return both change together, because Build maps
        // the new configuration.
        var omega = new CandidateSnapshot(Guid.NewGuid(), ItemKind.Movie, "Omega", ["Sci-Fi", "Drama"], null, 8.5f);
        var delta = Movie("Delta", 8.0f, "Sci-Fi");
        var echo = Movie("Echo", 7.5f, "Sci-Fi");
        var foxtrot = Movie("Foxtrot", 7.2f, "Drama");
        var inputs = new RowEngineInputs(
            new WatchHistorySnapshot(
                [new PlaybackRecord(omega.Id, true, 1, 0, FixedNow.AddDays(-1))],
                []),
            [omega, delta, echo, foxtrot],
            Settings(candidatesPerRow: 2));
        var provider = Provider((UserC, inputs));
        var service = Service(provider);

        var first = service.GetRows(UserC);
        Assert.Equal(2, first.Count); // For You + Because You Watched.

        // The admin turns For You off on the settings page and saves.
        var saved = inputs.Settings with { EnableForYou = false };
        provider.CurrentSettings = saved;
        provider.DataByUser[UserC] = inputs with { Settings = saved };

        var second = service.GetRows(UserC);

        Assert.Equal(2, provider.BuildsFor(UserC));
        var row = Assert.Single(second);
        Assert.Equal(Row.BecauseYouWatchedHeading("Omega"), row.Heading);
        Assert.Equal(["Delta", "Echo"], row.Candidates.Select(candidate => candidate.Name));
    }

    [Fact]
    public void A_user_with_history_gets_for_you_and_a_because_you_watched_row()
    {
        // User C watched Omega (Sci-Fi + Drama) one day ago. With two
        // candidates per row, For You takes the top-rated overlaps (Delta,
        // Echo) and the seed's remaining overlap (Foxtrot) forms the
        // Because You Watched row.
        var omega = new CandidateSnapshot(Guid.NewGuid(), ItemKind.Movie, "Omega", ["Sci-Fi", "Drama"], null, 8.5f);
        var delta = Movie("Delta", 8.0f, "Sci-Fi");
        var echo = Movie("Echo", 7.5f, "Sci-Fi");
        var foxtrot = Movie("Foxtrot", 7.2f, "Drama");
        var inputs = new RowEngineInputs(
            new WatchHistorySnapshot(
                [new PlaybackRecord(omega.Id, true, 1, 0, FixedNow.AddDays(-1))],
                []),
            [omega, delta, echo, foxtrot],
            Settings(candidatesPerRow: 2));
        var provider = Provider((UserC, inputs));
        var service = Service(provider);

        var rows = service.GetRows(UserC);

        Assert.Equal(2, rows.Count);
        Assert.Equal(Row.ForYouHeading, rows[0].Heading);
        Assert.Equal(["Delta", "Echo"], rows[0].Candidates.Select(candidate => candidate.Name));
        Assert.Equal(Row.BecauseYouWatchedHeading("Omega"), rows[1].Heading);
        Assert.Equal(["Foxtrot"], rows[1].Candidates.Select(candidate => candidate.Name));
    }
}