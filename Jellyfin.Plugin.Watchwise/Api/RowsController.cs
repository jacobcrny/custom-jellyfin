using Jellyfin.Plugin.Watchwise.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Watchwise.Api;

/// <summary>
/// Watchwise's own REST API. <c>GET /Watchwise/Rows</c> returns the rows for
/// the authenticated requesting user only — there is no userId parameter, so
/// no caller can ask for another user's rows (strict per-user isolation,
/// ADR-0001). The response shape is pinned by RowDtoMapperTests for ticket
/// #8's widget; unauthenticated or unresolvable requests answer 401.
/// </summary>
[ApiController]
[Route("Watchwise")]
[Authorize]
public class RowsController : ControllerBase
{
    private readonly RowService _rowService;

    /// <summary>
    /// Initializes a new instance of the <see cref="RowsController"/> class.
    /// </summary>
    /// <param name="rowService">The per-user row service.</param>
    public RowsController(RowService rowService) => _rowService = rowService;

    /// <summary>
    /// Gets the requesting user's home rows: For You first, then Because You
    /// Watched rows in seed-recency order.
    /// </summary>
    /// <returns>The user's rows, or 401 when the request carries no valid user identity.</returns>
    [HttpGet("Rows")]
    [Produces("application/json")]
    public ActionResult<IReadOnlyList<RowDto>> GetRows()
    {
        if (!RequestUserResolver.TryResolveUserId(User, out var userId))
        {
            return Unauthorized();
        }

        return Ok(RowDtoMapper.ToDtos(_rowService.GetRows(userId)));
    }
}