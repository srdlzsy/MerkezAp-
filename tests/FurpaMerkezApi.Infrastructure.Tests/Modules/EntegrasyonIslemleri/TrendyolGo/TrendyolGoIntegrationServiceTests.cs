using System.Net;
using FurpaMerkezApi.Domain.Entities;
using Microsoft.Extensions.Caching.Memory;
using System.Text;
using System.Text.Json;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.EntegrasyonIslemleri.TrendyolGo;

public sealed class TrendyolGoIntegrationServiceTests
{
    [Fact]
    public async Task GetProductBatchResult_AppendsReportingAndPreservesEveryUpstreamField()
    {
        const string raw = """
            {"status":"COMPLETED","itemCount":3,"failedItemCount":1,"custom":{"value":42},
             "items":[{"status":"SUCCESS","barcode":"A"},
                      {"status":"FAILED","failureReasons":[{"message":"Product not found","code":"original-code"}]},
                      {"status":"PENDING"}]}
            """;
        var handler = new CapturingHandler(raw);
        var service = CreateService(handler);

        var response = await service.GetProductBatchResultAsync("batch-1", CancellationToken.None);

        using var original = JsonDocument.Parse(raw);
        foreach (var property in original.RootElement.EnumerateObject())
        {
            Assert.Equal(JsonSerializer.Serialize(property.Value), JsonSerializer.Serialize(response.GetProperty(property.Name)));
        }
        Assert.Equal(HttpMethod.Get, handler.Request!.Method);
        Assert.EndsWith("/products/batch-requests/batch-1", handler.Request.PathAndQuery);
        var report = response.GetProperty("reporting");
        Assert.Equal(1, report.GetProperty("succeededItemCount").GetInt32());
        Assert.Equal(1, report.GetProperty("failedItemCount").GetInt32());
        Assert.Equal(1, report.GetProperty("pendingItemCount").GetInt32());
        var group = Assert.Single(report.GetProperty("groups").EnumerateArray());
        Assert.Equal("CATALOG_PRODUCT_NOT_FOUND", group.GetProperty("code").GetString());
        Assert.Equal("Product not found", group.GetProperty("rawMessage").GetString());
        Assert.True(group.GetProperty("countIsExact").GetBoolean());
        Assert.False(response.GetProperty("items")[0].TryGetProperty("reporting", out _));
    }

    [Fact]
    public async Task ListOrders_UsesSupplierStoreFiltersAndBasicToken()
    {
        var handler = new CapturingHandler("{\"content\":[]}");
        var service = CreateService(handler);

        var response = await service.ListOrdersAsync(
            new TrendyolGoOrderListRequest(
                402535,
                1_700_000_000_000,
                1_700_000_100_000,
                2,
                100,
                ["Created", "Picking"],
                "DESC"),
            CancellationToken.None);

        Assert.Equal(JsonValueKind.Object, response.ValueKind);
        Assert.NotNull(handler.Request);
        Assert.Equal("Basic", handler.Request.AuthorizationScheme);
        Assert.Equal("test-token", handler.Request.AuthorizationParameter);
        Assert.Equal("FurpaMerkezApi.Tests", handler.Request.AgentName);
        Assert.Equal("tests@furpa.local", handler.Request.ExecutorUser);
        Assert.Equal(
            "/integrator/order/grocery/suppliers/475658/packages?storeId=402535&page=2&size=100&sortDirection=DESC&startDate=1700000000000&endDate=1700000100000&status=Created&status=Picking",
            handler.Request.PathAndQuery);
    }

    [Fact]
    public async Task ListOrders_OmitsStoreIdWhenQueryingAllStores()
    {
        var handler = new CapturingHandler("{\"content\":[]}");
        var service = CreateService(handler);

        var response = await service.ListOrdersAsync(
            new TrendyolGoOrderListRequest(
                null,
                1_700_000_000_000,
                1_700_000_100_000,
                0,
                50,
                ["Created"],
                "DESC"),
            CancellationToken.None);

        Assert.Equal(JsonValueKind.Object, response.ValueKind);
        Assert.NotNull(handler.Request);
        Assert.Equal(
            "/integrator/order/grocery/suppliers/475658/packages?page=0&size=50&sortDirection=DESC&startDate=1700000000000&endDate=1700000100000&status=Created",
            handler.Request.PathAndQuery);

        await Assert.ThrowsAsync<ArgumentException>(() => service.ListOrdersAsync(
            new TrendyolGoOrderListRequest(0, null, null, 0, 50, [], "DESC"),
            CancellationToken.None));
    }

