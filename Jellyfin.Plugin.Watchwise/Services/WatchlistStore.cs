using Newtonsoft.Json;

namespace Jellyfin.Plugin.Watchwise.Services;

/// <summary>
/// Minimal per-user watchlist backing store: a set of item ids per user,
/// persisted as JSON in the plugin's data directory so the list survives a
/// server restart (ticket #8, issue #8). The wire contract lives in
/// <see cref="Jellyfin.Plugin.Watchwise.Api.WatchlistController"/>; this type
/// is pure file state — no Jellyfin types — so the unit tests can drive it
/// against a temp directory.
/// </summary>
/// <remarks>
/// <para>
/// The file is a JSON object mapping user id strings to the user's item ids
/// in the order they were added (add order, not insertion-sorted). The store
/// keeps an in-memory cache loaded on first use; a missing or corrupt file
/// degrades to an empty watchlist rather than failing requests — losing the
/// list is acceptable for a v1 convenience feature, a crash is not.
/// </para>
/// <para>
/// Writes are atomic: the new state is serialized to a temporary file in the
/// same directory and then moved over the real file, so a crash mid-write
/// cannot leave a half-written watchlist.json behind. All operations are
/// guarded by a lock; the store is safe for concurrent controller calls.
/// </para>
/// </remarks>
public sealed class WatchlistStore
{
    /// <summary>
    /// The plugin data subdirectory that holds the watchlist file. Combined
    /// with <see cref="MediaBrowser.Common.Configuration.IApplicationPaths.DataPath"/>
    /// at registration time.
    /// </summary>
    public const string DataDirectoryName = "watchwise";

    /// <summary>
    /// The watchlist file name inside <see cref="DataDirectoryName"/>.
    /// </summary>
    public const string WatchlistFileName = "watchlist.json";

    private readonly string _filePath;
    private readonly object _gate = new();

    // Lazily loaded on first use; null until then.
    private Dictionary<string, List<Guid>>? _cache;

    /// <summary>
    /// Initializes a new instance of the <see cref="WatchlistStore"/> class.
    /// </summary>
    /// <param name="directoryPath">Directory holding the watchlist file; created on first write.</param>
    public WatchlistStore(string directoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        _filePath = Path.Combine(directoryPath, WatchlistFileName);
    }

    /// <summary>
    /// Gets the watchlist for one user: the item ids in the order they were
    /// added. Returns an empty list for users with no watchlist yet.
    /// </summary>
    /// <param name="userId">The user id (string form of a Guid).</param>
    /// <returns>The user's item ids, in add order.</returns>
    public IReadOnlyList<Guid> Get(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        lock (_gate)
        {
            var state = LoadState();
            return state.TryGetValue(userId, out var ids) ? ids.ToArray() : [];
        }
    }

    /// <summary>
    /// Adds an item to the user's watchlist. Idempotent: adding an id the
    /// user already has is a no-op.
    /// </summary>
    /// <param name="userId">The user id (string form of a Guid).</param>
    /// <param name="itemId">The item to add.</param>
    /// <returns><see langword="true"/> if the id was newly added; <see langword="false"/> if it was already present.</returns>
    public bool Add(string userId, Guid itemId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        lock (_gate)
        {
            var state = LoadState();
            var ids = state.TryGetValue(userId, out var existing) ? existing : [];
            if (ids.Contains(itemId))
            {
                return false;
            }

            ids.Add(itemId);
            state[userId] = ids;
            SaveState(state);
            return true;
        }
    }

    /// <summary>
    /// Removes an item from the user's watchlist. Idempotent: removing an id
    /// the user does not have is a no-op.
    /// </summary>
    /// <param name="userId">The user id (string form of a Guid).</param>
    /// <param name="itemId">The item to remove.</param>
    /// <returns><see langword="true"/> if the id was removed; <see langword="false"/> if it was not present.</returns>
    public bool Remove(string userId, Guid itemId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        lock (_gate)
        {
            var state = LoadState();
            if (!state.TryGetValue(userId, out var ids))
            {
                return false;
            }

            if (!ids.Remove(itemId))
            {
                return false;
            }

            SaveState(state);
            return true;
        }
    }

    // Loads the cached state, reading and parsing the file on first use. A
    // missing file, an unreadable file, or a payload that does not deserialize
    // to the expected shape all degrade to an empty watchlist.
    private Dictionary<string, List<Guid>> LoadState()
    {
        if (_cache is not null)
        {
            return _cache;
        }

        var state = new Dictionary<string, List<Guid>>(StringComparer.Ordinal);
        try
        {
            if (File.Exists(_filePath))
            {
                var json = File.ReadAllText(_filePath);
                var parsed = JsonConvert.DeserializeObject<Dictionary<string, List<Guid>>>(json);
                if (parsed is not null)
                {
                    foreach (var (key, value) in parsed)
                    {
                        state[key] = value ?? [];
                    }
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // Corrupt or unreadable file: start from an empty watchlist.
            state.Clear();
        }

        _cache = state;
        return state;
    }

    // Serializes the state to a temporary file in the same directory and moves
    // it over the real file, so readers never observe a partial write.
    private void SaveState(Dictionary<string, List<Guid>> state)
    {
        var directory = Path.GetDirectoryName(_filePath)!;
        Directory.CreateDirectory(directory);

        var tempPath = _filePath + ".tmp";
        File.WriteAllText(tempPath, JsonConvert.SerializeObject(state, Formatting.Indented));
        File.Move(tempPath, _filePath, overwrite: true);
    }
}