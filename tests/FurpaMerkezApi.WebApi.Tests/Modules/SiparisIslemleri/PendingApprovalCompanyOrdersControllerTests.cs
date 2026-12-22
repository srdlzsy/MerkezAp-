using System.Security.Claims;
using FurpaMerkezApi.Application.Security;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.VerilenFirmaSiparisleri.Approval;
using FurpaMerkezApi.WebApi.Controllers.Modules.SiparisIslemleri.VerilenFirmaSiparisleri;
using FurpaMerkezApi.WebApi.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Modules.SiparisIslemleri;

public sealed class PendingApprovalCompanyOrdersControllerTests
{
    [Theory]
    [InlineData(nameof(VerilenFirmaSiparisleriController.PendingApproval))]
    [InlineData(nameof(VerilenFirmaSiparisleriController.Approve))]
    public void ApprovalEndpoints_RequireUpdatePermission(string methodName)
    {
        var method = typeof(VerilenFirmaSiparisleriController).GetMethod(methodName)!;
        var policy = Assert.Single(method.GetCustomAttributes(typeof(AuthorizeAttribute), false).Cast<AuthorizeAttribute>());
        Assert.Equal("siparis-islemleri.verilen-firma-siparisleri.update", policy.Policy);
    }

    [Fact]
    public async Task PendingApproval_DefaultsToSessionWarehouse()
    {
        var service = new RecordingList();
        await CreateController(service).PendingApproval(new() { Take = 500 }, CancellationToken.None);
        Assert.Equal(116, service.Request!.WarehouseNo);
        Assert.Equal(500, service.Request.Take);
    }

    [Fact]
    public async Task PendingApproval_RejectsOtherWarehouse()
    {
        var service = new RecordingList();
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => CreateController(service)
            .PendingApproval(new() { WarehouseNo = 117 }, CancellationToken.None));
        Assert.Null(service.Request);
    }

    [Fact]
    public async Task PendingApproval_AllWarehousePermissionPreservesScope()
    {
        var service = new RecordingList();
        await CreateController(service, "siparis-islemleri.verilen-firma-siparisleri.all-warehouses")
            .PendingApproval(new() { WarehouseNo = 117 }, CancellationToken.None);
        Assert.Equal(117, service.Request!.WarehouseNo);
    }

    private static VerilenFirmaSiparisleriController CreateController(RecordingList service, params string[] permissions)
    {
        var claims = new List<Claim> { new("warehouse_no", "116") };
        claims.AddRange(permissions.Select(code => new Claim(AuthorizationConstants.PermissionClaimType, code)));
        return new(null!, null!, null!, null!, null!, service, null!)
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"))
            } }
        };
    }

    private sealed class RecordingList : IListPendingApprovalCompanyOrdersUseCase
    {
        public PendingApprovalCompanyOrdersRequest? Request { get; private set; }
        public Task<IReadOnlyCollection<PendingApprovalCompanyOrderItemDto>> ExecuteAsync(
            PendingApprovalCompanyOrdersRequest request, CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult<IReadOnlyCollection<PendingApprovalCompanyOrderItemDto>>([]);
        }
    }
}