    [Fact]
    public async Task MarkOrderInvoiced_SendsCamelCasePayload()
    {
        var handler = new CapturingHandler(string.Empty, HttpStatusCode.NoContent);
        var service = CreateService(handler);

        var response = await service.MarkOrderInvoicedAsync(
            "package-1",
            new TrendyolGoInvoiceRequest(1250.50m, 3, null, 113.68m),
            CancellationToken.None);

        Assert.Null(response);
        Assert.NotNull(handler.Request);
        Assert.Equal(HttpMethod.Put, handler.Request.Method);
        Assert.Equal(
            "/integrator/order/grocery/suppliers/475658/packages/package-1/invoiced",
            handler.Request.PathAndQuery);

        using var payload = JsonDocument.Parse(handler.Request.Body!);
        Assert.Equal(1250.50m, payload.RootElement.GetProperty("invoiceAmount").GetDecimal());
        Assert.Equal(3, payload.RootElement.GetProperty("bagCount").GetInt32());
        Assert.Equal(113.68m, payload.RootElement.GetProperty("invoiceTaxAmount").GetDecimal());
        Assert.False(payload.RootElement.TryGetProperty("receiptLink", out _));
    }

    [Fact]
    public async Task ListStores_ReturnsConfiguredWarehouseMappings()
    {
        var service = CreateService(new CapturingHandler("{}"));

        var stores = await service.ListStoresAsync(CancellationToken.None);

        var store = Assert.Single(stores);
        Assert.Equal(402535, store.StoreId);
        Assert.Equal(110, store.WarehouseNo);
        Assert.Equal("Kestel 1", store.StoreName);
    }

    [Fact]
    public async Task UpdatePriceAndInventory_SendsStoreScopedPayload()
    {
        var handler = new CapturingHandler("{\"batchRequestId\":\"batch-1\"}");
        var service = CreateService(handler);
        using var payload = JsonDocument.Parse("""
        {
          "items": [
            {
              "barcode": "8690000000000",
              "sellingPrice": 99.90,
              "quantity": 25,
              "storeId": 402535
            }
          ]
        }
        """);

        var response = await service.UpdatePriceAndInventoryAsync(
            payload.RootElement,
            CancellationToken.None);

        Assert.NotNull(handler.Request);
        Assert.Equal(HttpMethod.Post, handler.Request.Method);
        Assert.Equal(
            "/integrator/product/grocery/suppliers/475658/products/price-and-inventory",
            handler.Request.PathAndQuery);
        Assert.Equal("batch-1", response!.Value.GetProperty("batchRequestId").GetString());

        using var sent = JsonDocument.Parse(handler.Request.Body!);
        Assert.Equal(402535, sent.RootElement.GetProperty("items")[0].GetProperty("storeId").GetInt64());
    }

    [Fact]
    public async Task UpdatePriceAndInventory_RejectsUnmappedStore()
    {
        var service = CreateService(new CapturingHandler("{}"));
        using var payload = JsonDocument.Parse("""
        {
          "items": [
            {
              "barcode": "8690000000000",
              "quantity": 25,
              "storeId": 999999
            }
          ]
        }
        """);

        var exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.UpdatePriceAndInventoryAsync(payload.RootElement, CancellationToken.None));

