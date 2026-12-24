using System.Text.Json;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.Watchwise.Api;
using Jellyfin.Plugin.Watchwise.Engine;

namespace Jellyfin.Plugin.Watchwise.Tests;

/// <summary>
/// Seam: the API contract ticket #8's widget consumes. The DTOs are decoupled
/// from the engine records, and the serialized shape is pinned here — the
/// Jellyfin server serves PascalCase JSON and omits nulls, so the widget's
/// contract test asserts exactly that shape: PascalCase keys, Kind as a
/// string ("Movie"/"Series"), Guid ids as strings, null Persons/rating/
/// Year/SortName omitted.
/// </summary>
public class RowDtoMapperTests
{
    /// <summary>Mirrors the server's JSON defaults: PascalCase property names, nulls omitted.</summary>
    private static readonly JsonSerializerOptions ServerJsonOptions = new()
    {
        PropertyNamingPolicy = null,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private static CandidateSnapshot Sample() =>
        new(Guid.NewGuid(), ItemKind.Movie, "Arrival", ["Sci-Fi", "Drama"], ["Denis Villeneuve"], 8.5f);

    [Fact]
    public void Mapper_preserves_heading_and_candidate_order()
    {
        var first = Sample();
        var second = Sample();
        var row = new Row(Row.ForYouHeading, [first, second]);

        var dto = RowDtoMapper.ToDto(row);

        Assert.Equal(Row.ForYouHeading, dto.Heading);
        Assert.Equal([first.Id, second.Id], dto.Candidates.Select(candidate => candidate.Id));
    }

    [Fact]
    public void Kind_maps_to_its_string_name_so_the_widget_can_branch_on_it()
    {
        var movie = new CandidateSnapshot(Guid.NewGuid(), ItemKind.Movie, "M", []);
        var series = new CandidateSnapshot(Guid.NewGuid(), ItemKind.Series, "S", []);

        var dto = RowDtoMapper.ToDto(new Row("H", [movie, series]));

        Assert.Equal(["Movie", "Series"], dto.Candidates.Select(candidate => candidate.Kind));
    }

    [Fact]
    public void Persons_and_rating_are_carried_when_present()
    {
        var candidate = Sample();

        var dto = RowDtoMapper.ToDto(new Row("H", [candidate]));

        var mapped = Assert.Single(dto.Candidates);
        Assert.Equal(["Denis Villeneuve"], mapped.Persons);
        Assert.Equal(8.5f, mapped.CommunityRating);
    }

    [Fact]
    public void Serialized_shape_matches_the_server_contract_ticket_8_consumes()
    {
        var id = Guid.NewGuid();
        var row = new Row(Row.ForYouHeading, [new CandidateSnapshot(id, ItemKind.Series, "Severance", ["Thriller"], null, 8.7f)]);

        var json = JsonSerializer.Serialize(RowDtoMapper.ToDtos([row]), ServerJsonOptions);
        var root = JsonNode.Parse(json)!.AsArray();

        var rowNode = Assert.Single(root)!.AsObject();
        Assert.Equal(Row.ForYouHeading, rowNode["Heading"]!.GetValue<string>());

        var candidates = rowNode["Candidates"]!.AsArray();
        var candidate = Assert.Single(candidates)!.AsObject();
        Assert.Equal(id.ToString(), candidate["Id"]!.GetValue<string>());
        Assert.Equal("Series", candidate["Kind"]!.GetValue<string>());
        Assert.Equal("Severance", candidate["Name"]!.GetValue<string>());
        Assert.Equal(["Thriller"], candidate["Genres"]!.AsArray().Select(node => node!.GetValue<string>()));
        Assert.Equal(8.7f, candidate["CommunityRating"]!.GetValue<float>());

        // Null Persons is omitted, not serialized as null.
        Assert.False(candidate.ContainsKey("Persons"));
    }

    [Fact]
    public void Year_and_sort_name_are_carried_when_present()
    {
        // Spec #14 story 13: the wire carries the year (ProductionYear) and
        // the sort name (prefix source, contract §1.1/§5.2) alongside the
        // existing facts.
        var candidate = new CandidateSnapshot(
            Guid.NewGuid(), ItemKind.Movie, "Arrival", ["Sci-Fi"], null, null, 2016, "Arrival");

        var dto = RowDtoMapper.ToDto(new Row("H", [candidate]));

        var mapped = Assert.Single(dto.Candidates);
        Assert.Equal(2016, mapped.Year);
        Assert.Equal("Arrival", mapped.SortName);
    }

    [Fact]
    public void Serialized_shape_carries_year_and_sort_name_under_pascal_case_keys()
    {
        var candidate = new CandidateSnapshot(
            Guid.NewGuid(), ItemKind.Series, "Severance", ["Thriller"], null, 8.7f, 2024, "Severance");

        var json = JsonSerializer.Serialize(RowDtoMapper.ToDto(new Row("H", [candidate])), ServerJsonOptions);
        var node = JsonNode.Parse(json)!.AsObject()["Candidates"]!.AsArray()[0]!.AsObject();

        // The server's JSON contract: PascalCase keys, non-null values present.
        Assert.Equal(2024, node["Year"]!.GetValue<int>());
        Assert.Equal("Severance", node["SortName"]!.GetValue<string>());
    }

    [Fact]
    public void Null_year_and_sort_name_are_omitted_from_the_serialized_shape()
    {
        var candidate = new CandidateSnapshot(Guid.NewGuid(), ItemKind.Movie, "No Metadata", []);

        var json = JsonSerializer.Serialize(RowDtoMapper.ToDto(new Row("H", [candidate])), ServerJsonOptions);
        var node = JsonNode.Parse(json)!.AsObject()["Candidates"]!.AsArray()[0]!.AsObject();

        // Nulls stay omitted, exactly like Persons/CommunityRating.
        Assert.False(node.ContainsKey("Year"));
        Assert.False(node.ContainsKey("SortName"));
    }

    [Fact]
    public void Unrated_candidate_omits_the_rating_key()
    {
        var row = new Row(Row.ForYouHeading, [new CandidateSnapshot(Guid.NewGuid(), ItemKind.Movie, "Unrated", [])]);

        var json = JsonSerializer.Serialize(RowDtoMapper.ToDto(row), ServerJsonOptions);
        var candidate = JsonNode.Parse(json)!.AsObject()["Candidates"]!.AsArray()[0]!.AsObject();

        Assert.False(candidate.ContainsKey("CommunityRating"));
    }
}