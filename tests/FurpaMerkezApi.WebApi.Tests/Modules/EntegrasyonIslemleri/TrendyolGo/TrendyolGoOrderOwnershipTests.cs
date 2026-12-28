using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Application.Security;
using FurpaMerkezApi.WebApi.Controllers.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.WebApi.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Modules.EntegrasyonIslemleri.TrendyolGo;

public sealed class TrendyolGoOrderOwnershipTests
{
    [Fact]
    public async Task OwnPackage_IsVerifiedBeforeInvoiceAmountIsRead()
    {
        var (controller, proxy) = Create("""{"content":[{"id":"package-1","orderId":"order-1","storeId":100}]}""");

        var response = await controller.GetInvoiceAmountRange("order-1", 100, CancellationToken.None, "package-1");

        Assert.IsType<OkObjectResult>(response.Result);
        Assert.Equal(new[] { "package-1" }, proxy.PackageIds);
        Assert.Equal("order-1", proxy.InvoiceOrderId);
    }

    [Theory]
    [InlineData("""{"content":[{"orderId":"order-1","storeId":101}]}""")]
    [InlineData("""{"content":[{"orderId":"another-order","storeId":100}]}""")]
    [InlineData("""{"content":[]}""")]
    [InlineData("""{"content":[{"storeId":100}]}""")]
    [InlineData("""{"content":[{"orderId":"order-1"}]}""")]
    public async Task ForeignOrUnverifiableOrder_IsRejectedBeforeReadingItsAmount(string package)
    {
        var (controller, proxy) = Create(package);

        await Assert.ThrowsAsync<ForbiddenAccessException>(() =>
            controller.GetInvoiceAmountRange("order-1", 100, CancellationToken.None, "package-1"));

        Assert.Null(proxy.InvoiceOrderId);
    }

    [Fact]
    public async Task ForeignStoreQuery_IsRejectedWithoutUpstreamPackageLookup()
    {
        var (controller, proxy) = Create("{}");
        await Assert.ThrowsAsync<ForbiddenAccessException>(() =>
            controller.GetInvoiceAmountRange("order-1", 101, CancellationToken.None, "package-1"));
        Assert.Null(proxy.PackageIds);
        Assert.Null(proxy.InvoiceOrderId);
    }

    [Fact]
    public async Task LegacyRequest_CanUseItsIdentifierOnlyWhenPackageProvesOwnership()
    {
        var (controller, proxy) = Create("""[{"orderId":"order-1","storeId":100}]""");
        await controller.GetInvoiceAmountRange("order-1", null, CancellationToken.None);
        Assert.Equal(new[] { "order-1" }, proxy.PackageIds);
        Assert.Equal("order-1", proxy.InvoiceOrderId);
    }

    [Fact]
    public async Task AllWarehousePermission_PreservesTheExistingDirectLookup()
    {
        var (controller, proxy) = Create("{}", allWarehouses: true);
        await controller.GetInvoiceAmountRange("order-1", null, CancellationToken.None);
        Assert.Null(proxy.PackageIds);
        Assert.Equal("order-1", proxy.InvoiceOrderId);
    }

    [Fact]
    public async Task InvoiceLink_UsesVerifiedPackageWithoutCallerStore()
    {
        var (controller, proxy) = Create("""{"content":[{"id":"900","storeId":100}]}""");
        await controller.SendInvoiceLink(JsonSerializer.SerializeToElement(new { shipmentPackageId = 900, invoiceLink = "https://example.org" }), default);
        Assert.Equal("900", Assert.Single(proxy.PackageIds!));
        Assert.True(proxy.LinkSent);
    }

    [Theory]
    [InlineData("""[{"id":900,"storeId":101}]""")]
    [InlineData("""[{"id":901,"storeId":100}]""")]
    [InlineData("""{"content":[]}""")]
    public async Task InvoiceLink_CallerStoreCannotOverridePackageOwnership(string result)
    {
        var (controller, proxy) = Create(result);
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => controller.SendInvoiceLink(
            JsonSerializer.SerializeToElement(new { shipmentPackageId = 900, invoiceLink = "https://example.org", storeId = 100 }), default));
        Assert.False(proxy.LinkSent);
    }

    private static (TrendyolGoController Controller, IntegrationProxy Proxy) Create(string package, bool allWarehouses = false)
    {
        var service = DispatchProxy.Create<ITrendyolGoIntegrationService, IntegrationProxy>();
        var proxy = (IntegrationProxy)(object)service;
        proxy.Package = JsonDocument.Parse(package).RootElement.Clone();
        var claims = new List<Claim> { new("warehouse_no", "116") };
        if (allWarehouses)
            claims.Add(new Claim(AuthorizationConstants.PermissionClaimType, "entegrasyon-islemleri.trendyol-go.all-warehouses"));
        var controller = new TrendyolGoController(service, null!, null!, null!, null!)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")) }
            }
        };
        return (controller, proxy);
    }

    public class IntegrationProxy : DispatchProxy
    {
        public JsonElement Package { get; set; }
        public bool LinkSent { get; private set; }
        public string[]? PackageIds { get; private set; }
        public string? InvoiceOrderId { get; private set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case nameof(ITrendyolGoIntegrationService.SendInvoiceLinkAsync):
                    LinkSent = true;
                    return Task.FromResult<JsonElement?>(null);
                case nameof(ITrendyolGoIntegrationService.ListStoresAsync):
                    return Task.FromResult<IReadOnlyCollection<TrendyolGoStoreMappingDto>>(
                        [new(100, 116, "Own"), new(101, 117, "Other")]);
                case nameof(ITrendyolGoIntegrationService.GetOrdersByPackageIdsAsync):
                    PackageIds = ((IReadOnlyCollection<string>)args![0]!).ToArray();
                    return Task.FromResult(Package);
                case nameof(ITrendyolGoIntegrationService.GetInvoiceAmountRangeAsync):
                    InvoiceOrderId = (string)args![0]!;
                    return Task.FromResult(JsonDocument.Parse("""{"min":1,"max":10}""").RootElement.Clone());
                default:
                    throw new NotSupportedException(targetMethod?.Name);
            }
        }
    }
}
