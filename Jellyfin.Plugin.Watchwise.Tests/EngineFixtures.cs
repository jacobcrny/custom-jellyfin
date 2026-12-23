using Jellyfin.Plugin.Watchwise.Engine;

namespace Jellyfin.Plugin.Watchwise.Tests;

/// <summary>
/// Shared input fixtures for the engine test suites: the fixed clock, the
/// candidate builder, and the watch-history builders. The suites differ in
/// what they exercise, not in how they shape inputs — keeping the fixtures
/// in one place means a fixture change moves every suite at once. The
/// suites keep their own Settings helpers and entry-point wrappers, which
/// differ meaningfully per suite.
/// </summary>
internal static class EngineFixtures
{
    internal static readonly DateTime Now = new(2026, 12, 20, 3, 0, 0, DateTimeKind.Utc);

    internal static CandidateSnapshot Item(
        string name = "",
        string[]? genres = null,
        string[]? persons = null,
        Guid? id = null,
        ItemKind kind = ItemKind.Movie,
        float? communityRating = 8.0f) => new(
            id ?? Guid.NewGuid(),
            kind,
            name,
            genres ?? [],
            persons,
            communityRating);

    internal static WatchHistorySnapshot History(params (Guid ItemId, DateTime LastPlayed)[] played) =>
        new(
            played
                .Select(entry => new PlaybackRecord(entry.ItemId, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: entry.LastPlayed))
                .ToList(),
            []);

    internal static WatchHistorySnapshot HistoryWithEpisodes(
        (Guid ItemId, DateTime LastPlayed)[] played,
        EpisodeRollup[] rollups) =>
        new(
            played
                .Select(entry => new PlaybackRecord(entry.ItemId, Played: true, PlayCount: 1, PlaybackPositionTicks: 0, LastPlayedDate: entry.LastPlayed))
                .ToList(),
            rollups);
}
