using Jellyfin.Plugin.Watchwise.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Watchwise.Api;

/// <summary>
/// Watchwise's watchlist REST API (ticket #8, issue #8): a minimal per-user
/// toggle for the home-screen hero's Watchlist button. The endpoints take no
/// userId parameter — strict per-user isolation (ADR-0001), same identity
/// resolution as <see cref="RowsController"/> — so a caller can only ever
/// read or change the requesting user's own list. Unauthenticated or
/// unresolvable requests answer 401.
/// </summary>
/// <remarks>
/// GET returns a bare array of item ids in add order; POST and DELETE are
/// idempotent and answer 204 whether or not the item was already in (or
/// absent from) the list, so the widget's button can treat every successful
/// response as "state now matches the click". v1 renders no watchlist row —
/// the toggle is the whole feature.
/// </remarks>
[ApiController]
[Route("Watchwise")]
[Authorize]
public class WatchlistController : ControllerBase
{
    private readonly WatchlistStore _watchlistStore;

    /// <summary>
    /// Initializes a new instance of the <see cref="WatchlistController"/> class.
    /// </summary>
    /// <param name="watchlistStore">The per-user watchlist store.</param>
    public WatchlistController(WatchlistStore watchlistStore) => _watchlistStore = watchlistStore;

    /// <summary>
    /// Gets the requesting user's watchlist: item ids in add order.
    /// </summary>
    /// <returns>The user's item ids, or 401 when the request carries no valid user identity.</returns>
    [HttpGet("Watchlist")]
    [Produces("application/json")]
    public ActionResult<IReadOnlyList<Guid>> GetWatchlist()
    {
        if (!RequestUserResolver.TryResolveUserId(User, out var userId))
        {
            return Unauthorized();
        }

        return Ok(_watchlistStore.Get(userId.ToString()));
    }

    /// <summary>
    /// Adds an item to the requesting user's watchlist.
    /// </summary>
    /// <param name="itemId">The item to add.</param>
    /// <returns>204 No Content — idempotent, also when the item was already listed.</returns>
    [HttpPost("Watchlist/{itemId:guid}")]
    public ActionResult AddToWatchlist(Guid itemId)
    {
        if (!RequestUserResolver.TryResolveUserId(User, out var userId))
        {
            return Unauthorized();
        }

        _watchlistStore.Add(userId.ToString(), itemId);
        return NoContent();
    }

    /// <summary>
    /// Removes an item from the requesting user's watchlist.
    /// </summary>
    /// <param name="itemId">The item to remove.</param>
    /// <returns>204 No Content — idempotent, also when the item was not listed.</returns>
    [HttpDelete("Watchlist/{itemId:guid}")]
    public ActionResult RemoveFromWatchlist(Guid itemId)
    {
        if (!RequestUserResolver.TryResolveUserId(User, out var userId))
        {
            return Unauthorized();
        }

        _watchlistStore.Remove(userId.ToString(), itemId);
        return NoContent();
    }
}