using FurpaMerkezApi.Application.Modules.SevkIslemleri.DepolarArasiSevkler.Create;
using FurpaMerkezApi.Infrastructure.Modules.SevkIslemleri.DepolarArasiSevkler.Create;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.SevkIslemleri.DepolarArasiSevkler;

public sealed class GreenGrocerShipmentLineNormalizerTests
{
    [Fact]
    public async Task DetachWarehouseOrderLinksAsync_RemovesLinkedOrderGuidForGreenGrocerSourceAndStock()
    {
        await using var dbContext = CreateDbContext();
        dbContext.STOKLARs.Add(CreateStock("001082", "10"));
        await dbContext.SaveChangesAsync();
        var linkedGuid = Guid.Parse("44d8b818-0c9f-4a2d-9a38-e7f09df89ea9");
        var request = CreateRequest(
            sourceWarehouseNo: 56,
            new CreateInterWarehouseShipmentLineRequest("001082", 39.49d, linkedGuid));

        var lines = await GreenGrocerShipmentLineNormalizer.DetachWarehouseOrderLinksAsync(
            dbContext,
            request,
            request.Lines.ToArray(),
            workflowEnabled: true,
            orderLinkingEnabled: false,
            CancellationToken.None);

        Assert.Null(lines.Single().WarehouseOrderLineGuid);
    }

    [Fact]
    public async Task DetachWarehouseOrderLinksAsync_UsesConfiguredGreenGrocerSourceWarehouse()
    {
        await using var dbContext = CreateDbContext();
        dbContext.STOKLARs.Add(CreateStock("001082", "10"));
        await dbContext.SaveChangesAsync();
        var linkedGuid = Guid.Parse("533812a5-38aa-4115-88ce-5a45c1895580");
        var request = CreateRequest(
            sourceWarehouseNo: 60,
            new CreateInterWarehouseShipmentLineRequest("001082", 39.49d, linkedGuid));

        var lines = await GreenGrocerShipmentLineNormalizer.DetachWarehouseOrderLinksAsync(
            dbContext,
            request,
            request.Lines.ToArray(),
            workflowEnabled: true,
            orderLinkingEnabled: false,
            CancellationToken.None,
            greenGrocerSourceWarehouseNo: 60);

        Assert.Null(lines.Single().WarehouseOrderLineGuid);
    }

    [Fact]
    public async Task DetachWarehouseOrderLinksAsync_RemovesLinkedOrderGuidForGreenGrocerSarfStock()
    {
        await using var dbContext = CreateDbContext();
        dbContext.STOKLARs.Add(CreateStock("006594", "23"));
        await dbContext.SaveChangesAsync();
        var linkedGuid = Guid.Parse("88e0398b-41ff-4b71-b5c3-03f61c712a42");
        var request = CreateRequest(
            sourceWarehouseNo: 56,
            new CreateInterWarehouseShipmentLineRequest("006594", 1d, linkedGuid));

        var lines = await GreenGrocerShipmentLineNormalizer.DetachWarehouseOrderLinksAsync(
            dbContext,
            request,
            request.Lines.ToArray(),
            workflowEnabled: true,
            orderLinkingEnabled: false,
            CancellationToken.None);

        Assert.Null(lines.Single().WarehouseOrderLineGuid);
    }

    [Fact]
    public async Task DetachWarehouseOrderLinksAsync_KeepsLinkedOrderGuidWhenOrderLinkingIsEnabled()
    {
        await using var dbContext = CreateDbContext();
        dbContext.STOKLARs.Add(CreateStock("001082", "10"));
        await dbContext.SaveChangesAsync();
        var linkedGuid = Guid.Parse("c494d331-1a8d-4d6b-bf26-635a76189d75");
        var request = CreateRequest(
            sourceWarehouseNo: 56,
            new CreateInterWarehouseShipmentLineRequest("001082", 39.49d, linkedGuid));

        var lines = await GreenGrocerShipmentLineNormalizer.DetachWarehouseOrderLinksAsync(
            dbContext,
            request,
            request.Lines.ToArray(),
            workflowEnabled: true,
            orderLinkingEnabled: true,
            CancellationToken.None);

        Assert.Equal(linkedGuid, lines.Single().WarehouseOrderLineGuid);
    }

    [Fact]
    public async Task DetachWarehouseOrderLinksAsync_KeepsLinkedOrderGuidForNonGreenGrocerStock()
    {
        await using var dbContext = CreateDbContext();
        dbContext.STOKLARs.Add(CreateStock("015550", "20"));
        await dbContext.SaveChangesAsync();
        var linkedGuid = Guid.Parse("4ba57c6d-7e6a-4e85-8d45-52287052016b");
        var request = CreateRequest(
            sourceWarehouseNo: 56,
            new CreateInterWarehouseShipmentLineRequest("015550", 10d, linkedGuid));

        var lines = await GreenGrocerShipmentLineNormalizer.DetachWarehouseOrderLinksAsync(
            dbContext,
            request,
            request.Lines.ToArray(),
            workflowEnabled: true,
            orderLinkingEnabled: false,
            CancellationToken.None);

        Assert.Equal(linkedGuid, lines.Single().WarehouseOrderLineGuid);
    }

