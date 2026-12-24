using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.Watchwise.Api;
using Jellyfin.Plugin.Watchwise.Configuration;
using Jellyfin.Plugin.Watchwise.Engine;
using Jellyfin.Plugin.Watchwise.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Watchwise.Tests;

/// <summary>
/// Seam: the Rows API surface (ticket #16). <c>GET /Watchwise/Rows</c> now
/// answers with an envelope — the requesting user's rows plus the admin's
/// hide list — in one response (spec #14: no new endpoint, no extra round
/// trip for the widget). Unauthenticated requests still answer 401 (strict
/// per-user isolation, ADR-0001). The row service and its Jellyfin boundary
/// are the real ones with a faked data provider (the RowServiceTests
/// pattern); the serialized shape is pinned in the server's PascalCase JSON
/// contract like RowDtoMapperTests.
/// </summary>
public class RowsControllerTests
{
    /// <summary>Mirrors the server's JSON defaults: PascalCase property names, nulls omitted.</summary>
    private static readonly JsonSerializerOptions ServerJsonOptions = new()
    {
        PropertyNamingPolicy = null,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Fake Jellyfin boundary: one fixed input set for any user.</summary>
    private sealed class FakeRowDataProvider : IRowDataProvider
    {
        public RowEngineInputs Inputs { get; set; } = new(
            EngineFixtures.History(),
            [EngineFixtures.Item("Arrival", ["Sci-Fi"], communityRating: 8.5f)],
            EngineSettings.Default);

        public EngineSettings CurrentSettings => Inputs.Settings;

        public RowEngineInputs Build(Guid userId) => Inputs;
    }

    private static RowsController Controller(Guid? userId, Func<PluginConfiguration> configuration)
    {
        var controller = new RowsController(
            new RowService(new FakeRowDataProvider(), new RowCache(), () => EngineFixtures.Now),
            configuration);

        if (userId is { } id)
        {
            controller.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(RequestUserResolver.UserIdClaimType, id.ToString())],
                        authenticationType: "Test")),
                },
            };
        }

        return controller;
    }

    private static Func<PluginConfiguration> Config(params string[] hiddenHeadings) =>
        () => new PluginConfiguration { HiddenStockSectionHeadings = hiddenHeadings };

    [Fact]
    public void An_authenticated_request_gets_the_rows_and_the_hide_list_in_one_envelope()
    {
        var controller = Controller(Guid.NewGuid(), Config("My Media", "Next Up"));

        var result = controller.GetRows();

        var envelope = Assert.IsType<RowsEnvelopeDto>(Assert.IsType<OkObjectResult>(result.Result).Value);

        // The user's rows: cold start, one rated movie — the For You row.
        var row = Assert.Single(envelope.Rows);
        Assert.Equal(Row.ForYouHeading, row.Heading);
        var candidate = Assert.Single(row.Candidates);
        Assert.Equal("Arrival", candidate.Name);
        Assert.Equal("Movie", candidate.Kind);

        // The hide list rides along from the live configuration.
        Assert.Equal(["My Media", "Next Up"], envelope.HiddenHeadings);
    }

    [Fact]
    public void A_request_without_a_user_identity_still_answers_401()
    {
        var controller = Controller(null, Config("My Media"));

        Assert.IsType<UnauthorizedResult>(controller.GetRows().Result);
    }

    [Fact]
    public void The_envelope_serializes_in_the_server_json_contract()
    {
        var envelope = new RowsEnvelopeDto(
            RowDtoMapper.ToDtos([new Row(Row.ForYouHeading, [EngineFixtures.Item("Arrival", communityRating: 8.5f)])]),
            ["My Media", "Next Up"]);

        var json = JsonSerializer.Serialize(envelope, ServerJsonOptions);
        var root = JsonNode.Parse(json)!.AsObject();

        var rowNode = Assert.Single(root["Rows"]!.AsArray())!.AsObject();
        Assert.Equal(Row.ForYouHeading, rowNode["Heading"]!.GetValue<string>());
        Assert.Equal(["My Media", "Next Up"], root["HiddenHeadings"]!.AsArray().Select(node => node!.GetValue<string>()));
    }
}