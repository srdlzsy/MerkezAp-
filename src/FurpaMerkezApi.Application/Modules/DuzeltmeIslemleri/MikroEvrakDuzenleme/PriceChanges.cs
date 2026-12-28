namespace FurpaMerkezApi.Application.Modules.DuzeltmeIslemleri.MikroEvrakDuzenleme;

public sealed record PriceInput(string StockCode, decimal Price);

public sealed record PriceChangeRequest(
    PriceInput[] Products, int[] WarehouseNos, int PriceListNo, int PaymentPlanNo = 0,
    byte UnitPointer = 1, byte CurrencyType = 0, byte ChangeReason = 4,
    string? PreviewVersion = null, string? Reason = null);

public sealed record PriceWarehouse(int WarehouseNo, string Name, string Region);
public sealed record PriceListOption(int PriceListNo, string Name);
public sealed record PriceOptions(PriceWarehouse[] Warehouses, PriceListOption[] Lists);
public sealed record PriceChangeLine(
    StockSalesPriceDto SalesPrice, string StockName, double? PreviousPrice,
    byte? PreviousCurrency, bool Created, bool Changed, string? BlockedReason);
public sealed record PriceChangeResult(
    PriceChangeLine[] Items, string PreviewVersion, string? Serie = null, int? OrderNo = null)
{
    public int ChangedCount => Items.Count(x => x.Changed);
}
public sealed record PriceHistoryItem(
    string Serie, int OrderNo, int LineNo, DateTime CreatedAt, int WarehouseNo, int PriceListNo,
    int PaymentPlanNo, int UnitPointer, double? OldPrice, double? NewPrice,
    byte? OldCurrencyType, byte? CurrencyType, byte? ChangeReason, bool Applied, bool Cancelled, short? CreatedBy);