        Assert.Contains("not configured", exception.Message);
    }

    [Fact]
    public async Task TrackedBatch_OnlyUsesFinalSummaryForMissingLiveDetail()
    {
        await using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var now = DateTime.UtcNow;
        var batch = new TrendyolGoBatchFollowUpTask(Guid.NewGuid(), TrendyolGoBatchFollowUpKind.PriceStock,
            "expired", 402535, 110, "{}", now);
        db.TrendyolGoBatchFollowUpTasks.Add(batch);
        await db.SaveChangesAsync();
        var handler = new CapturingHandler("{}", HttpStatusCode.NotFound);
        var service = CreateService(handler, db, cache);
        var token = CancellationToken.None;
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.GetTrackedProductBatchResultAsync("expired", token));
        batch.MarkPartiallySucceeded("Basarili=951, Hatali=3. Bekleyen=0.", "Kısmi hata", now);
        await db.SaveChangesAsync();
        var response = await service.GetTrackedProductBatchResultAsync("expired", token);
        Assert.False(response.GetProperty("detailAvailable").GetBoolean());
        Assert.Equal(954, response.GetProperty("itemCount").GetInt32());
        Assert.Equal(3, response.GetProperty("failedItemCount").GetInt32());
        Assert.Equal("stored_summary", response.GetProperty("reporting").GetProperty("source").GetString());
        await service.GetTrackedProductBatchResultAsync("expired", token);
        Assert.Equal(2, handler.Calls);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.GetTrackedProductBatchResultAsync("other", token));
        await Assert.ThrowsAsync<HttpRequestException>(() => service.GetProductBatchResultAsync("expired", token));
        Assert.Equal(4, handler.Calls);
        var broken = CreateService(new CapturingHandler("{}", HttpStatusCode.BadGateway), db);
        await Assert.ThrowsAsync<HttpRequestException>(() => broken.GetTrackedProductBatchResultAsync("expired", token));
        var live = CreateService(new CapturingHandler("""{"status":"PROCESSING"}"""), db);
        var result = await live.GetTrackedProductBatchResultAsync("expired", token);
        Assert.Equal("PROCESSING", result.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Catalog_checks_share_stock_code_reads_only_inside_the_same_store_and_scope()
    {
        var handler = new CapturingHandler("""{"totalPages":1,"totalElements":1,"content":[{"barcode":"B1","stockCode":"S1"}]}""");
        var service = CreateService(handler);
        var checks = new TrendyolGoProductChecks(service);
        Assert.Single(await checks.LookupAsync(1, ["S1", "S1"], false, default));
        Assert.Single(await checks.LookupAsync(1, ["S1"], false, default));
        Assert.Equal(1, handler.Calls);
        await checks.LookupAsync(2, ["S1"], false, default);
        await checks.LookupAsync(1, ["S1"], true, default);
        await new TrendyolGoProductChecks(service).LookupAsync(1, ["S1"], false, default);
        checks.RememberCatalog(1, []);
        Assert.NotNull(checks.VerifiedCatalog(1));
        Assert.Null(checks.VerifiedCatalog(2));
        Assert.Null(new TrendyolGoProductChecks(service).VerifiedCatalog(1));
        Assert.Equal(4, handler.Calls);
    }

    private static TrendyolGoIntegrationService CreateService(CapturingHandler handler,
        AuthDbContext? history = null, IMemoryCache? cache = null)
    {
        var options = new StaticOptionsMonitor<TrendyolGoOptions>(new TrendyolGoOptions
        {
            Enabled = true,
            Environment = "Test",
            BaseUrl = "https://api.tgoapis.com",
            SupplierId = 475658,
            AuthorizationToken = "test-token",
            AgentName = "FurpaMerkezApi.Tests",
            ExecutorUser = "tests@furpa.local",
            Stores =
            [
                new TrendyolGoStoreMappingOptions
                {
                    StoreId = 402535,
                    WarehouseNo = 110,
                    StoreName = "Kestel 1"
                }
            ]
        });
        var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://api.tgoapis.com")
        };

        return new TrendyolGoIntegrationService(
            new TrendyolGoApiClient(httpClient, options),
            options,
            new TrendyolGoRuntimeSettingsProvider(
                new AuthDbContext(
                    new DbContextOptionsBuilder<AuthDbContext>()
                        .UseInMemoryDatabase($"trendyol-go-integration-{Guid.NewGuid():N}")
                        .Options),
                options), history, cache);
    }

    private sealed class CapturingHandler(
        string responseBody,
        HttpStatusCode responseStatusCode = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public CapturedRequest? Request { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            Request = new CapturedRequest(
                request.Method,
                request.RequestUri!.PathAndQuery,
                request.Headers.Authorization?.Scheme,
                request.Headers.Authorization?.Parameter,
                request.Headers.TryGetValues("x-agentname", out var agentNames) ? agentNames.Single() : null,
                request.Headers.TryGetValues("x-executor-user", out var users) ? users.Single() : null,
                request.Content is null
                    ? null
                    : await request.Content.ReadAsStringAsync(cancellationToken));

            return new HttpResponseMessage(responseStatusCode)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed record CapturedRequest(
        HttpMethod Method,
        string PathAndQuery,
        string? AuthorizationScheme,
        string? AuthorizationParameter,
        string? AgentName,
        string? ExecutorUser,
        string? Body);

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
