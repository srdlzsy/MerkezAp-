using System.Security.Claims;
using FurpaMerkezApi.Application.Security;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Authentication;
using FurpaMerkezApi.WebApi.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Security;

public sealed class SessionAccessProfileClaimsTransformationTests
{
    private static readonly Guid UserId = Guid.NewGuid();

    [Fact]
    public async Task Transform_RemovesStaleAdministratorAndScopeClaims_WithoutChangingOriginalToken()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var resolver = new Resolver { Profile = new SessionAccessProfile(["Magazaci"], [], "116", "Test") };
        var original = Principal();
        var result = await Transform(resolver, cache).TransformAsync(original);

        Assert.True(result.Identity!.IsAuthenticated);
        Assert.False(result.IsInRole("Administrator"));
        Assert.False(result.HasClaim(AuthorizationConstants.PermissionClaimType, "test.page.all-warehouses"));
        Assert.Equal("116", result.FindFirstValue("warehouse_no"));
        Assert.True(original.IsInRole("Administrator"));
    }

    [Fact]
    public async Task Transform_RemovesTokenWarehouse_WhenCurrentAssignmentIsEmpty()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var resolver = new Resolver { Profile = new SessionAccessProfile(["Magazaci"], []) };
        var original = Principal();
        ((ClaimsIdentity)original.Identity!).AddClaim(new Claim("warehouse_name", "Eski depo"));

        var result = await Transform(resolver, cache).TransformAsync(original);

        Assert.True(result.Identity!.IsAuthenticated);
        Assert.Null(result.FindFirst("warehouse_no"));
        Assert.Null(result.FindFirst("warehouse_name"));
        Assert.Equal("50", original.FindFirstValue("warehouse_no"));
    }

    [Fact]
    public async Task Transform_CachesProfiles_AndRefreshesImmediatelyAfterRoleOrUserInvalidation()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var resolver = new Resolver { Profile = new SessionAccessProfile(["Administrator"], []) };
        var transformation = Transform(resolver, cache);
        await transformation.TransformAsync(Principal());
        await transformation.TransformAsync(Principal());
        Assert.Equal(1, resolver.Calls);

        resolver.Profile = new SessionAccessProfile(["Magazaci"], []);
        SessionAccessProfileCacheKeys.InvalidateAll(cache);
        Assert.False((await transformation.TransformAsync(Principal())).IsInRole("Administrator"));
        Assert.Equal(2, resolver.Calls);

        resolver.Profile = null;
        SessionAccessProfileCacheKeys.InvalidateUser(cache, UserId);
        Assert.False((await transformation.TransformAsync(Principal())).Identity!.IsAuthenticated);
        Assert.Equal(3, resolver.Calls);
    }

    [Fact]
    public async Task Transform_PreservesExistingDirectEDespatchAdministratorOutagePath()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var resolver = new Resolver();
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/api/iade-islemleri/firma-iadeleri/F116/1/e-irsaliye";
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["EDespatchRuntime:SubmissionMode"] = "Direct" }).Build();
        var transformation = new SessionAccessProfileClaimsTransformation(resolver, cache,
            new HttpContextAccessor { HttpContext = context }, configuration);
        var principal = Principal();

        Assert.Same(principal, await transformation.TransformAsync(principal));
        Assert.Equal(0, resolver.Calls);
    }

    private static SessionAccessProfileClaimsTransformation Transform(Resolver resolver, IMemoryCache cache) => new(
        resolver, cache, new HttpContextAccessor(), new ConfigurationBuilder().Build());
    private static ClaimsPrincipal Principal() => new(new ClaimsIdentity([
        new Claim(ClaimTypes.NameIdentifier, UserId.ToString()), new Claim(ClaimTypes.Role, "Administrator"),
        new Claim("client_type", "web"), new Claim("warehouse_no", "50"),
        new Claim(AuthorizationConstants.PermissionClaimType, "test.page.all-warehouses")], "Bearer"));

    private sealed class Resolver : ISessionAccessProfileResolver
    {
        public SessionAccessProfile? Profile { get; set; }
        public int Calls { get; private set; }
        public Task<SessionAccessProfile?> ResolveCurrentAsync(Guid userId, string clientType, CancellationToken token)
        {
            Calls++;
            return Task.FromResult(Profile);
        }
        public Task<SessionAccessProfile> ResolveAsync(AppUser user, string clientType, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyCollection<string>> ResolvePermissionCodesAsync(Guid userId, string clientType, CancellationToken token) => throw new NotSupportedException();
    }
}
