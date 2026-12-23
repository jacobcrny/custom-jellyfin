using System.Security.Claims;

namespace Jellyfin.Plugin.Watchwise.Api;

/// <summary>
/// Resolves the requesting user from the authenticated principal. The
/// endpoint takes no userId parameter — strict per-user isolation
/// (ADR-0001) — so the principal's "Jellyfin-UserId" claim is the only
/// identity source. Jellyfin's InternalClaimTypes is internal to the
/// server, so the plugin replicates the claim logic rather than referencing
/// it: the claim type is matched case-insensitively and the value must
/// parse to a non-empty Guid; anything else stays unresolved and the
/// controller answers 401.
/// </summary>
public static class RequestUserResolver
{
    /// <summary>
    /// The claim type Jellyfin stamps on authenticated principals,
    /// replicating the server's internal constant.
    /// </summary>
    public const string UserIdClaimType = "Jellyfin-UserId";

    /// <summary>
    /// Tries to resolve the requesting user's id from the principal.
    /// </summary>
    /// <param name="principal">The authenticated request principal, or null.</param>
    /// <param name="userId">The resolved user id, or <see cref="Guid.Empty"/> when unresolved.</param>
    /// <returns>Whether a valid user id was resolved.</returns>
    public static bool TryResolveUserId(ClaimsPrincipal? principal, out Guid userId)
    {
        userId = Guid.Empty;
        if (principal is null)
        {
            return false;
        }

        foreach (var claim in principal.Claims)
        {
            if (!string.Equals(claim.Type, UserIdClaimType, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return Guid.TryParse(claim.Value, out userId) && userId != Guid.Empty;
        }

        return false;
    }
}