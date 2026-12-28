using FurpaMerkezApi.Application.Modules.StokIslemleri.Common;
using FurpaMerkezApi.Application.Modules.StokIslemleri.Virmanlar;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.Common;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.StokIslemleri.Common;

public sealed class StockMovementMikroApiPayloadFactoryTests
{
    [Fact]
    public void CreateVirman_PreservesAmountAndCategoryInMikroApiPayload()
    {
        var request = new CreateVirmanRequest(120, null, null, "ET-PARCALAMA", "Test",
            [new("MEAT", 0, 5, ProjectCode: "ET-PARCALAMA", Amount: 123.45, MovementGroupCode1: "MainMeat")]);
        var payload = StockMovementMikroApiPayloadFactory.CreateVirman(request, request.Lines,
            DateTime.Today, DateTime.Today, "ET-PARCALAMA", "F120", 1, "Test", "trace");
        var line = Assert.Single(Assert.Single(payload.evraklar).satirlar);
        Assert.Equal(123.45, line.sth_tutar);
        Assert.Equal("MainMeat", line.sth_HareketGrupKodu1);
        Assert.Equal("ET-PARCALAMA", line.sth_proje_kodu);
        Assert.Equal(120, line.sth_giris_depo_no);
        Assert.Equal(1, line.sth_birim_pntr);
    }

    [Fact]
    public void CreateStockReceipt_MapsCalculatedLineAmountToTutar()
    {
        var request = new CreateStockReceiptRequest(
            110,
            "Teslim Eden",
            "Teslim Alan",
            new DateTime(2026, 8, 21),
            new DateTime(2026, 8, 21),
            "",
            "Zayiat",
            [
                new CreateStockReceiptLineRequest(
                    "008373",
                    0.48d,
                    UnitPointer: 24)
            ]);
        var line = new StockReceiptLineWithAmount(request.Lines.Single(), 70.296d);

        var payload = StockMovementMikroApiPayloadFactory.CreateStockReceipt(
            request,
            [line],
            4,
            "0032",
            new DateTime(2026, 8, 21),
            new DateTime(2026, 8, 21),
            "",
            "F110",
            2449,
            "Teslim Eden",
            "Teslim Alan",
            "Zayiat",
            "");

        var payloadLine = payload.evraklar.Single().satirlar.Single();

        Assert.Equal(70.296d, payloadLine.sth_tutar);
        Assert.Equal("0032", payloadLine.sth_isemri_gider_kodu);
        Assert.Equal(1, payloadLine.sth_birim_pntr);
    }

    [Theory]
    [InlineData(StockReceiptKind.OutageReceipt)]
    [InlineData(StockReceiptKind.ExpenseReceipt)]
    public void ResolveWorkOrderExpenseCode_UsesConfiguredCodeForBothReceiptKinds(
        StockReceiptKind kind)
    {
        var result = StockReceiptWriteService.ResolveWorkOrderExpenseCode(kind, " 0032 ");

        Assert.Equal("0032", result);
    }

    [Fact]
    public void ResolveWorkOrderExpenseCode_RejectsEmptyConfiguration()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            StockReceiptWriteService.ResolveWorkOrderExpenseCode(
                StockReceiptKind.OutageReceipt,
                " "));

        Assert.Contains("MikroWrite:StockReceiptExpenseCode", exception.Message);
    }

    [Theory]
    [InlineData(1d, true)]
    [InlineData(16d, true)]
    [InlineData(0.002d, false)]
    [InlineData(1.001d, false)]
    public void IsWholeQuantity_DetectsFractionalPieceQuantities(double quantity, bool expected)
    {
        Assert.Equal(expected, StockReceiptWriteService.IsWholeQuantity(quantity));
    }
}