    [Fact]
    public async Task DetachWarehouseOrderLinksAsync_KeepsLinkedOrderGuidForPieceBasedGreenGrocerStock()
    {
        await using var dbContext = CreateDbContext();
        dbContext.STOKLARs.Add(CreateStock("016167", "12", "ADET"));
        await dbContext.SaveChangesAsync();
        var linkedGuid = Guid.Parse("5f472cdd-28f3-4f5c-b9f8-d4db62ecbd59");
        var request = CreateRequest(
            sourceWarehouseNo: 56,
            new CreateInterWarehouseShipmentLineRequest("016167", 3d, linkedGuid));

        var lines = await GreenGrocerShipmentLineNormalizer.DetachWarehouseOrderLinksAsync(
            dbContext,
            request,
            request.Lines.ToArray(),
            workflowEnabled: true,
            orderLinkingEnabled: false,
            CancellationToken.None);

        Assert.Equal(linkedGuid, lines.Single().WarehouseOrderLineGuid);
    }

    [Fact]
    public async Task DetachWarehouseOrderLinksAsync_KeepsLinkedOrderGuidForNonGreenGrocerSource()
    {
        await using var dbContext = CreateDbContext();
        dbContext.STOKLARs.Add(CreateStock("001082", "10"));
        await dbContext.SaveChangesAsync();
        var linkedGuid = Guid.Parse("8a86e5b7-c49c-46cf-a37e-0e27fc5dc82e");
        var request = CreateRequest(
            sourceWarehouseNo: 50,
            new CreateInterWarehouseShipmentLineRequest("001082", 39.49d, linkedGuid));

        var lines = await GreenGrocerShipmentLineNormalizer.DetachWarehouseOrderLinksAsync(
            dbContext,
            request,
            request.Lines.ToArray(),
            workflowEnabled: true,
            orderLinkingEnabled: false,
            CancellationToken.None);

        Assert.Equal(linkedGuid, lines.Single().WarehouseOrderLineGuid);
    }

    [Fact]
    public async Task DetachWarehouseOrderLinksAsync_KeepsNormalLinkWhenWorkflowIsDisabled()
    {
        await using var dbContext = CreateDbContext();
        dbContext.STOKLARs.Add(CreateStock("001082", "10"));
        await dbContext.SaveChangesAsync();
        var linkedGuid = Guid.Parse("b6be316c-131f-435d-b166-ae0a6437c8d0");
        var request = CreateRequest(
            sourceWarehouseNo: 56,
            new CreateInterWarehouseShipmentLineRequest("001082", 39.49d, linkedGuid));

        var lines = await GreenGrocerShipmentLineNormalizer.DetachWarehouseOrderLinksAsync(
            dbContext,
            request,
            request.Lines.ToArray(),
            workflowEnabled: false,
            orderLinkingEnabled: false,
            CancellationToken.None);

        Assert.Equal(linkedGuid, lines.Single().WarehouseOrderLineGuid);
    }

    [Fact]
    public async Task DetachWarehouseOrderLinksAsync_DoesNotTrustHistoricalReferenceWhenWorkflowIsDisabled()
    {
        await using var dbContext = CreateDbContext();
        dbContext.STOKLARs.Add(CreateStock("001082", "10"));
        await dbContext.SaveChangesAsync();
        var linkedGuid = Guid.Parse("9148958a-055c-45ca-85da-e9d80dbc3410");
        var request = CreateRequest(
            sourceWarehouseNo: 56,
            new CreateInterWarehouseShipmentLineRequest(
                "001082",
                39.49d,
                linkedGuid,
                GreenGrocerReferenceOrderLineGuid: linkedGuid));

        var lines = await GreenGrocerShipmentLineNormalizer.DetachWarehouseOrderLinksAsync(
            dbContext,
            request,
            request.Lines.ToArray(),
            workflowEnabled: false,
            orderLinkingEnabled: false,
            CancellationToken.None);

        Assert.Equal(linkedGuid, lines.Single().WarehouseOrderLineGuid);
        Assert.Equal(linkedGuid, lines.Single().GreenGrocerReferenceOrderLineGuid);
    }

    private static MikroWriteDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<MikroWriteDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        return new MikroWriteDbContext(options);
    }

    private static STOKLAR CreateStock(string stockCode, string modelCode, string unitName = "KG") =>
        new()
        {
            sto_Guid = Guid.NewGuid(),
            sto_kod = stockCode,
            sto_isim = stockCode,
            sto_model_kodu = modelCode,
            sto_birim1_ad = unitName,
            sto_create_date = DateTime.Now
        };

    private static CreateInterWarehouseShipmentRequest CreateRequest(
        int sourceWarehouseNo,
        CreateInterWarehouseShipmentLineRequest line) =>
        new(
            sourceWarehouseNo,
            118,
            60,
            new DateTime(2026, 7, 30),
            new DateTime(2026, 7, 30),
            null,
            null,
            [line]);
}
