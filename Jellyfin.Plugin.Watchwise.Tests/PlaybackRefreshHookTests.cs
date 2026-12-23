using Jellyfin.Plugin.Watchwise.Configuration;
using Jellyfin.Plugin.Watchwise.Engine;
using Jellyfin.Plugin.Watchwise.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.Watchwise.Tests;

/// <summary>
/// Seam: the post-playback refresh hook's gating. Two halves are pinned:
/// the pure policy — which save reasons mean "the user's rows may have
/// changed" — and the handler — which consults the opt-in config flag
/// (OFF by default, spec #1 story 22) and invalidates exactly the finished
/// user's cache entry, leaving every other user's cache untouched
/// (ADR-0001). The handler is invoked directly with a null user-data
/// manager; subscription glue is thin and verified by the Seam B script.
/// </summary>
public class PlaybackRefreshHookTests
{
    private static readonly DateTime FixedNow = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid UserA = Guid.NewGuid();
    private static readonly Guid UserB = Guid.NewGuid();

    /// <summary>Fake Jellyfin boundary: counts builds per user.</summary>
    private sealed class FakeRowDataProvider : IRowDataProvider
    {
        public Dictionary<Guid, int> BuildCounts { get; } = new();

        /// <summary>The fake's builds always use the engine defaults, so the fingerprint stays stable.</summary>
        public EngineSettings CurrentSettings => EngineSettings.Default;

        public RowEngineInputs Build(Guid userId)
        {
            BuildCounts[userId] = BuildCounts.GetValueOrDefault(userId) + 1;
            return new RowEngineInputs(new WatchHistorySnapshot([], []), [], EngineSettings.Default);
        }

        public int BuildsFor(Guid userId) => BuildCounts.GetValueOrDefault(userId);
    }

    [Theory]
    [InlineData(UserDataSaveReason.PlaybackFinished, true, true)]
    [InlineData(UserDataSaveReason.PlaybackFinished, false, true)]
    [InlineData(UserDataSaveReason.TogglePlayed, true, true)]
    [InlineData(UserDataSaveReason.TogglePlayed, false, false)]
    [InlineData(UserDataSaveReason.PlaybackStart, true, false)]
    [InlineData(UserDataSaveReason.PlaybackStart, false, false)]
    [InlineData(UserDataSaveReason.PlaybackProgress, true, false)]
    [InlineData(UserDataSaveReason.UpdateUserRating, true, false)]
    [InlineData(UserDataSaveReason.Import, true, false)]
    [InlineData(UserDataSaveReason.UpdateUserData, true, false)]
    public void Policy_marks_only_playback_finished_and_marked_played_toggles(
        UserDataSaveReason reason,
        bool played,
        bool expected) =>
        Assert.Equal(expected, PlaybackRefreshHook.ShouldRefresh(reason, played));

    private static UserDataSaveEventArgs Event(Guid userId, UserDataSaveReason reason, bool? played = null) =>
        new()
        {
            UserId = userId,
            SaveReason = reason,
            UserData = played is { } marked
                ? new UserItemData { Key = Guid.NewGuid().ToString(), Played = marked }
                : null,
        };

    private static (PlaybackRefreshHook Hook, FakeRowDataProvider Provider, RowService Service) Harness(bool postPlaybackRefresh)
    {
        var configuration = new PluginConfiguration { EnablePostPlaybackRefresh = postPlaybackRefresh };
        var provider = new FakeRowDataProvider();
        var service = new RowService(provider, new RowCache(), () => FixedNow);
        var hook = new PlaybackRefreshHook(null!, service, () => configuration);
        return (hook, provider, service);
    }

    [Fact]
    public void With_the_flag_off_playback_never_invalidates_the_cache()
    {
        var (hook, provider, service) = Harness(postPlaybackRefresh: false);
        service.GetRows(UserA); // warm

        hook.HandleUserDataSaved(null, Event(UserA, UserDataSaveReason.PlaybackFinished));
        service.GetRows(UserA);

        Assert.Equal(1, provider.BuildsFor(UserA));
    }

    [Fact]
    public void With_the_flag_on_playback_finished_invalidates_only_the_finished_users_entry()
    {
        var (hook, provider, service) = Harness(postPlaybackRefresh: true);
        service.GetRows(UserA);
        service.GetRows(UserB);

        hook.HandleUserDataSaved(null, Event(UserA, UserDataSaveReason.PlaybackFinished));
        service.GetRows(UserA);
        service.GetRows(UserB);

        Assert.Equal(2, provider.BuildsFor(UserA));
        Assert.Equal(1, provider.BuildsFor(UserB));
    }

    [Fact]
    public void A_marked_played_toggle_invalidates_but_an_unmarked_one_does_not()
    {
        var (hook, provider, service) = Harness(postPlaybackRefresh: true);
        service.GetRows(UserA);
        service.GetRows(UserB);

        hook.HandleUserDataSaved(null, Event(UserA, UserDataSaveReason.TogglePlayed, played: true));
        hook.HandleUserDataSaved(null, Event(UserB, UserDataSaveReason.TogglePlayed, played: false));

        service.GetRows(UserA);
        service.GetRows(UserB);

        Assert.Equal(2, provider.BuildsFor(UserA));
        Assert.Equal(1, provider.BuildsFor(UserB));
    }

    [Fact]
    public void An_empty_user_id_is_ignored()
    {
        var (hook, provider, service) = Harness(postPlaybackRefresh: true);
        service.GetRows(UserA);

        hook.HandleUserDataSaved(null, Event(Guid.Empty, UserDataSaveReason.PlaybackFinished));
        service.GetRows(UserA);

        Assert.Equal(1, provider.BuildsFor(UserA));
    }
}