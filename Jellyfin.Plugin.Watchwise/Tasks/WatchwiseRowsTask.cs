using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.Watchwise.Services;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Watchwise.Tasks;

/// <summary>
/// The nightly refresh task: recomputes every active (non-disabled) user's
/// rows so the cache is warm for the next home page load. Discovered
/// automatically from the plugin assembly — Jellyfin scans plugin assemblies
/// for <see cref="IScheduledTask"/> exports, no registration needed. The
/// post-playback hook (opt-in) is the other refresh path; cache misses
/// recompute lazily regardless.
/// </summary>
public class WatchwiseRowsTask : IScheduledTask
{
    private readonly RowService _rowService;
    private readonly IUserManager _userManager;
    private readonly ILogger<WatchwiseRowsTask> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="WatchwiseRowsTask"/> class.
    /// </summary>
    /// <param name="rowService">The per-user row service.</param>
    /// <param name="userManager">Enumerates the users to refresh.</param>
    /// <param name="logger">Task logging.</param>
    public WatchwiseRowsTask(RowService rowService, IUserManager userManager, ILogger<WatchwiseRowsTask> logger)
    {
        _rowService = rowService;
        _userManager = userManager;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Refresh Watchwise rows";

    /// <inheritdoc />
    public string Key => "WatchwiseRefreshRows";

    /// <inheritdoc />
    public string Description => "Recomputes the personalized home rows for every active Watchwise user.";

    /// <inheritdoc />
    public string Category => "Watchwise";

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() =>
    [
        new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.DailyTrigger,
            TimeOfDayTicks = TimeSpan.FromHours(3).Ticks,
        },
    ];

    /// <inheritdoc />
    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var users = _userManager
            .GetUsers()
            .Where(user => !user.HasPermission(PermissionKind.IsDisabled))
            .ToList();

        _logger.LogInformation("Watchwise nightly refresh: recomputing rows for {Count} active users", users.Count);

        for (var index = 0; index < users.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _rowService.Recompute(users[index].Id);
            progress.Report((index + 1) / (double)users.Count * 100);
        }

        return Task.CompletedTask;
    }
}