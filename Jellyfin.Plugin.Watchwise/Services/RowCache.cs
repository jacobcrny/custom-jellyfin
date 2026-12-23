using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Jellyfin.Plugin.Watchwise.Engine;

namespace Jellyfin.Plugin.Watchwise.Services;

/// <summary>
/// The per-user row cache: assembled rows keyed strictly by user id. Each
/// user's entry holds only their own rows — no household blending (ADR-0001)
/// — carries the engine settings the rows were built with (the fingerprint
/// the row service compares against the provider's current settings, so a
/// config save invalidates on the next read, ticket #10), and invalidation
/// drops exactly one user's entry. Thread-safe: the API, the nightly refresh
/// task, and the post-playback hook all touch it.
/// </summary>
public sealed class RowCache
{
    private readonly ConcurrentDictionary<Guid, RowCacheEntry> _entries = new();

    /// <summary>
    /// Tries to read one user's cached entry.
    /// </summary>
    /// <param name="userId">The user whose entry is read.</param>
    /// <param name="entry">The cached entry, when present.</param>
    /// <returns>Whether the user had a cached entry.</returns>
    public bool TryGet(Guid userId, [MaybeNullWhen(false)] out RowCacheEntry entry) =>
        _entries.TryGetValue(userId, out entry);

    /// <summary>
    /// Stores one user's assembled rows and the settings they were built
    /// with, replacing any previous entry.
    /// </summary>
    /// <param name="userId">The user whose rows are stored.</param>
    /// <param name="rows">The assembled rows.</param>
    /// <param name="settings">The engine settings the rows were built with.</param>
    public void Set(Guid userId, IReadOnlyList<Row> rows, EngineSettings settings) =>
        _entries[userId] = new RowCacheEntry(rows, settings);

    /// <summary>
    /// Drops one user's cached entry; the next read rebuilds it.
    /// </summary>
    /// <param name="userId">The user whose entry is dropped.</param>
    public void Invalidate(Guid userId) => _entries.TryRemove(userId, out _);

    /// <summary>
    /// Drops every cached entry — used by the nightly refresh task.
    /// </summary>
    public void InvalidateAll() => _entries.Clear();
}

/// <summary>
/// One user's cached entry: the assembled rows plus the engine settings they
/// were built with. The settings are the fingerprint the row service compares
/// against <see cref="IRowDataProvider.CurrentSettings"/> to invalidate on a
/// config save (ticket #10).
/// </summary>
/// <param name="Rows">The assembled rows.</param>
/// <param name="Settings">The engine settings the rows were built with.</param>
public sealed record RowCacheEntry(IReadOnlyList<Row> Rows, EngineSettings Settings);