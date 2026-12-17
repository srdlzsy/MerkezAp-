using FurpaMerkezApi.Domain.Entities;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.StokIslemleri.SktRafKontrolu;

public sealed class ExpiryShelfCheckTests
{
    [Fact]
    public void AddBatch_RejectsFractionalQuantity_ForIntegerProduct()
    {
        var check = CreateCheck(requiresIntegerQuantity: true);

        var error = Assert.Throws<ArgumentException>(() =>
            check.AddBatch(Guid.NewGuid(), new DateOnly(2027, 1, 1), 1.5m));

        Assert.Contains("kusuratli", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AddBatch_AllowsFractionalQuantity_ForDecimalProduct()
    {
        var check = CreateCheck(requiresIntegerQuantity: false);

        var batch = check.AddBatch(Guid.NewGuid(), new DateOnly(2027, 1, 1), 1.275m);

        Assert.Equal(1.275m, batch.Quantity);
    }

    [Fact]
    public void AddAction_RejectsQuantityAboveObservedShelfQuantity()
    {
        var check = CreateCheck(requiresIntegerQuantity: true);
        var batch = check.AddBatch(Guid.NewGuid(), new DateOnly(2027, 1, 1), 5m);

        var error = Assert.Throws<ArgumentException>(() => check.AddAction(
            Guid.NewGuid(),
            batch.Id,
            ExpiryShelfActionType.RemovedFromShelf,
            6m,
            null,
            Guid.NewGuid(),
            "Test Kullanici",
            DateTime.UtcNow));

        Assert.Contains("asamaz", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AddAction_RejectsUnknownActionType()
    {
        var check = CreateCheck(requiresIntegerQuantity: true);

        var error = Assert.Throws<ArgumentOutOfRangeException>(() => check.AddAction(
            Guid.NewGuid(),
            null,
            (ExpiryShelfActionType)999,
            null,
            null,
            Guid.NewGuid(),
            "Test Kullanici",
            DateTime.UtcNow));

        Assert.Contains("Gecersiz", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static ExpiryShelfCheck CreateCheck(bool requiresIntegerQuantity) => new(
        Guid.NewGuid(),
        Guid.NewGuid().ToString(),
        116,
        "000001",
        "Test Urun",
        requiresIntegerQuantity ? "ADET" : "KG",
        requiresIntegerQuantity,
        "8690000000001",
        null,
        Guid.NewGuid(),
        "Test Kullanici",
        DateTime.UtcNow,
        DateTime.UtcNow);
}
