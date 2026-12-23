using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Jellyfin.Plugin.Watchwise.Engine;

namespace Jellyfin.Plugin.Watchwise.Services;

/// <summary>
/// The per-user row cache: assembled rows keyed strictly by user id. Each
/// user's entry holds only their own rows — no household blending (ADR-0001)
/// — and invalidation drops exactly one user's entry. Thread-safe: the API,
/// the nightly refresh task, and the post-playback hook all touch it.
/// </summary>
public sealed class RowCache
{
    private readonly ConcurrentDictionary<Guid, IReadOnlyList<Row>> _rows = new();

    /// <summary>
    /// Tries to read one user's cached rows.
    /// </summary>
    /// <param name="userId">The user whose rows are read.</param>
    /// <param name="rows">The cached rows, when present.</param>
    /// <returns>Whether the user had a cached entry.</returns>
    public bool TryGet(Guid userId, [MaybeNullWhen(false)] out IReadOnlyList<Row> rows) =>
        _rows.TryGetValue(userId, out rows);

    /// <summary>
    /// Stores one user's assembled rows, replacing any previous entry.
    /// </summary>
    /// <param name="userId">The user whose rows are stored.</param>
    /// <param name="rows">The assembled rows.</param>
    public void Set(Guid userId, IReadOnlyList<Row> rows) => _rows[userId] = rows;

    /// <summary>
    /// Drops one user's cached entry; the next read rebuilds it.
    /// </summary>
    /// <param name="userId">The user whose entry is dropped.</param>
    public void Invalidate(Guid userId) => _rows.TryRemove(userId, out _);

    /// <summary>
    /// Drops every cached entry — used by the nightly refresh task.
    /// </summary>
    public void InvalidateAll() => _rows.Clear();
}