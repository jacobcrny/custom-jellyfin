using Jellyfin.Plugin.Watchwise.Engine;

namespace Jellyfin.Plugin.Watchwise.Api;

/// <summary>
/// Maps engine rows onto the API DTOs. The mapping preserves order and
/// carries every fact verbatim; Kind becomes its string name so the widget's
/// JSON contract is a plain string, and nulls stay null — the server's JSON
/// defaults omit them from the response.
/// </summary>
public static class RowDtoMapper
{
    /// <summary>
    /// Maps one assembled row onto its API shape.
    /// </summary>
    /// <param name="row">The assembled row.</param>
    /// <returns>The row's API shape.</returns>
    public static RowDto ToDto(Row row) =>
        new(row.Heading, [.. row.Candidates.Select(ToDto)]);

    /// <summary>
    /// Maps assembled rows onto their API shapes, preserving order.
    /// </summary>
    /// <param name="rows">The assembled rows.</param>
    /// <returns>The rows' API shapes.</returns>
    public static IReadOnlyList<RowDto> ToDtos(IReadOnlyList<Row> rows) =>
        [.. rows.Select(ToDto)];

    /// <summary>
    /// Maps one candidate snapshot onto its API shape.
    /// </summary>
    /// <param name="candidate">The candidate snapshot.</param>
    /// <returns>The candidate's API shape.</returns>
    public static CandidateDto ToDto(CandidateSnapshot candidate) =>
        new(
            candidate.Id,
            candidate.Kind.ToString(),
            candidate.Name,
            [.. candidate.Genres],
            candidate.Persons is { } persons ? [.. persons] : null,
            candidate.CommunityRating,
            candidate.Year,
            candidate.SortName);
}