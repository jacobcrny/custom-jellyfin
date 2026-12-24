using Jellyfin.Plugin.Watchwise.Configuration;
using Jellyfin.Plugin.Watchwise.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Watchwise.Api;

/// <summary>
/// Watchwise's own REST API. <c>GET /Watchwise/Rows</c> answers with an
/// envelope — the authenticated requesting user's rows plus the admin's
/// hide list (spec #14, ticket #16) — and nothing else: there is no userId
/// parameter, so no caller can ask for another user's rows (strict per-user
/// isolation, ADR-0001). The response shape is pinned by RowDtoMapperTests
/// and RowsControllerTests for ticket #8's widget; unauthenticated or
/// unresolvable requests answer 401.
/// </summary>
[ApiController]
[Route("Watchwise")]
[Authorize]
public class RowsController : ControllerBase
{
    private readonly RowService _rowService;
    private readonly Func<PluginConfiguration> _configuration;

    /// <summary>
    /// Initializes a new instance of the <see cref="RowsController"/> class.
    /// </summary>
    /// <param name="rowService">The per-user row service.</param>
    /// <param name="configuration">
    /// Accessor for the live plugin configuration (the DI-registered
    /// <see cref="Func{TResult}"/> singleton), so the hide list always rides
    /// along current even if the config page changed it since startup.
    /// </param>
    public RowsController(RowService rowService, Func<PluginConfiguration> configuration)
    {
        _rowService = rowService;
        _configuration = configuration;
    }

    /// <summary>
    /// Gets the requesting user's home rows — For You first, then Because
    /// You Watched rows in seed-recency order — together with the configured
    /// stock-section heading hide list.
    /// </summary>
    /// <returns>The rows-and-hide-list envelope, or 401 when the request carries no valid user identity.</returns>
    [HttpGet("Rows")]
    [Produces("application/json")]
    public ActionResult<RowsEnvelopeDto> GetRows()
    {
        if (!RequestUserResolver.TryResolveUserId(User, out var userId))
        {
            return Unauthorized();
        }

        return Ok(new RowsEnvelopeDto(
            RowDtoMapper.ToDtos(_rowService.GetRows(userId)),
            _configuration().HiddenStockSectionHeadings));
    }
}