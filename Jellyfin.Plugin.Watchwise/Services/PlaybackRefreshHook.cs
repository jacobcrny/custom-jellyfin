using Jellyfin.Plugin.Watchwise.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Hosting;

namespace Jellyfin.Plugin.Watchwise.Services;

/// <summary>
/// The opt-in post-playback refresh hook (spec #1, story 22): subscribes to
/// the server's user-data saves and, when the user finishes playback — or
/// marks an item played — invalidates that user's row cache entry, so the
/// next read recomputes lazily. OFF by default: without the flag, rows
/// refresh on cache miss and by the nightly task only. The config-page UI
/// that edits the flag is ticket #10.
/// </summary>
/// <remarks>
/// The hook never recomputes eagerly — it only drops the entry — so a burst
/// of playback events costs at most one recompute per user per page load.
/// Invalidation is strictly per user: one user's playback never touches
/// another's entry (ADR-0001).
/// </remarks>
public sealed class PlaybackRefreshHook : IHostedService
{
    private readonly IUserDataManager _userDataManager;
    private readonly RowService _rowService;
    private readonly Func<PluginConfiguration> _configuration;

    /// <summary>
    /// Initializes a new instance of the <see cref="PlaybackRefreshHook"/> class.
    /// </summary>
    /// <param name="userDataManager">The server's user-data manager, source of save events.</param>
    /// <param name="rowService">The row service whose per-user cache is invalidated.</param>
    /// <param name="configuration">Reads the current plugin configuration on every event, so admin edits apply immediately.</param>
    public PlaybackRefreshHook(IUserDataManager userDataManager, RowService rowService, Func<PluginConfiguration> configuration)
    {
        _userDataManager = userDataManager;
        _rowService = rowService;
        _configuration = configuration;
    }

    /// <summary>
    /// The pure gating policy: playback finished always refreshes; a
    /// played-toggle refreshes only when the item was marked played
    /// (unmarking changes nothing the rows consume). Every other save
    /// reason — playback start/progress, rating, import, generic updates —
    /// never does.
    /// </summary>
    /// <param name="reason">The save reason the server reported.</param>
    /// <param name="played">Whether the user data marks the item played.</param>
    /// <returns>Whether the user's rows may have changed.</returns>
    public static bool ShouldRefresh(UserDataSaveReason reason, bool played) =>
        reason == UserDataSaveReason.PlaybackFinished
        || (reason == UserDataSaveReason.TogglePlayed && played);

    /// <summary>
    /// Handles one user-data save: gated by the opt-in flag and the policy,
    /// it invalidates exactly the saved user's cache entry.
    /// </summary>
    /// <param name="sender">The event sender, unused.</param>
    /// <param name="args">The user-data save event.</param>
    public void HandleUserDataSaved(object? sender, UserDataSaveEventArgs args)
    {
        if (args.UserId == Guid.Empty)
        {
            return;
        }

        if (!_configuration().EnablePostPlaybackRefresh)
        {
            return;
        }

        if (!ShouldRefresh(args.SaveReason, args.UserData?.Played ?? false))
        {
            return;
        }

        _rowService.Invalidate(args.UserId);
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _userDataManager.UserDataSaved += HandleUserDataSaved;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _userDataManager.UserDataSaved -= HandleUserDataSaved;
        return Task.CompletedTask;
    }
}