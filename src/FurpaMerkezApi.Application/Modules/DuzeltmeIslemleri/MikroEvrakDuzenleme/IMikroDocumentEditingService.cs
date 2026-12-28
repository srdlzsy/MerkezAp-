using FurpaMerkezApi.Application.Modules.KasaIslemleri.BanknotTakipleri;

namespace FurpaMerkezApi.Application.Modules.DuzeltmeIslemleri.MikroEvrakDuzenleme;

public interface IMikroDocumentEditingService
{
    MikroDocumentFieldCatalogDto GetFieldCatalog();

    Task<IReadOnlyCollection<StockCardListItemDto>> SearchStockCardsAsync(
        StockCardSearchRequest request,
        CancellationToken cancellationToken);

    Task<StockCardDetailDto> GetStockCardAsync(
        string stockCode,
        CancellationToken cancellationToken);

    Task<StockCardUpdateResponse> UpdateStockCardAsync(
        UpdateStockCardRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyCollection<StockCardWarehouseSettingsDto>> GetStockCardWarehouseSettingsAsync(
        string stockCode,
        int? warehouseNo,
        CancellationToken cancellationToken);

    Task<StockCardWarehouseUpdateResponse> UpdateStockCardWarehouseSettingsAsync(
        UpdateStockCardWarehouseSettingsRequest request,
        CancellationToken cancellationToken);

    Task<StockCardWarehouseBulkUpdateResponse> BulkUpdateStockCardWarehouseSettingsAsync(
        BulkUpdateStockCardWarehouseSettingsRequest request,
        CancellationToken cancellationToken);

    Task<MikroDocumentDeleteResponse> DeleteStockCardWarehouseSettingsAsync(
        DeleteStockCardWarehouseSettingsRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyCollection<WarehouseCardListItemDto>> SearchWarehouseCardsAsync(
        WarehouseCardSearchRequest request,
        CancellationToken cancellationToken);

    Task<WarehouseCardDetailDto> GetWarehouseCardAsync(
        int warehouseNo,
        CancellationToken cancellationToken);

    Task<WarehouseCardUpdateResponse> UpdateWarehouseCardAsync(
        UpdateWarehouseCardRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyCollection<CustomerCardListItemDto>> SearchCustomerCardsAsync(
        CustomerCardSearchRequest request,
        CancellationToken cancellationToken);

    Task<CustomerCardDetailDto> GetCustomerCardAsync(
        string customerCode,
        CancellationToken cancellationToken);

    Task<CustomerCardUpdateResponse> UpdateCustomerCardAsync(
        UpdateCustomerCardRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyCollection<CustomerAddressDto>> GetCustomerAddressesAsync(
        string customerCode,
        CancellationToken cancellationToken);

    Task<CustomerAddressUpdateResponse> UpdateCustomerAddressAsync(
        UpdateCustomerAddressRequest request,
        CancellationToken cancellationToken);

    Task<PriceOptions> GetPriceOptionsAsync(int? warehouseNo, CancellationToken cancellationToken);
    Task<PriceHistoryItem[]> GetPriceHistoryAsync(string stockCode, int? warehouseNo, int? priceListNo, int take, CancellationToken cancellationToken);
    Task<PriceChangeResult> ChangePricesAsync(PriceChangeRequest request, int userWarehouse, bool preview, CancellationToken cancellationToken);

    Task<IReadOnlyCollection<StockSalesPriceDto>> GetStockSalesPricesAsync(
        string stockCode,
        int? warehouseNo,
        CancellationToken cancellationToken);

    Task<StockSalesPriceUpsertResponse> UpsertStockSalesPriceAsync(
        UpsertStockSalesPriceRequest request,
        CancellationToken cancellationToken);

    Task<StockSalesPriceBulkUpsertResponse> BulkUpsertStockSalesPriceAsync(
        BulkUpsertStockSalesPriceRequest request,
        CancellationToken cancellationToken);

    Task<MikroDocumentDeleteResponse> DeleteStockSalesPriceAsync(
        DeleteStockSalesPriceRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyCollection<MikroDocumentCandidateDto>> FindDocumentsAsync(
        MikroDocumentSearchRequest request,
        CancellationToken cancellationToken);

    Task<StockMovementDocumentDto> GetStockMovementDocumentAsync(
        StockMovementDocumentLookupRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyCollection<StockMovementDocumentDto>> FindStockMovementDocumentsAsync(
        StockMovementDocumentLookupRequest request,
        CancellationToken cancellationToken);

    Task<StockMovementDocumentUpdateResponse> UpdateStockMovementDocumentAsync(
        UpdateStockMovementDocumentRequest request,
        CancellationToken cancellationToken);

    Task<MikroDocumentDeleteResponse> DeleteStockMovementDocumentAsync(
        DeleteStockMovementDocumentRequest request,
        CancellationToken cancellationToken);

    Task<InventoryCountDocumentDto> GetInventoryCountDocumentAsync(
        InventoryCountDocumentLookupRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyCollection<InventoryCountDocumentDto>> FindInventoryCountDocumentsAsync(
        InventoryCountDocumentSearchRequest request,
        CancellationToken cancellationToken);

    Task<InventoryCountDocumentUpdateResponse> UpdateInventoryCountDocumentAsync(
        UpdateInventoryCountDocumentRequest request,
        CancellationToken cancellationToken);

    Task<CustomerMovementDocumentDto> GetCustomerMovementDocumentAsync(
        CustomerMovementDocumentLookupRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyCollection<CustomerMovementDocumentDto>> FindCustomerMovementDocumentsAsync(
        CustomerMovementDocumentLookupRequest request,
        CancellationToken cancellationToken);

    Task<CustomerMovementDocumentUpdateResponse> UpdateCustomerMovementDocumentAsync(
        UpdateCustomerMovementDocumentRequest request,
        CancellationToken cancellationToken);

    Task<MikroDocumentDeleteResponse> DeleteCustomerMovementDocumentAsync(
        DeleteCustomerMovementDocumentRequest request,
        CancellationToken cancellationToken);

    Task<CompanyOrderDocumentDto> GetCompanyOrderDocumentAsync(
        CompanyOrderDocumentLookupRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyCollection<CompanyOrderDocumentDto>> FindCompanyOrderDocumentsAsync(
        CompanyOrderDocumentLookupRequest request,
        CancellationToken cancellationToken);

    Task<CompanyOrderDocumentUpdateResponse> UpdateCompanyOrderDocumentAsync(
        UpdateCompanyOrderDocumentRequest request,
        CancellationToken cancellationToken);

    Task<MikroDocumentDeleteResponse> DeleteCompanyOrderDocumentAsync(
        DeleteCompanyOrderDocumentRequest request,
        CancellationToken cancellationToken);

    Task<WarehouseOrderDocumentDto> GetWarehouseOrderDocumentAsync(
        WarehouseOrderDocumentLookupRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyCollection<WarehouseOrderDocumentDto>> FindWarehouseOrderDocumentsAsync(
        WarehouseOrderDocumentLookupRequest request,
        CancellationToken cancellationToken);

    Task<WarehouseOrderDocumentUpdateResponse> UpdateWarehouseOrderDocumentAsync(
        UpdateWarehouseOrderDocumentRequest request,
        CancellationToken cancellationToken);

    Task<MikroDocumentDeleteResponse> DeleteWarehouseOrderDocumentAsync(
        DeleteWarehouseOrderDocumentRequest request,
        CancellationToken cancellationToken);

    Task<BanknoteTrackDto> GetBanknoteTrackAsync(
        BanknoteTrackEditingLookupRequest request,
        CancellationToken cancellationToken);

    Task<BanknoteTrackUpdateResponse> UpdateBanknoteTrackAsync(
        UpdateBanknoteTrackDocumentRequest request,
        CancellationToken cancellationToken);

    Task<MikroDocumentDeleteResponse> DeleteBanknoteTrackAsync(
        DeleteBanknoteTrackDocumentRequest request,
        CancellationToken cancellationToken);
}
