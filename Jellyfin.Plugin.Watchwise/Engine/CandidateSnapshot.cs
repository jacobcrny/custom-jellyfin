namespace Jellyfin.Plugin.Watchwise.Engine;

/// <summary>
/// The library item kinds the recommendation engine understands. Episodes
/// are deliberately absent: episodes exist only inside a watch-history
/// snapshot (playback records plus the episode-to-series rollup), so a
/// series is the only form a TV title can take in a Candidate list — a
/// series never surfaces as episodes (spec #1, story 4; ADR-0001).
/// </summary>
public enum ItemKind
{
    /// <summary>A movie.</summary>
    Movie,

    /// <summary>A TV series.</summary>
    Series,
}

/// <summary>
/// A plain snapshot of a library item — a movie or a series — as seen by
/// the pure engine. Contains no Jellyfin types; the adapter layer maps
/// Jellyfin DTOs onto this shape.
/// </summary>
/// <param name="Id">Identifier of the source library item.</param>
/// <param name="Kind">Item kind.</param>
/// <param name="Name">Display name, used for deterministic tie-breaks.</param>
/// <param name="Genres">Genres attached to the item, matched case-insensitively when scoring.</param>
/// <param name="Persons">Cast and crew person names credited to the item, used for shared-cast scoring; null or empty when unknown.</param>
/// <param name="CommunityRating">Community rating, if any; null when unrated.</param>
/// <param name="Year">Production year of the item, if any; null when unknown. Presentation-only (the engine does not score on it).</param>
/// <param name="SortName">The item's sort name, if any; null when unknown. Presentation-only — the widget derives the card's data-prefix from SortName || Name (contract §1.1).</param>
/// <remarks>
/// Deliberately carries no parent title (v0.2.0 review SPEC-F1, recorded
/// deferral): candidates are movies and series only — episodes never map
/// (ADR-0001) — and a Series item has no parent in Jellyfin, so there is no
/// source data for the widget's Series parent-title line. Spec #14 story
/// 13's "parent title for series" therefore has no candidate-model
/// semantics; the widget's ParentTitle branch stays for a future candidate
/// source that genuinely has one.
/// </remarks>
public sealed record CandidateSnapshot(
    Guid Id,
    ItemKind Kind,
    string Name,
    IReadOnlyCollection<string> Genres,
    IReadOnlyCollection<string>? Persons = null,
    float? CommunityRating = null,
    int? Year = null,
    string? SortName = null);