using System.Security.Claims;
using Jellyfin.Plugin.Watchwise.Api;

namespace Jellyfin.Plugin.Watchwise.Tests;

/// <summary>
/// Seam: request identity. The endpoint takes no userId parameter — strict
/// per-user isolation (ADR-0001) — so the authenticated principal's
/// "Jellyfin-UserId" claim is the only identity source. Jellyfin's
/// InternalClaimTypes is internal to the server, so the plugin replicates
/// the claim logic: type matched case-insensitively, value parsed to a
/// non-empty Guid, anything else unresolved (the controller answers 401).
/// </summary>
public class RequestUserResolverTests
{
    private static ClaimsPrincipal WithClaims(params Claim[] claims) =>
        new(new ClaimsIdentity(claims, authenticationType: "Test"));

    [Fact]
    public void A_valid_user_id_claim_resolves_to_that_user()
    {
        var userId = Guid.NewGuid();
        var principal = WithClaims(new Claim("Jellyfin-UserId", userId.ToString()));

        Assert.True(RequestUserResolver.TryResolveUserId(principal, out var resolved));
        Assert.Equal(userId, resolved);
    }

    [Fact]
    public void The_claim_type_is_matched_case_insensitively()
    {
        var userId = Guid.NewGuid();
        var principal = WithClaims(new Claim("jellyfin-userid", userId.ToString()));

        Assert.True(RequestUserResolver.TryResolveUserId(principal, out var resolved));
        Assert.Equal(userId, resolved);
    }

    [Fact]
    public void A_missing_claim_leaves_the_user_unresolved()
    {
        var principal = WithClaims(new Claim("Jellyfin-DeviceId", "device-1"));

        Assert.False(RequestUserResolver.TryResolveUserId(principal, out var userId));
        Assert.Equal(Guid.Empty, userId);
    }

    [Fact]
    public void A_malformed_claim_value_is_rejected()
    {
        var principal = WithClaims(new Claim("Jellyfin-UserId", "not-a-guid"));

        Assert.False(RequestUserResolver.TryResolveUserId(principal, out var userId));
        Assert.Equal(Guid.Empty, userId);
    }

    [Fact]
    public void An_empty_guid_claim_value_is_rejected()
    {
        var principal = WithClaims(new Claim("Jellyfin-UserId", Guid.Empty.ToString()));

        Assert.False(RequestUserResolver.TryResolveUserId(principal, out var userId));
        Assert.Equal(Guid.Empty, userId);
    }

    [Fact]
    public void A_null_principal_is_rejected()
    {
        Assert.False(RequestUserResolver.TryResolveUserId(null, out var userId));
        Assert.Equal(Guid.Empty, userId);
    }
}