namespace Jellyfin.Plugin.Watchwise.Api;

/// <summary>
/// The API shape of one home row, decoupled from the engine record so the
/// wire contract can evolve without touching the engine. Ticket #8's widget
/// consumes this shape; the serialized form is pinned by RowDtoMapperTests.
/// </summary>
/// <param name="Heading">The row's fixed heading.</param>
/// <param name="Candidates">The row's ranked candidates.</param>
public sealed record RowDto(string Heading, IReadOnlyList<CandidateDto> Candidates);

/// <summary>
/// The API shape of one ranked candidate. Kind is the item kind's string
/// name ("Movie"/"Series") so the widget can branch on it without an enum
/// mapping of its own.
/// </summary>
/// <param name="Id">Identifier of the source library item.</param>
/// <param name="Kind">Item kind as a string: "Movie" or "Series".</param>
/// <param name="Name">Display name.</param>
/// <param name="Genres">Genres attached to the item.</param>
/// <param name="Persons">Credited person names, or null when unknown.</param>
/// <param name="CommunityRating">Community rating, or null when unrated.</param>
/// <param name="Year">Production year, or null when unknown (spec #14 story 13: cards carry the year).</param>
/// <param name="SortName">Sort name, or null when unknown (the widget derives the card's data-prefix from SortName || Name, contract §1.1).</param>
public sealed record CandidateDto(
    Guid Id,
    string Kind,
    string Name,
    IReadOnlyList<string> Genres,
    IReadOnlyList<string>? Persons,
    float? CommunityRating,
    int? Year = null,
    string? SortName = null);

/// <summary>
/// The envelope <c>GET /Watchwise/Rows</c> answers with (spec #14, ticket
/// #16): the requesting user's rows plus the admin-configured hide list, so
/// the widget needs one round trip to render and hide stock sections.
/// The serialized form is pinned by RowsControllerTests under the server's
/// PascalCase JSON contract.
/// </summary>
/// <param name="Rows">The user's rows, For You first.</param>
/// <param name="HiddenHeadings">The stock section headings the widget hides, one per entry.</param>
public sealed record RowsEnvelopeDto(
    IReadOnlyList<RowDto> Rows,
    IReadOnlyList<string> HiddenHeadings);