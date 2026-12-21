using System.Security.Claims;
using FurpaMerkezApi.Application.Authentication.Contracts;
using FurpaMerkezApi.Application.Security;
using FurpaMerkezApi.Infrastructure.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Caching.Memory;

namespace FurpaMerkezApi.WebApi.Security;

public sealed class SessionAccessProfileClaimsTransformation(
    ISessionAccessProfileResolver resolver,
    IMemoryCache cache,
    IHttpContextAccessor httpContextAccessor,
    IConfiguration configuration) : IClaimsTransformation
{
    private const string RefreshedClaim = "furpa_access_profile_refreshed";
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(2);

    public async Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        if (principal.Identity?.IsAuthenticated != true || principal.HasClaim(claim => claim.Type == RefreshedClaim))
            return principal;
        if (!Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return new ClaimsPrincipal(new ClaimsIdentity());

        // Direct e-despatch is the existing Auth DB outage path for an authenticated administrator.
        var request = httpContextAccessor.HttpContext?.Request;
        if (principal.IsInRole(AuthorizationConstants.AdministratorRoleName) &&
            string.Equals(configuration["EDespatchRuntime:SubmissionMode"], "Direct", StringComparison.OrdinalIgnoreCase) &&
            request is not null && HttpMethods.IsPost(request.Method) &&
            (request.Path.Value?.EndsWith("/e-irsaliye", StringComparison.OrdinalIgnoreCase) == true ||
             (request.Path.StartsWithSegments("/api/legacy/e-irsaliye") &&
              request.Path.Value?.EndsWith("/gonder", StringComparison.OrdinalIgnoreCase) == true)))
            return principal;

        var clientType = AuthenticationClientTypes.Normalize(principal.FindFirstValue("client_type"));
        var key = SessionAccessProfileCacheKeys.Create(userId, clientType);
        var revision = cache.Get<Guid>(SessionAccessProfileCacheKeys.RevisionKey);
        if (!cache.TryGetValue<ProfileSnapshot>(key, out var snapshot) || snapshot?.Revision != revision)
        {
            snapshot = new ProfileSnapshot(
                await resolver.ResolveCurrentAsync(userId, clientType, CancellationToken.None), revision);
            cache.Set(key, snapshot, CacheDuration);
        }
        if (snapshot?.Profile is null) return new ClaimsPrincipal(new ClaimsIdentity());

        var transformed = new ClaimsPrincipal(principal.Identities.Select(identity => new ClaimsIdentity(identity)));
        foreach (var identity in transformed.Identities)
        {
            foreach (var claim in identity.Claims.Where(claim =>
                claim.Type == ClaimTypes.Role || claim.Type == AuthorizationConstants.PermissionClaimType).ToArray())
                identity.RemoveClaim(claim);
        }

        var currentIdentity = (ClaimsIdentity)transformed.Identity!;
        currentIdentity.AddClaims(snapshot.Profile.RoleNames.Select(role => new Claim(ClaimTypes.Role, role)));
        if (!snapshot.Profile.RoleNames.Any(AuthorizationConstants.IsAdministratorRole))
        {
            currentIdentity.AddClaims(snapshot.Profile.Permissions.Select(permission =>
                new Claim(AuthorizationConstants.PermissionClaimType, permission.Code)));
        }
        ReplaceClaim(currentIdentity, "warehouse_no", snapshot.Profile.WarehouseNo);
        ReplaceClaim(currentIdentity, "warehouse_name", snapshot.Profile.WarehouseName);
        currentIdentity.AddClaim(new Claim(RefreshedClaim, "true"));
        return transformed;
    }

    private static void ReplaceClaim(ClaimsIdentity identity, string type, string? value)
    {
        foreach (var claim in identity.FindAll(type).ToArray()) identity.RemoveClaim(claim);
        if (!string.IsNullOrWhiteSpace(value)) identity.AddClaim(new Claim(type, value));
    }

    private sealed record ProfileSnapshot(SessionAccessProfile? Profile, Guid Revision);
}
