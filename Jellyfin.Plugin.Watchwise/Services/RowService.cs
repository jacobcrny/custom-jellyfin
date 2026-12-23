using Jellyfin.Plugin.Watchwise.Engine;

namespace Jellyfin.Plugin.Watchwise.Services;

/// <summary>
/// The row service: per-user rows, cache-first. A cache hit serves the
/// cached rows only when they were built with the provider's current engine
/// settings — a settings-page save changes the fingerprint and the next read
/// rebuilds without waiting for the nightly refresh (ticket #10). A miss (or
/// a fingerprint mismatch) builds the user's engine inputs at the Jellyfin
/// boundary, assembles them with the pure engine, and stores the result under
/// the user's id together with the settings fingerprint. Recompute always
/// rebuilds and refreshes the cache; Invalidate drops one user's entry (the
/// post-playback hook and the nightly refresh task use it for lazy recompute).
/// </summary>
/// <remarks>
/// Every entry is keyed strictly by user id — one user's rows never mix with
/// another's (ADR-0001: no household blending). The engine is pure and
/// deterministic; the clock is injectable so tests pin time.
/// </remarks>
public sealed class RowService
{
    private readonly IRowDataProvider _dataProvider;
    private readonly RowCache _cache;
    private readonly Func<DateTime> _clock;

    /// <summary>
    /// Initializes a new instance of the <see cref="RowService"/> class.
    /// </summary>
    /// <param name="dataProvider">The Jellyfin boundary that builds engine inputs.</param>
    /// <param name="cache">The per-user row cache.</param>
    /// <param name="clock">Current-time source; defaults to UTC now.</param>
    public RowService(IRowDataProvider dataProvider, RowCache cache, Func<DateTime>? clock = null)
    {
        _dataProvider = dataProvider;
        _cache = cache;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    /// <summary>
    /// Gets one user's rows: the cached entry when it matches the provider's
    /// current engine settings, otherwise a fresh build that is stored and
    /// returned. A settings-page save changes the fingerprint, so the next
    /// read rebuilds without waiting for the nightly refresh (ticket #10).
    /// </summary>
    /// <param name="userId">The requesting user's id.</param>
    /// <returns>The user's assembled rows.</returns>
    public IReadOnlyList<Row> GetRows(Guid userId)
    {
        if (_cache.TryGet(userId, out var entry) && entry.Settings.Equals(_dataProvider.CurrentSettings))
        {
            return entry.Rows;
        }

        return Recompute(userId);
    }

    /// <summary>
    /// Rebuilds one user's rows from the Jellyfin boundary and refreshes the
    /// cache, whether or not an entry existed.
    /// </summary>
    /// <param name="userId">The user whose rows are rebuilt.</param>
    /// <returns>The freshly assembled rows.</returns>
    public IReadOnlyList<Row> Recompute(Guid userId)
    {
        var inputs = _dataProvider.Build(userId);
        var rows = RowAssembler.Assemble(new EngineInputs(inputs.History, inputs.Library, inputs.Settings, _clock()));
        _cache.Set(userId, rows, inputs.Settings);
        return rows;
    }

    /// <summary>
    /// Drops one user's cached entry; the next read rebuilds it lazily.
    /// </summary>
    /// <param name="userId">The user whose entry is dropped.</param>
    public void Invalidate(Guid userId) => _cache.Invalidate(userId);
}