using FurpaMerkezApi.Infrastructure.Modules.DuzeltmeIslemleri.MikroEvrakDuzenleme;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.DuzeltmeIslemleri.MikroEvrakDuzenleme;

public sealed class MikroDocumentEditingTypeLabelTests
{
    [Theory]
    [InlineData(0, 0, "Depo Çıkış Fişi")]
    [InlineData(2, 0, "Depolar Arası Sevk Fişi")]
    [InlineData(3, 0, "Giriş Faturası")]
    [InlineData(4, 0, "Çıkış Faturası")]
    [InlineData(6, 0, "Stok Virman Fişi")]
    [InlineData(12, 0, "Depo Giriş Fişi")]
    [InlineData(13, 0, "Giriş İrsaliyesi")]
    [InlineData(17, 0, "Depolar Arası Nakliye Fişi")]
    [InlineData(17, 1, "Depo İade Evrakı")]
    [InlineData(18, 0, "Stoktan Demirbaşa Virman Dekontu")]
    public void ResolveStockDocumentTypeName_MatchesMikroV17(byte documentType, byte normalReturn, string expected)
    {
        Assert.Equal(expected, MikroDocumentEditingService.ResolveStockDocumentTypeName(documentType, normalReturn));
    }

    [Theory]
    [InlineData(0, "Toptan")]
    [InlineData(3, "Stok Virman")]
    [InlineData(4, "Fire")]
    [InlineData(5, "Sarf")]
    [InlineData(6, "Transfer")]
    [InlineData(10, "Sayım")]
    [InlineData(11, "Stok Devir")]
    [InlineData(16, "Halden Alış")]
    public void ResolveStockMovementKindName_MatchesMikroV17(byte movementKind, string expected)
    {
        Assert.Equal(expected, MikroDocumentEditingService.ResolveStockMovementKindName(movementKind));
    }

    [Theory]
    [InlineData(0, "Alış Faturası")]
    [InlineData(1, "Tahsilat Makbuzu")]
    [InlineData(2, "Kasa Tahsilat Fişi")]
    [InlineData(29, "Açılış Fişi")]
    [InlineData(31, "Borç Dekontu")]
    [InlineData(32, "Alacak Dekontu")]
    [InlineData(60, "Pos Satış Hasılatı Dağılım Virman Dekontu")]
    [InlineData(63, "Satış Faturası")]
    [InlineData(64, "Tediye Makbuzu")]
    [InlineData(110, "Kasalar Arası Virman Dekontu")]
    [InlineData(137, "Stoktan Demirbaşa Virman Dekontu")]
    public void ResolveCustomerDocumentTypeName_MatchesMikroV17(byte documentType, string expected)
    {
        Assert.Equal(expected, MikroDocumentEditingService.ResolveCustomerDocumentTypeName(documentType));
    }

    [Theory]
    [InlineData(0, "Nakit")]
    [InlineData(5, "Dekont")]
    [InlineData(6, "Toptan Fatura")]
    [InlineData(7, "Perakende Fatura")]
    [InlineData(32, "FUTURE_2")]
    [InlineData(35, "Halden Alış Faturası")]
    [InlineData(40, "Depozito Senedi")]
    [InlineData(41, "Firma Reel Kredi Kartı")]
    public void ResolveCustomerMovementKindName_MatchesMikroV17(byte movementKind, string expected)
    {
        Assert.Equal(expected, MikroDocumentEditingService.ResolveCustomerMovementKindName(movementKind));
    }

    [Theory]
    [InlineData(0, "Normal Sipariş")]
    [InlineData(3, "İthalat / İhracat Siparişi")]
    [InlineData(4, "Fason Sipariş")]
    [InlineData(6, "Depolar Arası Sipariş")]
    [InlineData(10, "Fason Talebi")]
    public void ResolveOrderKindName_MatchesMikroV17(byte orderKind, string expected)
    {
        Assert.Equal(expected, MikroDocumentEditingService.ResolveOrderKindName(orderKind));
    }

    [Fact]
    public void MikroV17KnownTypeRanges_DoNotFallBackToNumericLabels()
    {
        Assert.All(Enumerable.Range(0, 19), value =>
            Assert.DoesNotContain("Mikro Stok Evrak Tipi", MikroDocumentEditingService.ResolveStockDocumentTypeName((byte)value, 0)));
        Assert.All(Enumerable.Range(0, 18), value =>
            Assert.False(MikroDocumentEditingService.ResolveStockMovementKindName((byte)value).StartsWith("Cins ", StringComparison.Ordinal)));
        Assert.All(Enumerable.Range(0, 138), value =>
            Assert.DoesNotContain("Mikro Cari Evrak Tipi", MikroDocumentEditingService.ResolveCustomerDocumentTypeName((byte)value)));
        Assert.All(Enumerable.Range(0, 42), value =>
            Assert.False(MikroDocumentEditingService.ResolveCustomerMovementKindName((byte)value).StartsWith("Cins ", StringComparison.Ordinal)));
        Assert.All(Enumerable.Range(0, 11), value =>
            Assert.DoesNotContain("Sipariş Cinsi", MikroDocumentEditingService.ResolveOrderKindName((byte)value)));
    }
}
