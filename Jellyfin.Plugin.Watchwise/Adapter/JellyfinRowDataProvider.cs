using Jellyfin.Data.Enums;
using Jellyfin.Plugin.Watchwise.Configuration;
using Jellyfin.Plugin.Watchwise.Engine;
using Jellyfin.Plugin.Watchwise.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.Watchwise.Adapter;

/// <summary>
/// The real Jellyfin boundary of the row service: queries the library
/// <em>as the requesting user</em> (strict per-user scoping, ADR-0001 — the
/// query never widens to the household), gathers that user's playback facts,
/// and maps everything onto the engine's plain snapshots through
/// <see cref="RowSnapshotMapper"/>. Thin glue by design: the mapping
/// semantics are pinned by RowSnapshotMapperTests, the cache contract by
/// RowServiceTests, and this provider's wiring by the Seam B isolation
/// script against a live server.
/// </summary>
public sealed class JellyfinRowDataProvider : IRowDataProvider
{
    private readonly ILibraryManager _libraryManager;
    private readonly IUserDataManager _userDataManager;
    private readonly IUserManager _userManager;
    private readonly Func<PluginConfiguration> _configuration;

    /// <summary>
    /// Initializes a new instance of the <see cref="JellyfinRowDataProvider"/> class.
    /// </summary>
    /// <param name="libraryManager">Item queries, user-data batches, and credit lookups.</param>
    /// <param name="userDataManager">Playback facts per user.</param>
    /// <param name="userManager">Resolves the requesting user entity for the scoped queries.</param>
    /// <param name="configuration">Reads the current plugin configuration, so admin edits apply on the next build.</param>
    public JellyfinRowDataProvider(
        ILibraryManager libraryManager,
        IUserDataManager userDataManager,
        IUserManager userManager,
        Func<PluginConfiguration> configuration)
    {
        _libraryManager = libraryManager;
        _userDataManager = userDataManager;
        _userManager = userManager;
        _configuration = configuration;
    }

    /// <inheritdoc />
    public EngineSettings CurrentSettings => RowSnapshotMapper.ToEngineSettings(_configuration());

    /// <inheritdoc />
    public RowEngineInputs Build(Guid userId)
    {
        var settings = CurrentSettings;
        var user = _userManager.GetUserById(userId);
        if (user is null)
        {
            // Unresolvable user: nothing to query. The endpoint only serves
            // authenticated users, so this is a defensive edge, not a path.
            return new RowEngineInputs(new WatchHistorySnapshot([], []), [], settings);
        }

        // The candidate library, queried as the requesting user: movies and
        // series only, never virtual items, and never widened to the household.
        var candidates = _libraryManager.GetItemList(new InternalItemsQuery
        {
            User = user,
            Recursive = true,
            IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Series],
            IsVirtualItem = false,
        });

        // Episodes of the candidate series, for the episode-to-series rollup:
        // Jellyfin records playback on episodes, so a played episode makes its
        // series Watched — but only when that series is in the candidate list.
        var seriesIds = candidates.OfType<Series>().Select(series => series.Id).ToHashSet();
        var episodes = seriesIds.Count == 0
            ? []
            : _libraryManager.GetItemList(new InternalItemsQuery
              {
                  User = user,
                  Recursive = true,
                  IncludeItemTypes = [BaseItemKind.Episode],
                  IsVirtualItem = false,
              }).OfType<Episode>().Where(episode => seriesIds.Contains(episode.SeriesId)).ToList();

        // The requesting user's playback facts, for candidates and episodes
        // alike; items the user never touched simply carry no record.
        var records = new List<PlaybackRecord>();
        foreach (var (itemId, userData) in _userDataManager.GetUserDataBatch(candidates.Concat<BaseItem>(episodes).ToList(), user))
        {
            records.Add(RowSnapshotMapper.ToPlaybackRecord(itemId, userData));
        }

        var rollups = episodes.Select(RowSnapshotMapper.ToEpisodeRollup).ToList();

        // Credits for the candidates; items without credits map to null persons.
        IReadOnlyDictionary<Guid, IReadOnlyList<string>>? personNames = candidates.Count == 0
            ? null
            : _libraryManager.GetPeopleNamesByItems(candidates.Select(item => item.Id).ToList(), []);

        var library = candidates
            .Select(item => RowSnapshotMapper.ToCandidate(item, personNames))
            .Where(candidate => candidate is not null)
            .Select(candidate => candidate!)
            .ToList();

        return new RowEngineInputs(new WatchHistorySnapshot(records, rollups), library, settings);
    }
}