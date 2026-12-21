using System.Security.Claims;
using System.Text.Json;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.Hks;
using FurpaMerkezApi.Application.Security;
using FurpaMerkezApi.WebApi.Controllers.Modules.EntegrasyonIslemleri.Hks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Modules.EntegrasyonIslemleri.Hks;

public sealed class HksControllerTests
{
    [Fact]
    public void GetOperations_OnlyReturnsOperationsWithMatchingPermission()
    {
        var service = new FakeHksService();
        var controller = CreateController(service, "entegrasyon-islemleri.hks.references-view");

        var result = Assert.IsType<OkObjectResult>(controller.GetOperations().Result);
        var operations = Assert.IsType<HksOperationDto[]>(result.Value);
        Assert.Single(operations);
        Assert.Equal("GenelServisUlkeler", operations[0].Code);
    }

    [Fact]
    public async Task Execute_RejectsWriteWhenUserOnlyHasReadPermission()
    {
        var service = new FakeHksService();
        var controller = CreateController(service, "entegrasyon-islemleri.hks.references-view");
        using var request = JsonDocument.Parse("[]");

        var result = await controller.Execute("BildirimServisBildirimKaydet", request.RootElement, CancellationToken.None);

        Assert.IsType<ForbidResult>(result);
        Assert.False(service.Executed);
    }

    private static HksController CreateController(FakeHksService service, string permission)
    {
        var context = new DefaultHttpContext();
        context.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(AuthorizationConstants.PermissionClaimType, permission)], "test"));
        return new HksController(service)
        {
            ControllerContext = new ControllerContext { HttpContext = context }
        };
    }

    private sealed class FakeHksService : IHksService
    {
        public bool Executed { get; private set; }

        public IReadOnlyCollection<HksOperationDto> GetOperations() =>
        [
            new("GenelServisUlkeler", "genel", "GenelServisUlkeler",
                "entegrasyon-islemleri.hks.references-view", false, true,
                JsonSerializer.SerializeToElement(new { })),
            new("BildirimServisBildirimKaydet", "bildirim", "BildirimServisBildirimKaydet",
                "entegrasyon-islemleri.hks.notifications-create", true, false,
                JsonSerializer.SerializeToElement(Array.Empty<object>()))
        ];

        public Task<JsonElement> ExecuteAsync(string operationCode, JsonElement request, CancellationToken cancellationToken)
        {
            Executed = true;
            return Task.FromResult(JsonSerializer.SerializeToElement(new { }));
        }
    }
}
