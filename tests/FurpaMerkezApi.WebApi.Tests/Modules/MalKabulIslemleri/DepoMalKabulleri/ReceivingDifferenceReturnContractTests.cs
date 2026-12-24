using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using FurpaMerkezApi.Application.Modules.MalKabulIslemleri.MalKabuller.Accept;
using FurpaMerkezApi.WebApi.Controllers.Modules.MalKabulIslemleri.DepoMalKabulleri;
using FurpaMerkezApi.WebApi.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Modules.MalKabulIslemleri.DepoMalKabulleri;

public sealed class ReceivingDifferenceReturnContractTests
{
    [Fact]
    public void ExistingClients_DoNotOptIntoAutomaticReturn()
    {
        var request = JsonSerializer.Deserialize<AcceptWarehouseReceivingHttpRequest>(
            """{"allowDiscrepancy":true,"lines":[{"movementGuid":"8d4a5a77-1b3f-4f2a-93a1-b90a1b7d3c11","receivedQuantity":8}]}""",
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.False(request.CreateDifferenceReturn);
        Assert.Equal(8, Assert.Single(request.Lines).ReceivedQuantity);
    }

    [Fact]
    public void Recovery_RequiresAcceptancePermissionNotReadOnlyPermission()
    {
        var method = typeof(DepoMalKabulleriController).GetMethod(nameof(DepoMalKabulleriController.RetryDifferenceReturn))!;
        Assert.Equal("mal-kabul-islemleri.depo-mal-kabulleri.update", Assert.Single(method.GetCustomAttributes<AuthorizeAttribute>()).Policy);
        Assert.Equal("{documentSerie}/{documentOrderNo:int}/fark-iadesi/yeniden-dene", Assert.Single(method.GetCustomAttributes<HttpPostAttribute>()).Template);
    }

    [Fact]
    public async Task Recovery_UsesReceivingTargetScopeAndPassesPendingResultUnchanged()
    {
        var retry = new RetryStub();
        var controller = Create(retry);
        var result = await controller.RetryDifferenceReturn("F50", 123, null, default);
        Assert.Equal((120, "F50", 123), Assert.Single(retry.Calls));
        var response = Assert.IsType<AcceptWarehouseReceivingResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal("return-pending", response.DifferenceResolutionStatus);
        Assert.Equal("pending", response.DifferenceReturn!.Status);
    }

    [Theory]
    [InlineData(50)]
    [InlineData(121)]
    public async Task Recovery_RejectsOtherWarehousesBeforeReadingStoredRequest(int warehouseNo)
    {
        var retry = new RetryStub();
        var controller = Create(retry);
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => controller.RetryDifferenceReturn("F50", 123, warehouseNo, default));
        Assert.Empty(retry.Calls);
    }

    private static DepoMalKabulleriController Create(RetryStub retry) => new(null!, null!, null!, null!, null!, null!, retry) {
        ControllerContext = new() { HttpContext = new DefaultHttpContext {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("warehouse_no", "120")], "Test"))
        } }
    };

    private sealed class RetryStub : IRetryWarehouseReceivingDifferenceReturnUseCase
    {
        public List<(int, string, int)> Calls { get; } = [];
        public Task<AcceptWarehouseReceivingResponse> ExecuteAsync(int warehouseNo, string documentSerie, int documentOrderNo, CancellationToken cancellationToken)
        {
            Calls.Add((warehouseNo, documentSerie, documentOrderNo));
            return Task.FromResult(new AcceptWarehouseReceivingResponse(documentSerie, documentOrderNo, warehouseNo, 50, 60,
                1, false, 1, 10, 8, 2, 0, true, "return-pending", "test", [], new("pending", Message: "Tekrar deneyin.")));
        }
    }
}
