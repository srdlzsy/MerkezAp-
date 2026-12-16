using System.Data;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.DuzeltmeIslemleri.MikroEvrakDuzenleme;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.BanknotTakipleri;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using FurpaMerkezApi.Infrastructure.Modules.Common;
using FurpaMerkezApi.Infrastructure.Services.MikroApi;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.DuzeltmeIslemleri.MikroEvrakDuzenleme;

public sealed partial class MikroDocumentEditingService(
    MikroDbContext mikroDbContext,
    MikroWriteDbContext mikroWriteDbContext,
    IOptionsMonitor<MikroWriteRoutingOptions> mikroWriteRoutingOptions,
    MikroApiClient mikroApiClient,
    IOptionsMonitor<MikroWriteBatchingOptions>? mikroWriteBatchingOptions = null)
    : IMikroDocumentEditingService
{
    private const short FallbackMikroUserNo = 39;
    private const short StockSalesPriceFileId = 228;
    private const int DefaultSearchTake = 50;
    private const int MaxSearchTake = 200;

    public MikroDocumentFieldCatalogDto GetFieldCatalog() =>
        MikroDocumentFieldCatalog.GetCatalog();

    public async Task<IReadOnlyCollection<StockCardListItemDto>> SearchStockCardsAsync(
        StockCardSearchRequest request,
        CancellationToken cancellationToken)
    {
        var take = request.Take <= 0
            ? DefaultSearchTake
            : Math.Min(request.Take, MaxSearchTake);
        var searchText = request.SearchText?.Trim();

        var query = mikroDbContext.STOKLARs
            .AsNoTracking()
            .AsQueryable();

        if (!request.IncludePassive)
        {
            query = query.Where(stock => stock.sto_pasif_fl != true);
        }

        if (!string.IsNullOrWhiteSpace(searchText))
        {
            query = query.Where(stock =>
                stock.sto_kod.Contains(searchText) ||
                (stock.sto_isim != null && stock.sto_isim.Contains(searchText)) ||
                (stock.sto_kisa_ismi != null && stock.sto_kisa_ismi.Contains(searchText)));
        }

        return await query
            .OrderBy(stock => stock.sto_kod)
            .Take(take)
            .Select(stock => new StockCardListItemDto(
                stock.sto_kod,
                stock.sto_isim ?? string.Empty,
                stock.sto_kisa_ismi ?? string.Empty,
                stock.sto_sat_cari_kod ?? string.Empty,
                stock.sto_birim1_ad ?? string.Empty,
                stock.sto_anagrup_kod ?? string.Empty,
                stock.sto_altgrup_kod ?? string.Empty,
                stock.sto_kategori_kodu ?? string.Empty,
                stock.sto_pasif_fl ?? false,
                stock.sto_lastup_date))
            .ToArrayAsync(cancellationToken);
    }

    public async Task<StockCardDetailDto> GetStockCardAsync(
        string stockCode,
        CancellationToken cancellationToken)
    {
        var normalizedStockCode = NormalizeRequiredText(stockCode, 25, nameof(stockCode));

        var stock = await mikroDbContext.STOKLARs
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.sto_kod == normalizedStockCode, cancellationToken)
            ?? throw new KeyNotFoundException("Stock card was not found.");

        return MapStockCardDetail(stock);
    }

    public async Task<StockCardUpdateResponse> UpdateStockCardAsync(
        UpdateStockCardRequest request,
        CancellationToken cancellationToken)
    {
        if (UseMikroApiForDocumentEditing())
        {
            return await UpdateStockCardMikroApiAsync(request, cancellationToken);
        }

        ValidateUpdateUser(request.CurrentUserWarehouseNo);
        var stockCode = NormalizeRequiredText(request.StockCode, 25, nameof(request.StockCode));
        var patch = request.Patch ?? throw new ArgumentException("Patch is required.", nameof(request.Patch));
        var updateUser = ResolveMikroUserNo(request.CurrentUserWarehouseNo);
        var updatedAt = DateTime.Now;

        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                var stock = await mikroWriteDbContext.STOKLARs
                    .FirstOrDefaultAsync(item => item.sto_kod == stockCode, cancellationToken)
                    ?? throw new KeyNotFoundException("Stock card was not found in Mikro write database.");

                var changed = ApplyStockCardPatch(stock, patch);
                if (!changed)
                {
                    throw new ArgumentException("At least one stock card field must be provided.", nameof(request.Patch));
                }

                stock.sto_lastup_user = updateUser;
                stock.sto_lastup_date = updatedAt;
                stock.sto_degisti = true;

                await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new StockCardUpdateResponse(
                    new MikroDocumentUpdateSummary("stok-kartlari", 1, updatedAt, updateUser),
                    MapStockCardDetail(stock));
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<IReadOnlyCollection<StockCardWarehouseSettingsDto>> GetStockCardWarehouseSettingsAsync(
        string stockCode,
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        var normalizedStockCode = NormalizeRequiredText(stockCode, 25, nameof(stockCode));
        if (warehouseNo.HasValue && warehouseNo.Value <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(warehouseNo));
        }

        var stock = await mikroDbContext.STOKLARs
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.sto_kod == normalizedStockCode, cancellationToken)
            ?? throw new KeyNotFoundException("Stock card was not found.");

        var warehouseQuery = mikroDbContext.DEPOLARs
            .AsNoTracking()
            .Where(warehouse =>
                warehouse.dep_no.HasValue &&
                warehouse.dep_no.Value > 0 &&
                warehouse.dep_iptal != true &&
                warehouse.dep_hidden != true);

        if (warehouseNo.HasValue)
        {
            warehouseQuery = warehouseQuery.Where(warehouse => warehouse.dep_no == warehouseNo.Value);
        }

        var warehouses = await warehouseQuery
            .OrderBy(warehouse => warehouse.dep_no)
            .Select(warehouse => new
            {
                WarehouseNo = warehouse.dep_no.GetValueOrDefault(),
                WarehouseName = warehouse.dep_adi ?? string.Empty
            })
            .ToArrayAsync(cancellationToken);

        if (warehouseNo.HasValue && warehouses.Length == 0)
        {
            throw new KeyNotFoundException($"Warehouse was not found: {warehouseNo.Value}");
        }

        var warehouseNos = warehouses
            .Select(warehouse => warehouse.WarehouseNo)
            .ToArray();
        var details = await mikroDbContext.STOK_DEPO_DETAYLARIs
            .AsNoTracking()
            .Where(detail =>
                detail.sdp_depo_kod == normalizedStockCode &&
                detail.sdp_depo_no.HasValue &&
                warehouseNos.Contains(detail.sdp_depo_no.Value))
            .ToArrayAsync(cancellationToken);
        var detailsByWarehouse = details
            .Where(detail => detail.sdp_depo_no.HasValue)
            .ToDictionary(detail => detail.sdp_depo_no!.Value);

        return warehouses
            .Select(warehouse =>
            {
                detailsByWarehouse.TryGetValue(warehouse.WarehouseNo, out var detail);
                return MapStockCardWarehouseSettings(
                    stock,
                    warehouse.WarehouseNo,
                    warehouse.WarehouseName,
                    detail);
            })
            .ToArray();
    }

    public async Task<StockCardWarehouseUpdateResponse> UpdateStockCardWarehouseSettingsAsync(
        UpdateStockCardWarehouseSettingsRequest request,
        CancellationToken cancellationToken)
    {
        if (UseMikroApiForDocumentEditing())
        {
            return await UpdateStockCardWarehouseSettingsMikroApiAsync(request, cancellationToken);
        }

        ValidateUpdateUser(request.CurrentUserWarehouseNo);
        var stockCode = NormalizeRequiredText(request.StockCode, 25, nameof(request.StockCode));
        var warehouseNo = request.WarehouseNo > 0
            ? request.WarehouseNo
            : throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        var patch = request.Patch ?? throw new ArgumentException("Patch is required.", nameof(request.Patch));
        if (!HasStockCardWarehousePatch(patch))
        {
            throw new ArgumentException(
                "At least one warehouse stock field or resetToGlobal must be provided.",
                nameof(request.Patch));
        }

        var updateUser = ResolveMikroUserNo(request.CurrentUserWarehouseNo);
        var updatedAt = DateTime.Now;
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                var stock = await mikroWriteDbContext.STOKLARs
                    .AsNoTracking()
                    .FirstOrDefaultAsync(item => item.sto_kod == stockCode, cancellationToken)
                    ?? throw new KeyNotFoundException("Stock card was not found in Mikro write database.");
                var warehouse = await mikroWriteDbContext.DEPOLARs
                    .AsNoTracking()
                    .Where(item =>
                        item.dep_no == warehouseNo &&
                        item.dep_iptal != true &&
                        item.dep_hidden != true)
                    .Select(item => new
                    {
                        WarehouseNo = item.dep_no.GetValueOrDefault(),
                        WarehouseName = item.dep_adi ?? string.Empty
                    })
                    .FirstOrDefaultAsync(cancellationToken)
                    ?? throw new KeyNotFoundException($"Warehouse was not found: {warehouseNo}");

                var detail = await mikroWriteDbContext.STOK_DEPO_DETAYLARIs
                    .FirstOrDefaultAsync(
                        item => item.sdp_depo_kod == stockCode && item.sdp_depo_no == warehouseNo,
                        cancellationToken);

                if (detail is null &&
                    patch.ResetToGlobal &&
                    !HasStockCardWarehouseValuePatch(patch))
                {
                    await transaction.CommitAsync(cancellationToken);

                    return new StockCardWarehouseUpdateResponse(
                        new MikroDocumentUpdateSummary(
                            $"stok-kartlari/{stockCode}/depolar/{warehouseNo}",
                            0,
                            updatedAt,
                            updateUser),
                        MapStockCardWarehouseSettings(
                            stock,
                            warehouse.WarehouseNo,
                            warehouse.WarehouseName,
                            null));
                }

                if (detail is null)
                {
                    detail = CreateStockCardWarehouseDetail(
                        stockCode,
                        warehouseNo,
                        updateUser,
                        updatedAt);
                    mikroWriteDbContext.STOK_DEPO_DETAYLARIs.Add(detail);
                }

                ApplyStockCardWarehousePatch(detail, patch);
                detail.sdp_lastup_user = updateUser;
                detail.sdp_lastup_date = updatedAt;
                detail.sdp_degisti = true;

                await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new StockCardWarehouseUpdateResponse(
                    new MikroDocumentUpdateSummary(
                        $"stok-kartlari/{stockCode}/depolar/{warehouseNo}",
                        1,
                        updatedAt,
                        updateUser),
                    MapStockCardWarehouseSettings(
                        stock,
                        warehouse.WarehouseNo,
                        warehouse.WarehouseName,
                        detail));
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<MikroDocumentDeleteResponse> DeleteStockCardWarehouseSettingsAsync(
        DeleteStockCardWarehouseSettingsRequest request,
        CancellationToken cancellationToken)
    {
        if (UseMikroApiForDocumentEditing())
        {
            return await DeleteStockCardWarehouseSettingsMikroApiAsync(request, cancellationToken);
        }

        ValidateUpdateUser(request.CurrentUserWarehouseNo);
        var stockCode = NormalizeRequiredText(request.StockCode, 25, nameof(request.StockCode));
        var warehouseNo = request.WarehouseNo > 0
            ? request.WarehouseNo
            : throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        var deleteUser = ResolveMikroUserNo(request.CurrentUserWarehouseNo);
        var deletedAt = DateTime.Now;
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                _ = await mikroWriteDbContext.STOKLARs
                    .AsNoTracking()
                    .FirstOrDefaultAsync(item => item.sto_kod == stockCode, cancellationToken)
                    ?? throw new KeyNotFoundException("Stock card was not found in Mikro write database.");
                _ = await mikroWriteDbContext.DEPOLARs
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        item =>
                            item.dep_no == warehouseNo &&
                            item.dep_iptal != true &&
                            item.dep_hidden != true,
                        cancellationToken)
                    ?? throw new KeyNotFoundException($"Warehouse was not found: {warehouseNo}");

                var detail = await mikroWriteDbContext.STOK_DEPO_DETAYLARIs
                    .FirstOrDefaultAsync(
                        item => item.sdp_depo_kod == stockCode && item.sdp_depo_no == warehouseNo,
                        cancellationToken);

                if (detail is not null)
                {
                    mikroWriteDbContext.STOK_DEPO_DETAYLARIs.Remove(detail);
                    await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);

                return new MikroDocumentDeleteResponse(
                    $"stok-kartlari/{stockCode}/depolar/{warehouseNo}",
                    detail is null ? 0 : 1,
                    deletedAt,
                    deleteUser,
                    "physical-delete-override");
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<StockCardWarehouseBulkUpdateResponse> BulkUpdateStockCardWarehouseSettingsAsync(
        BulkUpdateStockCardWarehouseSettingsRequest request,
        CancellationToken cancellationToken)
    {
        if (UseMikroApiForDocumentEditing())
        {
            return await BulkUpdateStockCardWarehouseSettingsMikroApiAsync(request, cancellationToken);
        }

        ValidateUpdateUser(request.CurrentUserWarehouseNo);
        var stockCode = NormalizeRequiredText(request.StockCode, 25, nameof(request.StockCode));
        var patch = request.Patch ?? throw new ArgumentException("Patch is required.", nameof(request.Patch));
        if (!HasStockCardWarehousePatch(patch))
        {
            throw new ArgumentException(
                "At least one warehouse stock field or resetToGlobal must be provided.",
                nameof(request.Patch));
        }

        var targets = await ResolveBulkWarehouseTargetsAsync(
            request.WarehouseNos,
            request.ApplyToAllActiveWarehouses,
            cancellationToken);
        var items = new List<StockCardWarehouseBulkUpdateItemDto>(targets.Count);

        foreach (var target in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var response = await UpdateStockCardWarehouseSettingsAsync(
                    new UpdateStockCardWarehouseSettingsRequest(
                        stockCode,
                        target.WarehouseNo,
                        patch,
                        request.CurrentUserWarehouseNo),
                    cancellationToken);
                items.Add(new StockCardWarehouseBulkUpdateItemDto(
                    target.WarehouseNo,
                    target.WarehouseName,
                    true,
                    null,
                    response.WarehouseSettings));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                items.Add(new StockCardWarehouseBulkUpdateItemDto(
                    target.WarehouseNo,
                    target.WarehouseName,
                    false,
                    exception.Message,
                    null));
            }
        }

        var succeededCount = items.Count(item => item.Succeeded);
        return new StockCardWarehouseBulkUpdateResponse(
            items.Count,
            succeededCount,
            items.Count - succeededCount,
            items);
    }

    public async Task<IReadOnlyCollection<WarehouseCardListItemDto>> SearchWarehouseCardsAsync(
        WarehouseCardSearchRequest request,
        CancellationToken cancellationToken)
    {
        var take = request.Take <= 0
            ? DefaultSearchTake
            : Math.Min(request.Take, MaxSearchTake);
        var searchText = request.SearchText?.Trim();
        var hasWarehouseNo = int.TryParse(searchText, out var warehouseNo);

        var query = mikroDbContext.DEPOLARs
            .AsNoTracking()
            .Where(warehouse => warehouse.dep_no.HasValue && warehouse.dep_no.Value > 0);

        if (!request.IncludePassive)
        {
            query = query.Where(warehouse =>
                warehouse.dep_iptal != true &&
                warehouse.dep_hidden != true);
        }

        if (!string.IsNullOrWhiteSpace(searchText))
        {
            query = query.Where(warehouse =>
                (hasWarehouseNo && warehouse.dep_no == warehouseNo) ||
                (warehouse.dep_adi != null && warehouse.dep_adi.Contains(searchText)) ||
                (warehouse.dep_grup_kodu != null && warehouse.dep_grup_kodu.Contains(searchText)) ||
                (warehouse.dep_bolge_kodu != null && warehouse.dep_bolge_kodu.Contains(searchText)) ||
                (warehouse.dep_Il != null && warehouse.dep_Il.Contains(searchText)) ||
                (warehouse.dep_Ilce != null && warehouse.dep_Ilce.Contains(searchText)));
        }

        return await query
            .OrderBy(warehouse => warehouse.dep_no)
            .Take(take)
            .Select(warehouse => new WarehouseCardListItemDto(
                warehouse.dep_no.GetValueOrDefault(),
                warehouse.dep_adi ?? string.Empty,
                warehouse.dep_grup_kodu ?? string.Empty,
                warehouse.dep_bolge_kodu ?? string.Empty,
                warehouse.dep_tipi ?? 0,
                warehouse.dep_Il ?? string.Empty,
                warehouse.dep_Ilce ?? string.Empty,
                warehouse.dep_iptal ?? false,
                warehouse.dep_hidden ?? false,
                warehouse.dep_lastup_date))
            .ToArrayAsync(cancellationToken);
    }

    public async Task<WarehouseCardDetailDto> GetWarehouseCardAsync(
        int warehouseNo,
        CancellationToken cancellationToken)
    {
        if (warehouseNo <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(warehouseNo));
        }

        var warehouse = await mikroDbContext.DEPOLARs
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.dep_no == warehouseNo, cancellationToken)
            ?? throw new KeyNotFoundException($"Warehouse was not found: {warehouseNo}");

        return MapWarehouseCardDetail(warehouse);
    }

    public async Task<WarehouseCardUpdateResponse> UpdateWarehouseCardAsync(
        UpdateWarehouseCardRequest request,
        CancellationToken cancellationToken)
    {
        if (UseMikroApiForDocumentEditing())
        {
            return await UpdateWarehouseCardMikroApiAsync(request, cancellationToken);
        }

        ValidateUpdateUser(request.CurrentUserWarehouseNo);
        var warehouseNo = request.WarehouseNo > 0
            ? request.WarehouseNo
            : throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        var patch = request.Patch ?? throw new ArgumentException("Patch is required.", nameof(request.Patch));
        if (!HasWarehouseCardPatch(patch))
        {
            throw new ArgumentException("At least one warehouse card field must be provided.", nameof(request.Patch));
        }

        var updateUser = ResolveMikroUserNo(request.CurrentUserWarehouseNo);
        var updatedAt = DateTime.Now;
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                var warehouse = await mikroWriteDbContext.DEPOLARs
                    .FirstOrDefaultAsync(item => item.dep_no == warehouseNo, cancellationToken)
                    ?? throw new KeyNotFoundException($"Warehouse was not found in Mikro write database: {warehouseNo}");

                var changed = ApplyWarehouseCardPatch(warehouse, patch);
                if (!changed)
                {
                    throw new ArgumentException("At least one warehouse card field must be provided.", nameof(request.Patch));
                }

                warehouse.dep_lastup_user = updateUser;
                warehouse.dep_lastup_date = updatedAt;
                warehouse.dep_degisti = true;

                await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new WarehouseCardUpdateResponse(
                    new MikroDocumentUpdateSummary($"depolar/{warehouseNo}", 1, updatedAt, updateUser),
                    MapWarehouseCardDetail(warehouse));
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<IReadOnlyCollection<CustomerCardListItemDto>> SearchCustomerCardsAsync(
        CustomerCardSearchRequest request,
        CancellationToken cancellationToken)
    {
        var take = request.Take <= 0
            ? DefaultSearchTake
            : Math.Min(request.Take, MaxSearchTake);
        var searchText = request.SearchText?.Trim();

        var query = mikroDbContext.CARI_HESAPLARs
            .AsNoTracking()
            .Where(customer => customer.cari_kod != null);

        if (!request.IncludePassive)
        {
            query = query.Where(customer =>
                customer.cari_iptal != true &&
                customer.cari_hidden != true);
        }

        if (!string.IsNullOrWhiteSpace(searchText))
        {
            query = query.Where(customer =>
                customer.cari_kod!.Contains(searchText) ||
                (customer.cari_unvan1 != null && customer.cari_unvan1.Contains(searchText)) ||
                (customer.cari_unvan2 != null && customer.cari_unvan2.Contains(searchText)) ||
                (customer.cari_VergiKimlikNo != null && customer.cari_VergiKimlikNo.Contains(searchText)));
        }

        return await query
            .OrderBy(customer => customer.cari_kod)
            .Take(take)
            .Select(customer => new CustomerCardListItemDto(
                customer.cari_kod ?? string.Empty,
                customer.cari_unvan1 ?? string.Empty,
                customer.cari_unvan2 ?? string.Empty,
                customer.cari_vdaire_adi ?? string.Empty,
                customer.cari_VergiKimlikNo ?? string.Empty,
                customer.cari_grup_kodu ?? string.Empty,
                customer.cari_bolge_kodu ?? string.Empty,
                customer.cari_temsilci_kodu ?? string.Empty,
                customer.cari_firma_acik_kapal ?? false,
                customer.cari_cari_kilitli_flg ?? false,
                customer.cari_lastup_date))
            .ToArrayAsync(cancellationToken);
    }

    public async Task<CustomerCardDetailDto> GetCustomerCardAsync(
        string customerCode,
        CancellationToken cancellationToken)
    {
        var normalizedCustomerCode = NormalizeRequiredText(customerCode, 25, nameof(customerCode));

        var customer = await mikroDbContext.CARI_HESAPLARs
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.cari_kod == normalizedCustomerCode, cancellationToken)
            ?? throw new KeyNotFoundException($"Customer was not found: {normalizedCustomerCode}");

        return MapCustomerCardDetail(customer);
    }

    public async Task<CustomerCardUpdateResponse> UpdateCustomerCardAsync(
        UpdateCustomerCardRequest request,
        CancellationToken cancellationToken)
    {
        if (UseMikroApiForDocumentEditing())
        {
            return await UpdateCustomerCardMikroApiAsync(request, cancellationToken);
        }

        ValidateUpdateUser(request.CurrentUserWarehouseNo);
        var customerCode = NormalizeRequiredText(request.CustomerCode, 25, nameof(request.CustomerCode));
        var patch = request.Patch ?? throw new ArgumentException("Patch is required.", nameof(request.Patch));
        if (!HasCustomerCardPatch(patch))
        {
            throw new ArgumentException("At least one customer card field must be provided.", nameof(request.Patch));
        }

        var updateUser = ResolveMikroUserNo(request.CurrentUserWarehouseNo);
        var updatedAt = DateTime.Now;
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                var customer = await mikroWriteDbContext.CARI_HESAPLARs
                    .FirstOrDefaultAsync(item => item.cari_kod == customerCode, cancellationToken)
                    ?? throw new KeyNotFoundException(
                        $"Customer was not found in Mikro write database: {customerCode}");

                await EnsureCustomerCardReferencesExistAsync(patch, cancellationToken);

                var changed = ApplyCustomerCardPatch(customer, patch);
                if (!changed)
                {
                    throw new ArgumentException("At least one customer card field must be provided.", nameof(request.Patch));
                }

                customer.cari_lastup_user = updateUser;
                customer.cari_lastup_date = updatedAt;
                customer.cari_degisti = true;

                await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new CustomerCardUpdateResponse(
                    new MikroDocumentUpdateSummary($"cariler/{customerCode}", 1, updatedAt, updateUser),
                    MapCustomerCardDetail(customer));
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<IReadOnlyCollection<CustomerAddressDto>> GetCustomerAddressesAsync(
        string customerCode,
        CancellationToken cancellationToken)
    {
        var normalizedCustomerCode = NormalizeRequiredText(customerCode, 25, nameof(customerCode));
        var addresses = await mikroDbContext.CARI_HESAP_ADRESLERIs
            .AsNoTracking()
            .Where(address => address.adr_cari_kod == normalizedCustomerCode)
            .OrderBy(address => address.adr_adres_no)
            .ToArrayAsync(cancellationToken);

        if (addresses.Length == 0)
        {
            var customerExists = await mikroDbContext.CARI_HESAPLARs
                .AsNoTracking()
                .AnyAsync(customer => customer.cari_kod == normalizedCustomerCode, cancellationToken);
            if (!customerExists)
            {
                throw new KeyNotFoundException($"Customer was not found: {normalizedCustomerCode}");
            }
        }

        return addresses.Select(MapCustomerAddress).ToArray();
    }

    public async Task<CustomerAddressUpdateResponse> UpdateCustomerAddressAsync(
        UpdateCustomerAddressRequest request,
        CancellationToken cancellationToken)
    {
        ValidateUpdateUser(request.CurrentUserWarehouseNo);
        var customerCode = NormalizeRequiredText(request.CustomerCode, 25, nameof(request.CustomerCode));
        var addressNo = ValidateNonNegative(request.AddressNo, nameof(request.AddressNo));
        var patch = request.Patch ?? throw new ArgumentException("Patch is required.", nameof(request.Patch));
        if (!HasCustomerAddressPatch(patch))
        {
            throw new ArgumentException("At least one customer address field must be provided.", nameof(request.Patch));
        }

        var updateUser = ResolveMikroUserNo(request.CurrentUserWarehouseNo);
        var updatedAt = DateTime.Now;
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        // Mikro API has no dedicated, verified customer-address update method.
        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                var address = await mikroWriteDbContext.CARI_HESAP_ADRESLERIs
                    .FirstOrDefaultAsync(item =>
                        item.adr_cari_kod == customerCode &&
                        item.adr_adres_no == addressNo,
                        cancellationToken)
                    ?? throw new KeyNotFoundException(
                        $"Customer address was not found in Mikro write database: {customerCode}/{addressNo}");

                if (!ApplyCustomerAddressPatch(address, patch))
                {
                    throw new ArgumentException("At least one customer address field must be provided.", nameof(request.Patch));
                }

                address.adr_lastup_user = updateUser;
                address.adr_lastup_date = updatedAt;
                address.adr_degisti = true;

                await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new CustomerAddressUpdateResponse(
                    new MikroDocumentUpdateSummary(
                        $"cariler/{customerCode}/adresler/{addressNo}",
                        1,
                        updatedAt,
                        updateUser),
                    MapCustomerAddress(address));
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<IReadOnlyCollection<StockSalesPriceDto>> GetStockSalesPricesAsync(
        string stockCode,
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        var normalizedStockCode = NormalizeRequiredText(stockCode, 25, nameof(stockCode));
        if (warehouseNo is <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(warehouseNo));
        }

        var stock = await mikroDbContext.STOKLARs
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.sto_kod == normalizedStockCode, cancellationToken)
            ?? throw new KeyNotFoundException("Stock card was not found.");

        var query = mikroDbContext.STOK_SATIS_FIYAT_LISTELERIs
            .AsNoTracking()
            .Where(item =>
                item.sfiyat_stokkod == normalizedStockCode &&
                item.sfiyat_iptal != true &&
                item.sfiyat_hidden != true);

        if (warehouseNo.HasValue)
        {
            query = query.Where(item => item.sfiyat_deposirano == warehouseNo.Value);
        }

        var rows = await query
            .OrderBy(item => item.sfiyat_deposirano)
            .ThenBy(item => item.sfiyat_listesirano)
            .ThenBy(item => item.sfiyat_birim_pntr)
            .ThenBy(item => item.sfiyat_odemeplan)
            .ToArrayAsync(cancellationToken);

        var warehouseNos = rows
            .Select(item => item.sfiyat_deposirano.GetValueOrDefault())
            .Where(item => item > 0)
            .Distinct()
            .ToArray();
        var priceListNos = rows
            .Select(item => item.sfiyat_listesirano.GetValueOrDefault())
            .Where(item => item > 0)
            .Distinct()
            .ToArray();

        var warehouseNames = await mikroDbContext.DEPOLARs
            .AsNoTracking()
            .Where(item => item.dep_no.HasValue && warehouseNos.Contains(item.dep_no.Value))
            .ToDictionaryAsync(
                item => item.dep_no!.Value,
                item => item.dep_adi ?? string.Empty,
                cancellationToken);
        var priceListNames = await mikroDbContext.STOK_SATIS_FIYAT_LISTE_TANIMLARIs
            .AsNoTracking()
            .Where(item => item.sfl_sirano.HasValue && priceListNos.Contains(item.sfl_sirano.Value))
            .ToDictionaryAsync(
                item => item.sfl_sirano!.Value,
                item => item.sfl_aciklama ?? string.Empty,
                cancellationToken);

        return rows
            .Select(item => MapStockSalesPrice(item, stock, warehouseNames, priceListNames))
            .ToArray();
    }

    public async Task<StockSalesPriceUpsertResponse> UpsertStockSalesPriceAsync(
        UpsertStockSalesPriceRequest request,
        CancellationToken cancellationToken)
    {
        if (UseMikroApiForDocumentEditing())
        {
            return await UpsertStockSalesPriceMikroApiAsync(request, cancellationToken);
        }

        ValidateUpdateUser(request.CurrentUserWarehouseNo);
        var stockCode = NormalizeRequiredText(request.StockCode, 25, nameof(request.StockCode));
        ValidateStockSalesPriceRequest(request);

        var updateUser = ResolveMikroUserNo(request.CurrentUserWarehouseNo);
        var updatedAt = DateTime.Now;
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.Serializable,
                cancellationToken);

            try
            {
                var stock = await mikroWriteDbContext.STOKLARs
                    .AsNoTracking()
                    .FirstOrDefaultAsync(item => item.sto_kod == stockCode, cancellationToken)
                    ?? throw new KeyNotFoundException("Stock card was not found in Mikro write database.");
                var warehouse = await mikroWriteDbContext.DEPOLARs
                    .AsNoTracking()
                    .Where(item =>
                        item.dep_no == request.WarehouseNo &&
                        item.dep_iptal != true &&
                        item.dep_hidden != true)
                    .Select(item => new
                    {
                        WarehouseNo = item.dep_no.GetValueOrDefault(),
                        WarehouseName = item.dep_adi ?? string.Empty
                    })
                    .FirstOrDefaultAsync(cancellationToken)
                    ?? throw new KeyNotFoundException($"Warehouse was not found: {request.WarehouseNo}");
                var priceList = await mikroWriteDbContext.STOK_SATIS_FIYAT_LISTE_TANIMLARIs
                    .AsNoTracking()
                    .Where(item =>
                        item.sfl_sirano == request.PriceListNo &&
                        item.sfl_iptal != true &&
                        item.sfl_hidden != true)
                    .Select(item => new
                    {
                        PriceListNo = item.sfl_sirano.GetValueOrDefault(),
                        PriceListName = item.sfl_aciklama ?? string.Empty
                    })
                    .FirstOrDefaultAsync(cancellationToken)
                    ?? throw new KeyNotFoundException($"Active sales price list was not found: {request.PriceListNo}");

                var row = await mikroWriteDbContext.STOK_SATIS_FIYAT_LISTELERIs
                    .FirstOrDefaultAsync(
                        item =>
                            item.sfiyat_stokkod == stockCode &&
                            item.sfiyat_listesirano == request.PriceListNo &&
                            item.sfiyat_deposirano == request.WarehouseNo &&
                            item.sfiyat_birim_pntr == request.UnitPointer &&
                            item.sfiyat_odemeplan == request.PaymentPlanNo,
                        cancellationToken);

                var created = row is null;
                var previousPrice = row?.sfiyat_fiyati;
                if (row is null)
                {
                    row = CreateStockSalesPrice(request, stockCode, updateUser, updatedAt);
                    mikroWriteDbContext.STOK_SATIS_FIYAT_LISTELERIs.Add(row);
                }
                else
                {
                    row.sfiyat_iptal = false;
                    row.sfiyat_hidden = false;
                    row.sfiyat_kilitli = false;
                    row.sfiyat_degisti = true;
                    row.sfiyat_lastup_user = updateUser;
                    row.sfiyat_lastup_date = updatedAt;
                    row.sfiyat_fiyati = request.Price;
                    row.sfiyat_doviz = request.CurrencyType;
                    row.sfiyat_deg_nedeni = request.ChangeReason;
                }

                await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                var warehouseNames = new Dictionary<int, string>
                {
                    [warehouse.WarehouseNo] = warehouse.WarehouseName
                };
                var priceListNames = new Dictionary<int, string>
                {
                    [priceList.PriceListNo] = priceList.PriceListName
                };

                return new StockSalesPriceUpsertResponse(
                    new MikroDocumentUpdateSummary(
                        $"stok-kartlari/{stockCode}/satis-fiyatlari/{request.WarehouseNo}",
                        1,
                        updatedAt,
                        updateUser),
                    created,
                    previousPrice,
                    MapStockSalesPrice(row, stock, warehouseNames, priceListNames));
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<MikroDocumentDeleteResponse> DeleteStockSalesPriceAsync(
        DeleteStockSalesPriceRequest request,
        CancellationToken cancellationToken)
    {
        if (UseMikroApiForDocumentEditing())
        {
            return await DeleteStockSalesPriceMikroApiAsync(request, cancellationToken);
        }

        ValidateUpdateUser(request.CurrentUserWarehouseNo);
        var stockCode = NormalizeRequiredText(request.StockCode, 25, nameof(request.StockCode));
        ValidateStockSalesPriceKey(request.WarehouseNo, request.PriceListNo, request.PaymentPlanNo, request.UnitPointer);

        var deleteUser = ResolveMikroUserNo(request.CurrentUserWarehouseNo);
        var deletedAt = DateTime.Now;
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                var row = await mikroWriteDbContext.STOK_SATIS_FIYAT_LISTELERIs
                    .FirstOrDefaultAsync(
                        item =>
                            item.sfiyat_iptal != true &&
                            item.sfiyat_stokkod == stockCode &&
                            item.sfiyat_listesirano == request.PriceListNo &&
                            item.sfiyat_deposirano == request.WarehouseNo &&
                            item.sfiyat_birim_pntr == request.UnitPointer &&
                            item.sfiyat_odemeplan == request.PaymentPlanNo,
                        cancellationToken)
                    ?? throw new KeyNotFoundException("Active stock sales price was not found in Mikro write database.");

                row.sfiyat_iptal = true;
                row.sfiyat_hidden = true;
                row.sfiyat_kilitli = true;
                row.sfiyat_degisti = true;
                row.sfiyat_lastup_user = deleteUser;
                row.sfiyat_lastup_date = deletedAt;

                await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new MikroDocumentDeleteResponse(
                    $"stok-kartlari/{stockCode}/satis-fiyatlari/{request.WarehouseNo}",
                    1,
                    deletedAt,
                    deleteUser,
                    "soft-delete");
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<StockSalesPriceBulkUpsertResponse> BulkUpsertStockSalesPriceAsync(
        BulkUpsertStockSalesPriceRequest request,
        CancellationToken cancellationToken)
    {
        if (UseMikroApiForDocumentEditing())
        {
            return await BulkUpsertStockSalesPriceMikroApiAsync(request, cancellationToken);
        }

        ValidateUpdateUser(request.CurrentUserWarehouseNo);
        var stockCode = NormalizeRequiredText(request.StockCode, 25, nameof(request.StockCode));
        ValidateStockSalesPriceRequest(new UpsertStockSalesPriceRequest(
            stockCode,
            1,
            request.PriceListNo,
            request.PaymentPlanNo,
            request.UnitPointer,
            request.Price,
            request.CurrencyType,
            request.ChangeReason,
            request.CurrentUserWarehouseNo));

        var targets = await ResolveBulkWarehouseTargetsAsync(
            request.WarehouseNos,
            request.ApplyToAllActiveWarehouses,
            cancellationToken);
        var items = new List<StockSalesPriceBulkUpsertItemDto>(targets.Count);

        foreach (var target in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var response = await UpsertStockSalesPriceAsync(
                    new UpsertStockSalesPriceRequest(
                        stockCode,
                        target.WarehouseNo,
                        request.PriceListNo,
                        request.PaymentPlanNo,
                        request.UnitPointer,
                        request.Price,
                        request.CurrencyType,
                        request.ChangeReason,
                        request.CurrentUserWarehouseNo),
                    cancellationToken);
                items.Add(new StockSalesPriceBulkUpsertItemDto(
                    target.WarehouseNo,
                    target.WarehouseName,
                    true,
                    null,
                    response.SalesPrice));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                items.Add(new StockSalesPriceBulkUpsertItemDto(
                    target.WarehouseNo,
                    target.WarehouseName,
                    false,
                    exception.Message,
                    null));
            }
        }

        var succeededCount = items.Count(item => item.Succeeded);
        return new StockSalesPriceBulkUpsertResponse(
            items.Count,
            succeededCount,
            items.Count - succeededCount,
            items);
    }

    public async Task<IReadOnlyCollection<MikroDocumentCandidateDto>> FindDocumentsAsync(
        MikroDocumentSearchRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.DocumentSerie))
        {
            throw new ArgumentException("Document serie is required.", nameof(request));
        }

        if (request.DocumentOrderNo < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Document order number cannot be negative.");
        }

        var serie = request.DocumentSerie.Trim();
        var stockDocuments = await FindStockMovementDocumentsAsync(
            new StockMovementDocumentLookupRequest(
                serie,
                request.DocumentOrderNo,
                null,
                null,
                null,
                null,
                null,
                null,
                null),
            cancellationToken);
        var customerDocuments = await FindCustomerMovementDocumentsAsync(
            new CustomerMovementDocumentLookupRequest(serie, request.DocumentOrderNo, null, null, null, null, null),
            cancellationToken);
        var companyOrders = await FindCompanyOrderDocumentsAsync(
            new CompanyOrderDocumentLookupRequest(serie, request.DocumentOrderNo, null, null, null, null),
            cancellationToken);
        var warehouseOrders = await FindWarehouseOrderDocumentsAsync(
            new WarehouseOrderDocumentLookupRequest(serie, request.DocumentOrderNo, null, null, null),
            cancellationToken);

        var candidates = new List<MikroDocumentCandidateDto>();
        candidates.AddRange(stockDocuments.Select(MapStockMovementCandidate));
        candidates.AddRange(customerDocuments.Select(MapCustomerMovementCandidate));
        candidates.AddRange(companyOrders.Select(MapCompanyOrderCandidate));
        candidates.AddRange(warehouseOrders.Select(MapWarehouseOrderCandidate));

        return candidates
            .OrderByDescending(candidate => candidate.DocumentDate)
            .ThenBy(candidate => candidate.DocumentFamilyName)
            .ThenBy(candidate => candidate.DocumentType)
            .ThenBy(candidate => candidate.MovementKind)
            .ThenBy(candidate => candidate.InputWarehouseNo)
            .ThenBy(candidate => candidate.OutputWarehouseNo)
            .ToArray();
    }

    public async Task<StockMovementDocumentDto> GetStockMovementDocumentAsync(
        StockMovementDocumentLookupRequest request,
        CancellationToken cancellationToken)
    {
        ValidateStockMovementLookup(request);

        var rows = await CreateStockMovementQuery(
                mikroDbContext.STOK_HAREKETLERIs.AsNoTracking(),
                request)
            .OrderBy(movement => movement.sth_satirno)
            .ThenBy(movement => movement.sth_stok_kod)
            .ToArrayAsync(cancellationToken);

        if (rows.Length == 0)
        {
            throw new KeyNotFoundException("Stock movement document was not found.");
        }

        EnsureSingleStockMovementDocument(rows);

        return await MapStockMovementDocumentAsync(mikroDbContext, rows, cancellationToken);
    }

    public async Task<IReadOnlyCollection<StockMovementDocumentDto>> FindStockMovementDocumentsAsync(
        StockMovementDocumentLookupRequest request,
        CancellationToken cancellationToken)
    {
        ValidateStockMovementLookup(request);

        var rows = await CreateStockMovementQuery(
                mikroDbContext.STOK_HAREKETLERIs.AsNoTracking(),
                request)
            .OrderBy(movement => movement.sth_create_date)
            .ThenBy(movement => movement.sth_satirno)
            .ThenBy(movement => movement.sth_stok_kod)
            .ToArrayAsync(cancellationToken);

        var documents = new List<StockMovementDocumentDto>();
        foreach (var documentRows in GroupStockMovementDocuments(rows))
        {
            documents.Add(await MapStockMovementDocumentAsync(
                mikroDbContext,
                documentRows,
                cancellationToken));
        }

        return documents
            .OrderByDescending(document => document.Header.MovementDate)
            .ThenBy(document => document.Header.DocumentType)
            .ThenBy(document => document.Header.MovementKind)
            .ThenBy(document => document.Header.NormalReturn)
            .ToArray();
    }

    public async Task<StockMovementDocumentUpdateResponse> UpdateStockMovementDocumentAsync(
        UpdateStockMovementDocumentRequest request,
        CancellationToken cancellationToken)
    {
        if (UseMikroApiForDocumentEditing())
        {
            return await UpdateStockMovementDocumentMikroApiAsync(request, cancellationToken);
        }

        EnsureMicroDocumentEditingDatabaseMode(
            "Stock movement update requires DahiliStokHareketDuzeltV2 payload mapping before MikroApi mode can be enabled.");
        ValidateUpdateUser(request.CurrentUserWarehouseNo);
        ValidateStockMovementLookup(request.Lookup);
        ValidateStockMovementUpdate(request);

        var updateUser = ResolveMikroUserNo(request.CurrentUserWarehouseNo);
        var updatedAt = DateTime.Now;
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);
            await MikroStockMovementWriteCoordinator.AcquireAsync(
                mikroWriteDbContext,
                mikroWriteBatchingOptions?.CurrentValue ?? new MikroWriteBatchingOptions(),
                cancellationToken);

            try
            {
                var rows = await CreateStockMovementQuery(mikroWriteDbContext.STOK_HAREKETLERIs, request.Lookup)
                    .OrderBy(movement => movement.sth_satirno)
                    .ThenBy(movement => movement.sth_stok_kod)
                    .ToArrayAsync(cancellationToken);

                if (rows.Length == 0)
                {
                    throw new KeyNotFoundException("Stock movement document was not found in Mikro write database.");
                }

                EnsureSingleStockMovementDocument(rows);
                await EnsureStockMovementReferencesExistAsync(request, cancellationToken);

                var touchedRows = new HashSet<Guid>();
                if (request.Header is not null && HasStockMovementHeaderPatch(request.Header))
                {
                    foreach (var row in rows)
                    {
                        ApplyStockMovementHeaderPatch(row, request.Header);
                        touchedRows.Add(row.sth_Guid);
                    }
                }

                if (request.Lines.Count > 0)
                {
                    var rowsByGuid = rows.ToDictionary(row => row.sth_Guid);
                    foreach (var line in request.Lines)
                    {
                        if (!rowsByGuid.TryGetValue(line.MovementGuid, out var row))
                        {
                            throw new KeyNotFoundException($"Stock movement line was not found: {line.MovementGuid}");
                        }

                        if (ApplyStockMovementLinePatch(row, line))
                        {
                            touchedRows.Add(row.sth_Guid);
                        }
                    }
                }

                if (touchedRows.Count == 0)
                {
                    throw new ArgumentException("At least one stock movement field must be provided.", nameof(request));
                }

                foreach (var row in rows.Where(row => touchedRows.Contains(row.sth_Guid)))
                {
                    row.sth_lastup_user = updateUser;
                    row.sth_lastup_date = updatedAt;
                    row.sth_degisti = true;
                }

                await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new StockMovementDocumentUpdateResponse(
                    new MikroDocumentUpdateSummary("stok-hareketleri", touchedRows.Count, updatedAt, updateUser),
                    await MapStockMovementDocumentAsync(mikroWriteDbContext, rows, cancellationToken));
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<MikroDocumentDeleteResponse> DeleteStockMovementDocumentAsync(
        DeleteStockMovementDocumentRequest request,
        CancellationToken cancellationToken)
    {
        if (UseMikroApiForDocumentEditing())
        {
            return await DeleteStockMovementDocumentMikroApiAsync(request, cancellationToken);
        }

        EnsureMicroDocumentEditingDatabaseMode(
            "Stock movement delete requires DahiliStokHareketGuidSilV2/DahiliStokHareketSilV2 live tests before MikroApi mode can be enabled.");
        ValidateUpdateUser(request.CurrentUserWarehouseNo);
        ValidateStockMovementLookup(request.Lookup);

        var deleteUser = ResolveMikroUserNo(request.CurrentUserWarehouseNo);
        var deletedAt = DateTime.Now;
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);
            await MikroStockMovementWriteCoordinator.AcquireAsync(
                mikroWriteDbContext,
                mikroWriteBatchingOptions?.CurrentValue ?? new MikroWriteBatchingOptions(),
                cancellationToken);

            try
            {
                var rows = await CreateStockMovementQuery(mikroWriteDbContext.STOK_HAREKETLERIs, request.Lookup)
                    .OrderBy(movement => movement.sth_satirno)
                    .ThenBy(movement => movement.sth_stok_kod)
                    .ToArrayAsync(cancellationToken);

                if (rows.Length == 0)
                {
                    throw new KeyNotFoundException("Stock movement document was not found in Mikro write database.");
                }

                EnsureSingleStockMovementDocument(rows);

                if (request.HardDelete)
                {
                    var movementGuids = rows.Select(row => row.sth_Guid).ToArray();
                    await mikroWriteDbContext.STOK_HAREKETLERI_EKs
                        .Where(row => row.sthek_related_uid.HasValue && movementGuids.Contains(row.sthek_related_uid.Value))
                        .ExecuteDeleteAsync(cancellationToken);

                    // STOK_HAREKETLERI has Mikro triggers without SET NOCOUNT ON, so ExecuteDeleteAsync's
                    // ExecuteNonQuery rowcount includes trigger updates (e.g. STOK_HAREKETLERI_OZET).
                    // RemoveRange + SaveChangesAsync uses HasTrigger -> SET NOCOUNT ON + SELECT @@ROWCOUNT.
                    mikroWriteDbContext.STOK_HAREKETLERIs.RemoveRange(rows);
                }
                else
                {
                    foreach (var row in rows)
                    {
                        row.sth_iptal = true;
                        row.sth_hidden = true;
                        row.sth_degisti = true;
                        row.sth_lastup_user = deleteUser;
                        row.sth_lastup_date = deletedAt;
                    }
                }

                await SaveDocumentDeleteChangesAsync(cancellationToken);

                if (request.HardDelete)
                {
                    var remainingCount = await CreateStockMovementQuery(
                            mikroWriteDbContext.STOK_HAREKETLERIs.AsNoTracking(),
                            request.Lookup)
                        .CountAsync(cancellationToken);
                    if (remainingCount != 0)
                    {
                        throw CreateMikroDocumentChangedConflict();
                    }
                }

                await transaction.CommitAsync(cancellationToken);

                return new MikroDocumentDeleteResponse(
                    $"stok-hareketleri/{request.Lookup.DocumentSerie.Trim()}/{request.Lookup.DocumentOrderNo}",
                    rows.Length,
                    deletedAt,
                    deleteUser,
                    request.HardDelete ? "hard-delete" : "soft-delete");
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<CustomerMovementDocumentDto> GetCustomerMovementDocumentAsync(
        CustomerMovementDocumentLookupRequest request,
        CancellationToken cancellationToken)
    {
        ValidateCustomerMovementLookup(request);

        var rows = await CreateCustomerMovementQuery(
                mikroDbContext.CARI_HESAP_HAREKETLERIs.AsNoTracking(),
                request)
            .OrderBy(movement => movement.cha_satir_no)
            .ThenBy(movement => movement.cha_kod)
            .ToArrayAsync(cancellationToken);

        if (rows.Length == 0)
        {
            throw new KeyNotFoundException("Customer movement document was not found.");
        }

        EnsureSingleCustomerMovementDocument(rows);

        return await MapCustomerMovementDocumentAsync(mikroDbContext, rows, cancellationToken);
    }

    public async Task<IReadOnlyCollection<CustomerMovementDocumentDto>> FindCustomerMovementDocumentsAsync(
        CustomerMovementDocumentLookupRequest request,
        CancellationToken cancellationToken)
    {
        ValidateCustomerMovementLookup(request);

        var rows = await CreateCustomerMovementQuery(
                mikroDbContext.CARI_HESAP_HAREKETLERIs.AsNoTracking(),
                request)
            .OrderBy(movement => movement.cha_create_date)
            .ThenBy(movement => movement.cha_satir_no)
            .ThenBy(movement => movement.cha_kod)
            .ToArrayAsync(cancellationToken);

        var documents = new List<CustomerMovementDocumentDto>();
        foreach (var documentRows in GroupCustomerMovementDocuments(rows))
        {
            documents.Add(await MapCustomerMovementDocumentAsync(mikroDbContext, documentRows, cancellationToken));
        }

        return documents;
    }

    public async Task<CustomerMovementDocumentUpdateResponse> UpdateCustomerMovementDocumentAsync(
        UpdateCustomerMovementDocumentRequest request,
        CancellationToken cancellationToken)
    {
        if (UseMikroApiForDocumentEditing())
        {
            return await UpdateCustomerMovementDocumentMikroApiAsync(request, cancellationToken);
        }

        ValidateUpdateUser(request.CurrentUserWarehouseNo);
        ValidateCustomerMovementLookup(request.Lookup);
        ValidateCustomerMovementUpdate(request);

        var updateUser = ResolveMikroUserNo(request.CurrentUserWarehouseNo);
        var updatedAt = DateTime.Now;
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                var rows = await CreateCustomerMovementQuery(mikroWriteDbContext.CARI_HESAP_HAREKETLERIs, request.Lookup)
                    .OrderBy(movement => movement.cha_satir_no)
                    .ThenBy(movement => movement.cha_kod)
                    .ToArrayAsync(cancellationToken);

                if (rows.Length == 0)
                {
                    throw new KeyNotFoundException("Customer movement document was not found in Mikro write database.");
                }

                EnsureSingleCustomerMovementDocument(rows);
                await EnsureCustomerMovementReferencesExistAsync(request, cancellationToken);

                var touchedRows = new HashSet<Guid>();
                if (request.Header is not null && HasCustomerMovementHeaderPatch(request.Header))
                {
                    foreach (var row in rows)
                    {
                        ApplyCustomerMovementHeaderPatch(row, request.Header);
                        touchedRows.Add(row.cha_Guid);
                    }
                }

                if (request.Lines.Count > 0)
                {
                    var rowsByGuid = rows.ToDictionary(row => row.cha_Guid);
                    foreach (var line in request.Lines)
                    {
                        if (!rowsByGuid.TryGetValue(line.MovementGuid, out var row))
                        {
                            throw new KeyNotFoundException($"Customer movement line was not found: {line.MovementGuid}");
                        }

                        if (ApplyCustomerMovementLinePatch(row, line))
                        {
                            touchedRows.Add(row.cha_Guid);
                        }
                    }
                }

                if (touchedRows.Count == 0)
                {
                    throw new ArgumentException("At least one customer movement field must be provided.", nameof(request));
                }

                foreach (var row in rows.Where(row => touchedRows.Contains(row.cha_Guid)))
                {
                    row.cha_lastup_user = updateUser;
                    row.cha_lastup_date = updatedAt;
                    row.cha_degisti = true;
                }

                await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new CustomerMovementDocumentUpdateResponse(
                    new MikroDocumentUpdateSummary("cari-hareketleri", touchedRows.Count, updatedAt, updateUser),
                    await MapCustomerMovementDocumentAsync(mikroWriteDbContext, rows, cancellationToken));
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<MikroDocumentDeleteResponse> DeleteCustomerMovementDocumentAsync(
        DeleteCustomerMovementDocumentRequest request,
        CancellationToken cancellationToken)
    {
        if (UseMikroApiForDocumentEditing())
        {
            return await DeleteCustomerMovementDocumentMikroApiAsync(request, cancellationToken);
        }

        ValidateUpdateUser(request.CurrentUserWarehouseNo);
        ValidateCustomerMovementLookup(request.Lookup);

        var deleteUser = ResolveMikroUserNo(request.CurrentUserWarehouseNo);
        var deletedAt = DateTime.Now;
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                var rows = await CreateCustomerMovementQuery(mikroWriteDbContext.CARI_HESAP_HAREKETLERIs, request.Lookup)
                    .OrderBy(movement => movement.cha_satir_no)
                    .ThenBy(movement => movement.cha_kod)
                    .ToArrayAsync(cancellationToken);

                if (rows.Length == 0)
                {
                    throw new KeyNotFoundException("Customer movement document was not found in Mikro write database.");
                }

                EnsureSingleCustomerMovementDocument(rows);

                if (request.HardDelete)
                {
                    mikroWriteDbContext.CARI_HESAP_HAREKETLERIs.RemoveRange(rows);
                }
                else
                {
                    foreach (var row in rows)
                    {
                        row.cha_iptal = true;
                        row.cha_hidden = true;
                        row.cha_degisti = true;
                        row.cha_lastup_user = deleteUser;
                        row.cha_lastup_date = deletedAt;
                    }
                }

                await SaveDocumentDeleteChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new MikroDocumentDeleteResponse(
                    $"cari-hareketleri/{request.Lookup.DocumentSerie.Trim()}/{request.Lookup.DocumentOrderNo}",
                    rows.Length,
                    deletedAt,
                    deleteUser,
                    request.HardDelete ? "hard-delete" : "soft-delete");
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<CompanyOrderDocumentDto> GetCompanyOrderDocumentAsync(
        CompanyOrderDocumentLookupRequest request,
        CancellationToken cancellationToken)
    {
        ValidateCompanyOrderLookup(request);

        var rows = await CreateCompanyOrderQuery(
                mikroDbContext.SIPARISLERs.AsNoTracking(),
                request)
            .OrderBy(order => order.sip_satirno)
            .ThenBy(order => order.sip_stok_kod)
            .ToArrayAsync(cancellationToken);

        if (rows.Length == 0)
        {
            throw new KeyNotFoundException("Company order document was not found.");
        }

        EnsureSingleCompanyOrderDocument(rows);

        return await MapCompanyOrderDocumentAsync(mikroDbContext, rows, cancellationToken);
    }

    public async Task<IReadOnlyCollection<CompanyOrderDocumentDto>> FindCompanyOrderDocumentsAsync(
        CompanyOrderDocumentLookupRequest request,
        CancellationToken cancellationToken)
    {
        ValidateCompanyOrderLookup(request);

        var rows = await CreateCompanyOrderQuery(mikroDbContext.SIPARISLERs.AsNoTracking(), request)
            .OrderBy(order => order.sip_create_date)
            .ThenBy(order => order.sip_satirno)
            .ThenBy(order => order.sip_stok_kod)
            .ToArrayAsync(cancellationToken);

        var documents = new List<CompanyOrderDocumentDto>();
        foreach (var documentRows in GroupCompanyOrderDocuments(rows))
        {
            documents.Add(await MapCompanyOrderDocumentAsync(mikroDbContext, documentRows, cancellationToken));
        }

        return documents;
    }

    public async Task<CompanyOrderDocumentUpdateResponse> UpdateCompanyOrderDocumentAsync(
        UpdateCompanyOrderDocumentRequest request,
        CancellationToken cancellationToken)
    {
        if (UseMikroApiForDocumentEditing())
        {
            return await UpdateCompanyOrderDocumentMikroApiAsync(request, cancellationToken);
        }

        EnsureMicroDocumentEditingDatabaseMode(
            "Company order update requires SiparisDuzeltV2 payload mapping before MikroApi mode can be enabled.");
        ValidateUpdateUser(request.CurrentUserWarehouseNo);
        ValidateCompanyOrderLookup(request.Lookup);
        ValidateCompanyOrderUpdate(request);

        var updateUser = ResolveMikroUserNo(request.CurrentUserWarehouseNo);
        var updatedAt = DateTime.Now;
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                var rows = await CreateCompanyOrderQuery(mikroWriteDbContext.SIPARISLERs, request.Lookup)
                    .OrderBy(order => order.sip_satirno)
                    .ThenBy(order => order.sip_stok_kod)
                    .ToArrayAsync(cancellationToken);

                if (rows.Length == 0)
                {
                    throw new KeyNotFoundException("Company order document was not found in Mikro write database.");
                }

                EnsureSingleCompanyOrderDocument(rows);
                await EnsureCompanyOrderReferencesExistAsync(request, cancellationToken);

                var touchedRows = new HashSet<Guid>();
                if (request.Header is not null && HasCompanyOrderHeaderPatch(request.Header))
                {
                    foreach (var row in rows)
                    {
                        ApplyCompanyOrderHeaderPatch(row, request.Header);
                        touchedRows.Add(row.sip_Guid);
                    }
                }

                if (request.Lines.Count > 0)
                {
                    var rowsByGuid = rows.ToDictionary(row => row.sip_Guid);
                    foreach (var line in request.Lines)
                    {
                        if (!rowsByGuid.TryGetValue(line.OrderGuid, out var row))
                        {
                            throw new KeyNotFoundException($"Company order line was not found: {line.OrderGuid}");
                        }

                        if (ApplyCompanyOrderLinePatch(row, line))
                        {
                            touchedRows.Add(row.sip_Guid);
                        }
                    }
                }

                if (touchedRows.Count == 0)
                {
                    throw new ArgumentException("At least one company order field must be provided.", nameof(request));
                }

                foreach (var row in rows.Where(row => touchedRows.Contains(row.sip_Guid)))
                {
                    row.sip_lastup_user = updateUser;
                    row.sip_lastup_date = updatedAt;
                    row.sip_degisti = true;
                }

                await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new CompanyOrderDocumentUpdateResponse(
                    new MikroDocumentUpdateSummary("firma-siparisleri", touchedRows.Count, updatedAt, updateUser),
                    await MapCompanyOrderDocumentAsync(mikroWriteDbContext, rows, cancellationToken));
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<MikroDocumentDeleteResponse> DeleteCompanyOrderDocumentAsync(
        DeleteCompanyOrderDocumentRequest request,
        CancellationToken cancellationToken)
    {
        if (UseMikroApiForDocumentEditing())
        {
            return await DeleteCompanyOrderDocumentMikroApiAsync(request, cancellationToken);
        }

        EnsureMicroDocumentEditingDatabaseMode(
            "Company order delete requires SiparisGuidSilV2/SiparisSilV2 live tests before MikroApi mode can be enabled.");
        ValidateUpdateUser(request.CurrentUserWarehouseNo);
        ValidateCompanyOrderLookup(request.Lookup);

        var deleteUser = ResolveMikroUserNo(request.CurrentUserWarehouseNo);
        var deletedAt = DateTime.Now;
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                var rows = await CreateCompanyOrderQuery(mikroWriteDbContext.SIPARISLERs, request.Lookup)
                    .OrderBy(order => order.sip_satirno)
                    .ThenBy(order => order.sip_stok_kod)
                    .ToArrayAsync(cancellationToken);

                if (rows.Length == 0)
                {
                    throw new KeyNotFoundException("Company order document was not found in Mikro write database.");
                }

                EnsureSingleCompanyOrderDocument(rows);

                if (request.HardDelete)
                {
                    mikroWriteDbContext.SIPARISLERs.RemoveRange(rows);
                }
                else
                {
                    foreach (var row in rows)
                    {
                        row.sip_iptal = true;
                        row.sip_hidden = true;
                        row.sip_degisti = true;
                        row.sip_lastup_user = deleteUser;
                        row.sip_lastup_date = deletedAt;
                    }
                }

                await SaveDocumentDeleteChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new MikroDocumentDeleteResponse(
                    $"firma-siparisleri/{request.Lookup.DocumentSerie.Trim()}/{request.Lookup.DocumentOrderNo}",
                    rows.Length,
                    deletedAt,
                    deleteUser,
                    request.HardDelete ? "hard-delete" : "soft-delete");
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<WarehouseOrderDocumentDto> GetWarehouseOrderDocumentAsync(
        WarehouseOrderDocumentLookupRequest request,
        CancellationToken cancellationToken)
    {
        ValidateWarehouseOrderLookup(request);

        var rows = await CreateWarehouseOrderQuery(
                mikroDbContext.DEPOLAR_ARASI_SIPARISLERs.AsNoTracking(),
                request)
            .OrderBy(order => order.ssip_satirno)
            .ThenBy(order => order.ssip_stok_kod)
            .ToArrayAsync(cancellationToken);

        if (rows.Length == 0)
        {
            throw new KeyNotFoundException("Warehouse order document was not found.");
        }

        EnsureSingleWarehouseOrderDocument(rows);

        return await MapWarehouseOrderDocumentAsync(mikroDbContext, rows, cancellationToken);
    }

    public async Task<IReadOnlyCollection<WarehouseOrderDocumentDto>> FindWarehouseOrderDocumentsAsync(
        WarehouseOrderDocumentLookupRequest request,
        CancellationToken cancellationToken)
    {
        ValidateWarehouseOrderLookup(request);

        var rows = await CreateWarehouseOrderQuery(
                mikroDbContext.DEPOLAR_ARASI_SIPARISLERs.AsNoTracking(),
                request)
            .OrderBy(order => order.ssip_create_date)
            .ThenBy(order => order.ssip_satirno)
            .ThenBy(order => order.ssip_stok_kod)
            .ToArrayAsync(cancellationToken);

        var documents = new List<WarehouseOrderDocumentDto>();
        foreach (var documentRows in GroupWarehouseOrderDocuments(rows))
        {
            documents.Add(await MapWarehouseOrderDocumentAsync(mikroDbContext, documentRows, cancellationToken));
        }

        return documents;
    }

    public async Task<WarehouseOrderDocumentUpdateResponse> UpdateWarehouseOrderDocumentAsync(
        UpdateWarehouseOrderDocumentRequest request,
        CancellationToken cancellationToken)
    {
        if (UseMikroApiForDocumentEditing())
        {
            return await UpdateWarehouseOrderDocumentMikroApiAsync(request, cancellationToken);
        }

        EnsureMicroDocumentEditingDatabaseMode(
            "Warehouse order update requires DepolarArasiSiparisDuzeltV2 payload mapping before MikroApi mode can be enabled.");
        ValidateUpdateUser(request.CurrentUserWarehouseNo);
        ValidateWarehouseOrderLookup(request.Lookup);
        ValidateWarehouseOrderUpdate(request);

        var updateUser = ResolveMikroUserNo(request.CurrentUserWarehouseNo);
        var updatedAt = DateTime.Now;
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                var rows = await CreateWarehouseOrderQuery(mikroWriteDbContext.DEPOLAR_ARASI_SIPARISLERs, request.Lookup)
                    .OrderBy(order => order.ssip_satirno)
                    .ThenBy(order => order.ssip_stok_kod)
                    .ToArrayAsync(cancellationToken);

                if (rows.Length == 0)
                {
                    throw new KeyNotFoundException("Warehouse order document was not found in Mikro write database.");
                }

                EnsureSingleWarehouseOrderDocument(rows);
                await EnsureWarehouseOrderReferencesExistAsync(request, cancellationToken);

                var touchedRows = new HashSet<Guid>();
                if (request.Header is not null && HasWarehouseOrderHeaderPatch(request.Header))
                {
                    foreach (var row in rows)
                    {
                        ApplyWarehouseOrderHeaderPatch(row, request.Header);
                        touchedRows.Add(row.ssip_Guid);
                    }
                }

                if (request.Lines.Count > 0)
                {
                    var rowsByGuid = rows.ToDictionary(row => row.ssip_Guid);
                    foreach (var line in request.Lines)
                    {
                        if (!rowsByGuid.TryGetValue(line.OrderGuid, out var row))
                        {
                            throw new KeyNotFoundException($"Warehouse order line was not found: {line.OrderGuid}");
                        }

                        if (ApplyWarehouseOrderLinePatch(row, line))
                        {
                            touchedRows.Add(row.ssip_Guid);
                        }
                    }
                }

                if (touchedRows.Count == 0)
                {
                    throw new ArgumentException("At least one warehouse order field must be provided.", nameof(request));
                }

                foreach (var row in rows.Where(row => touchedRows.Contains(row.ssip_Guid)))
                {
                    row.ssip_lastup_user = updateUser;
                    row.ssip_lastup_date = updatedAt;
                    row.ssip_degisti = true;
                }

                await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new WarehouseOrderDocumentUpdateResponse(
                    new MikroDocumentUpdateSummary("depo-siparisleri", touchedRows.Count, updatedAt, updateUser),
                    await MapWarehouseOrderDocumentAsync(mikroWriteDbContext, rows, cancellationToken));
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<MikroDocumentDeleteResponse> DeleteWarehouseOrderDocumentAsync(
        DeleteWarehouseOrderDocumentRequest request,
        CancellationToken cancellationToken)
    {
        if (UseMikroApiForDocumentEditing())
        {
            return await DeleteWarehouseOrderDocumentMikroApiAsync(request, cancellationToken);
        }

        EnsureMicroDocumentEditingDatabaseMode(
            "Warehouse order delete requires DepolarArasiSiparisGuidSilV2/DepolarArasiSiparisSilV2 live tests before MikroApi mode can be enabled.");
        ValidateUpdateUser(request.CurrentUserWarehouseNo);
        ValidateWarehouseOrderLookup(request.Lookup);

        var deleteUser = ResolveMikroUserNo(request.CurrentUserWarehouseNo);
        var deletedAt = DateTime.Now;
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                var rows = await CreateWarehouseOrderQuery(mikroWriteDbContext.DEPOLAR_ARASI_SIPARISLERs, request.Lookup)
                    .OrderBy(order => order.ssip_satirno)
                    .ThenBy(order => order.ssip_stok_kod)
                    .ToArrayAsync(cancellationToken);

                if (rows.Length == 0)
                {
                    throw new KeyNotFoundException("Warehouse order document was not found in Mikro write database.");
                }

                EnsureSingleWarehouseOrderDocument(rows);

                if (request.HardDelete)
                {
                    mikroWriteDbContext.DEPOLAR_ARASI_SIPARISLERs.RemoveRange(rows);
                }
                else
                {
                    foreach (var row in rows)
                    {
                        row.ssip_iptal = true;
                        row.ssip_hidden = true;
                        row.ssip_degisti = true;
                        row.ssip_lastup_user = deleteUser;
                        row.ssip_lastup_date = deletedAt;
                    }
                }

                await SaveDocumentDeleteChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new MikroDocumentDeleteResponse(
                    $"depo-siparisleri/{request.Lookup.DocumentSerie.Trim()}/{request.Lookup.DocumentOrderNo}",
                    rows.Length,
                    deletedAt,
                    deleteUser,
                    request.HardDelete ? "hard-delete" : "soft-delete");
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<InventoryCountDocumentDto> GetInventoryCountDocumentAsync(
        InventoryCountDocumentLookupRequest request,
        CancellationToken cancellationToken)
    {
        ValidateInventoryCountLookup(request);

        var rows = await CreateInventoryCountQuery(
                mikroDbContext.SAYIM_SONUCLARIs.AsNoTracking(),
                request)
            .OrderBy(result => result.sym_satirno)
            .ThenBy(result => result.sym_Stokkodu)
            .ToArrayAsync(cancellationToken);

        if (rows.Length == 0)
        {
            throw new KeyNotFoundException("Inventory count document was not found.");
        }

        EnsureSingleInventoryCountDocument(rows);

        return await MapInventoryCountDocumentAsync(mikroDbContext, rows, cancellationToken);
    }

    public async Task<IReadOnlyCollection<InventoryCountDocumentDto>> FindInventoryCountDocumentsAsync(
        InventoryCountDocumentSearchRequest request,
        CancellationToken cancellationToken)
    {
        ValidateInventoryCountSearch(request);

        var rows = await CreateInventoryCountSearchQuery(
                mikroDbContext.SAYIM_SONUCLARIs.AsNoTracking(),
                request)
            .OrderBy(result => result.sym_tarihi)
            .ThenBy(result => result.sym_depono)
            .ThenBy(result => result.sym_satirno)
            .ThenBy(result => result.sym_Stokkodu)
            .ToArrayAsync(cancellationToken);

        var documents = new List<InventoryCountDocumentDto>();
        foreach (var documentRows in GroupInventoryCountDocuments(rows))
        {
            documents.Add(await MapInventoryCountDocumentAsync(
                mikroDbContext,
                documentRows,
                cancellationToken));
        }

        return documents
            .OrderByDescending(document => document.Header.DocumentDate)
            .ThenBy(document => document.Header.WarehouseNo)
            .ToArray();
    }

    public async Task<InventoryCountDocumentUpdateResponse> UpdateInventoryCountDocumentAsync(
        UpdateInventoryCountDocumentRequest request,
        CancellationToken cancellationToken)
    {
        if (UseMikroApiForDocumentEditing())
        {
            return await UpdateInventoryCountDocumentMikroApiAsync(request, cancellationToken);
        }

        ValidateUpdateUser(request.CurrentUserWarehouseNo);
        ValidateInventoryCountLookup(request.Lookup);
        ValidateInventoryCountUpdate(request);

        var updateUser = ResolveMikroUserNo(request.CurrentUserWarehouseNo);
        var updatedAt = DateTime.Now;
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                var rows = await CreateInventoryCountQuery(mikroWriteDbContext.SAYIM_SONUCLARIs, request.Lookup)
                    .OrderBy(result => result.sym_satirno)
                    .ThenBy(result => result.sym_Stokkodu)
                    .ToArrayAsync(cancellationToken);

                if (rows.Length == 0)
                {
                    throw new KeyNotFoundException("Inventory count document was not found in Mikro write database.");
                }

                EnsureSingleInventoryCountDocument(rows);
                EnsureInventoryCountRowsAreEditable(rows);
                await EnsureInventoryCountReferencesExistAsync(request, cancellationToken);

                var touchedRows = new HashSet<Guid>();
                if (request.Header is not null && HasInventoryCountHeaderPatch(request.Header))
                {
                    foreach (var row in rows)
                    {
                        ApplyInventoryCountHeaderPatch(row, request.Header);
                        touchedRows.Add(row.sym_Guid);
                    }
                }

                if (request.Lines.Count > 0)
                {
                    var rowsByGuid = rows.ToDictionary(row => row.sym_Guid);
                    foreach (var line in request.Lines)
                    {
                        if (!rowsByGuid.TryGetValue(line.CountGuid, out var row))
                        {
                            throw new KeyNotFoundException($"Inventory count line was not found: {line.CountGuid}");
                        }

                        if (ApplyInventoryCountLinePatch(row, line))
                        {
                            touchedRows.Add(row.sym_Guid);
                        }
                    }
                }

                if (touchedRows.Count == 0)
                {
                    throw new ArgumentException("At least one inventory count field must be provided.", nameof(request));
                }

                foreach (var row in rows.Where(row => touchedRows.Contains(row.sym_Guid)))
                {
                    row.sym_lastup_user = updateUser;
                    row.sym_lastup_date = updatedAt;
                    row.sym_degisti = true;
                }

                await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new InventoryCountDocumentUpdateResponse(
                    new MikroDocumentUpdateSummary("sayim-sonuclari", touchedRows.Count, updatedAt, updateUser),
                    await MapInventoryCountDocumentAsync(mikroWriteDbContext, rows, cancellationToken));
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<BanknoteTrackDto> GetBanknoteTrackAsync(
        BanknoteTrackEditingLookupRequest request,
        CancellationToken cancellationToken)
    {
        ValidateBanknoteTrackLookup(request);

        var entity = await CreateBanknoteTrackQuery(
                mikroDbContext.BanknoteTracks.AsNoTracking(),
                request)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Banknote track was not found.");

        return await MapBanknoteTrackAsync(mikroDbContext, entity, cancellationToken);
    }

    public async Task<BanknoteTrackUpdateResponse> UpdateBanknoteTrackAsync(
        UpdateBanknoteTrackDocumentRequest request,
        CancellationToken cancellationToken)
    {
        ValidateUpdateUser(request.CurrentUserWarehouseNo);
        ValidateBanknoteTrackLookup(request.Lookup);
        ValidateBanknoteTrackUpdate(request);

        var updateUser = ResolveMikroUserNo(request.CurrentUserWarehouseNo);
        var updatedAt = DateTime.Now;
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                var entity = await CreateBanknoteTrackQuery(mikroWriteDbContext.BanknoteTracks, request.Lookup)
                    .FirstOrDefaultAsync(cancellationToken)
                    ?? throw new KeyNotFoundException("Banknote track was not found in Mikro write database.");

                var targetWarehouseNo = request.Patch.WarehouseNo ?? entity.WarehouseNo;
                var targetDate = (request.Patch.BanknoteTrackDate ?? entity.BanknoteTrackDate).Date;
                await EnsureWarehouseNosExistAsync([targetWarehouseNo], cancellationToken);

                var duplicateExists = await mikroWriteDbContext.BanknoteTracks
                    .AsNoTracking()
                    .AnyAsync(item =>
                        item.Id != entity.Id &&
                        item.WarehouseNo == targetWarehouseNo &&
                        item.BanknoteTrackDate >= targetDate &&
                        item.BanknoteTrackDate < targetDate.AddDays(1),
                        cancellationToken);
                if (duplicateExists)
                {
                    throw new InvalidOperationException(
                        "Another banknote track already exists for the target warehouse and date.");
                }

                var changed = ApplyBanknoteTrackPatch(entity, request.Patch);
                if (!changed)
                {
                    throw new ArgumentException("At least one banknote track field must be provided.", nameof(request.Patch));
                }

                await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new BanknoteTrackUpdateResponse(
                    new MikroDocumentUpdateSummary("banknot-takipleri", 1, updatedAt, updateUser),
                    await MapBanknoteTrackAsync(mikroWriteDbContext, entity, cancellationToken));
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public async Task<MikroDocumentDeleteResponse> DeleteBanknoteTrackAsync(
        DeleteBanknoteTrackDocumentRequest request,
        CancellationToken cancellationToken)
    {
        ValidateUpdateUser(request.CurrentUserWarehouseNo);
        ValidateBanknoteTrackLookup(request.Lookup);

        var deleteUser = ResolveMikroUserNo(request.CurrentUserWarehouseNo);
        var deletedAt = DateTime.Now;
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                var entity = await CreateBanknoteTrackQuery(mikroWriteDbContext.BanknoteTracks, request.Lookup)
                    .FirstOrDefaultAsync(cancellationToken)
                    ?? throw new KeyNotFoundException("Banknote track was not found in Mikro write database.");

                mikroWriteDbContext.BanknoteTracks.Remove(entity);

                await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new MikroDocumentDeleteResponse(
                    $"banknot-takipleri/{request.Lookup.BanknoteTrackId}",
                    1,
                    deletedAt,
                    deleteUser,
                    "hard-delete");
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    private IQueryable<STOK_HAREKETLERI> CreateStockMovementQuery(
        IQueryable<STOK_HAREKETLERI> source,
        StockMovementDocumentLookupRequest request)
    {
        var documentSerie = request.DocumentSerie.Trim();
        var query = source.Where(movement =>
            movement.sth_iptal != true &&
            movement.sth_evrakno_seri == documentSerie &&
            movement.sth_evrakno_sira == request.DocumentOrderNo);

        if (request.DocumentType.HasValue)
        {
            query = query.Where(movement => movement.sth_evraktip == request.DocumentType);
        }

        if (request.MovementType.HasValue)
        {
            query = query.Where(movement => movement.sth_tip == request.MovementType);
        }

        if (request.MovementKind.HasValue)
        {
            query = query.Where(movement => movement.sth_cins == request.MovementKind);
        }

        if (request.NormalReturn.HasValue)
        {
            query = query.Where(movement => movement.sth_normal_iade == request.NormalReturn);
        }

        if (request.WarehouseNo.HasValue)
        {
            var warehouseNo = request.WarehouseNo.Value;
            query = query.Where(movement =>
                movement.sth_giris_depo_no == warehouseNo ||
                movement.sth_cikis_depo_no == warehouseNo);
        }

        if (request.InputWarehouseNo.HasValue)
        {
            query = query.Where(movement => movement.sth_giris_depo_no == request.InputWarehouseNo.Value);
        }

        if (request.OutputWarehouseNo.HasValue)
        {
            query = query.Where(movement => movement.sth_cikis_depo_no == request.OutputWarehouseNo.Value);
        }

        return query;
    }

    private static IQueryable<BanknoteTrackEntity> CreateBanknoteTrackQuery(
        IQueryable<BanknoteTrackEntity> source,
        BanknoteTrackEditingLookupRequest request) =>
        source.Where(item =>
            item.Id == request.BanknoteTrackId &&
            (request.WarehouseNo == 1 || item.WarehouseNo == request.WarehouseNo));

    private IQueryable<CARI_HESAP_HAREKETLERI> CreateCustomerMovementQuery(
        IQueryable<CARI_HESAP_HAREKETLERI> source,
        CustomerMovementDocumentLookupRequest request)
    {
        var documentSerie = request.DocumentSerie.Trim();
        var query = source.Where(movement =>
            movement.cha_iptal != true &&
            movement.cha_evrakno_seri == documentSerie &&
            movement.cha_evrakno_sira == request.DocumentOrderNo);

        if (request.DocumentType.HasValue)
        {
            query = query.Where(movement => movement.cha_evrak_tip == request.DocumentType);
        }

        if (request.MovementType.HasValue)
        {
            query = query.Where(movement => movement.cha_tip == request.MovementType);
        }

        if (request.MovementKind.HasValue)
        {
            query = query.Where(movement => movement.cha_cinsi == request.MovementKind);
        }

        if (request.NormalReturn.HasValue)
        {
            query = query.Where(movement => movement.cha_normal_Iade == request.NormalReturn);
        }

        if (!string.IsNullOrWhiteSpace(request.CustomerCode))
        {
            var customerCode = request.CustomerCode.Trim();
            query = query.Where(movement =>
                movement.cha_kod == customerCode ||
                movement.cha_ciro_cari_kodu == customerCode);
        }

        return query;
    }

    private static IQueryable<SAYIM_SONUCLARI> CreateInventoryCountQuery(
        IQueryable<SAYIM_SONUCLARI> source,
        InventoryCountDocumentLookupRequest request)
    {
        var documentDate = request.DocumentDate.Date;
        var documentDateExclusive = documentDate.AddDays(1);

        return source.Where(result =>
            result.sym_iptal != true &&
            result.sym_depono == request.WarehouseNo &&
            result.sym_evrakno == request.DocumentNo &&
            result.sym_tarihi.HasValue &&
            result.sym_tarihi.Value >= documentDate &&
            result.sym_tarihi.Value < documentDateExclusive);
    }

    private static IQueryable<SAYIM_SONUCLARI> CreateInventoryCountSearchQuery(
        IQueryable<SAYIM_SONUCLARI> source,
        InventoryCountDocumentSearchRequest request)
    {
        var query = source.Where(result =>
            result.sym_iptal != true &&
            result.sym_evrakno == request.DocumentNo);

        if (request.WarehouseNo.HasValue)
        {
            query = query.Where(result => result.sym_depono == request.WarehouseNo.Value);
        }

        if (request.DocumentDate.HasValue)
        {
            var documentDate = request.DocumentDate.Value.Date;
            var documentDateExclusive = documentDate.AddDays(1);
            query = query.Where(result =>
                result.sym_tarihi.HasValue &&
                result.sym_tarihi.Value >= documentDate &&
                result.sym_tarihi.Value < documentDateExclusive);
        }

        return query;
    }

    internal static IEnumerable<IReadOnlyCollection<SAYIM_SONUCLARI>> GroupInventoryCountDocuments(
        IReadOnlyCollection<SAYIM_SONUCLARI> rows) =>
        rows
            .GroupBy(row => (
                WarehouseNo: row.sym_depono ?? 0,
                DocumentNo: row.sym_evrakno ?? 0,
                Date: row.sym_tarihi?.Date ?? DateTime.MinValue))
            .Select(group => (IReadOnlyCollection<SAYIM_SONUCLARI>)group.ToArray());

    private IQueryable<SIPARISLER> CreateCompanyOrderQuery(
        IQueryable<SIPARISLER> source,
        CompanyOrderDocumentLookupRequest request)
    {
        var documentSerie = request.DocumentSerie.Trim();
        var query = source.Where(order =>
            order.sip_iptal != true &&
            order.sip_evrakno_seri == documentSerie &&
            order.sip_evrakno_sira == request.DocumentOrderNo);

        if (request.OrderType.HasValue)
        {
            query = query.Where(order => order.sip_tip == request.OrderType);
        }

        if (request.OrderKind.HasValue)
        {
            query = query.Where(order => order.sip_cins == request.OrderKind);
        }

        if (request.WarehouseNo.HasValue)
        {
            query = query.Where(order => order.sip_depono == request.WarehouseNo.Value);
        }

        if (!string.IsNullOrWhiteSpace(request.CustomerCode))
        {
            var customerCode = request.CustomerCode.Trim();
            query = query.Where(order => order.sip_musteri_kod == customerCode);
        }

        return query;
    }

    private IQueryable<DEPOLAR_ARASI_SIPARISLER> CreateWarehouseOrderQuery(
        IQueryable<DEPOLAR_ARASI_SIPARISLER> source,
        WarehouseOrderDocumentLookupRequest request)
    {
        var documentSerie = request.DocumentSerie.Trim();
        var query = source.Where(order =>
            order.ssip_iptal != true &&
            order.ssip_evrakno_seri == documentSerie &&
            order.ssip_evrakno_sira == request.DocumentOrderNo);

        if (request.WarehouseNo.HasValue)
        {
            var warehouseNo = request.WarehouseNo.Value;
            query = query.Where(order =>
                order.ssip_girdepo == warehouseNo ||
                order.ssip_cikdepo == warehouseNo);
        }

        if (request.InWarehouseNo.HasValue)
        {
            query = query.Where(order => order.ssip_girdepo == request.InWarehouseNo.Value);
        }

        if (request.OutWarehouseNo.HasValue)
        {
            query = query.Where(order => order.ssip_cikdepo == request.OutWarehouseNo.Value);
        }

        return query;
    }

    private async Task<StockMovementDocumentDto> MapStockMovementDocumentAsync(
        MikroDbContext lookupContext,
        IReadOnlyCollection<STOK_HAREKETLERI> rows,
        CancellationToken cancellationToken)
    {
        var stockCodes = rows
            .Select(row => row.sth_stok_kod)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var customerCodes = rows
            .Select(row => row.sth_cari_kodu)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var warehouseNos = rows
            .SelectMany(row => new[]
            {
                row.sth_giris_depo_no,
                row.sth_cikis_depo_no,
                row.sth_nakliyedeposu
            })
            .Where(value => value.HasValue && value.Value > 0)
            .Select(value => value!.Value)
            .Distinct()
            .ToArray();

        var stocks = await LoadStocksAsync(lookupContext, stockCodes, cancellationToken);
        var customers = await LoadCustomersAsync(lookupContext, customerCodes, cancellationToken);
        var warehouses = await LoadWarehousesAsync(lookupContext, warehouseNos, cancellationToken);
        var first = rows.First();

        var lines = rows
            .OrderBy(row => row.sth_satirno)
            .ThenBy(row => row.sth_stok_kod)
            .Select(row =>
            {
                var stock = ResolveStock(stocks, row.sth_stok_kod);
                var unitPointer = NormalizeUnitPointer(row.sth_birim_pntr);
                var quantity = row.sth_miktar ?? 0d;
                var amount = row.sth_tutar ?? 0d;

                return new StockMovementDocumentLineDto(
                    row.sth_Guid,
                    row.sth_satirno ?? 0,
                    row.sth_malkbl_sevk_tarihi,
                    row.sth_stok_kod ?? string.Empty,
                    stock?.sto_isim ?? string.Empty,
                    unitPointer,
                    ResolveUnitName(unitPointer, stock),
                    quantity,
                    row.sth_miktar2 ?? 0d,
                    quantity == 0d ? 0d : amount / quantity,
                    amount,
                    row.sth_iskonto1 ?? 0d,
                    row.sth_iskonto2 ?? 0d,
                    row.sth_iskonto3 ?? 0d,
                    row.sth_iskonto4 ?? 0d,
                    row.sth_iskonto5 ?? 0d,
                    row.sth_iskonto6 ?? 0d,
                    row.sth_masraf1 ?? 0d,
                    row.sth_masraf2 ?? 0d,
                    row.sth_masraf3 ?? 0d,
                    row.sth_masraf4 ?? 0d,
                    row.sth_masraf_vergi_pntr ?? 0,
                    row.sth_masraf_vergi ?? 0d,
                    row.sth_vergi_pntr ?? 0,
                    row.sth_vergi ?? 0d,
                    row.sth_netagirlik ?? 0d,
                    row.sth_brutagirlik ?? 0d,
                    row.sth_aciklama ?? string.Empty,
                    row.sth_special1 ?? string.Empty,
                    row.sth_special2 ?? string.Empty,
                    row.sth_special3 ?? string.Empty,
                    row.sth_parti_kodu ?? string.Empty,
                    row.sth_lot_no ?? 0,
                    row.sth_proje_kodu ?? string.Empty,
                    row.sth_cari_srm_merkezi ?? string.Empty,
                    row.sth_stok_srm_merkezi ?? string.Empty,
                    row.sth_giris_depo_no ?? 0,
                    row.sth_cikis_depo_no ?? 0,
                    row.sth_lastup_date);
            })
            .ToArray();

        var customer = ResolveCustomer(customers, first.sth_cari_kodu);
        var inputWarehouseName = ResolveWarehouseName(warehouses, first.sth_giris_depo_no);
        var outputWarehouseName = ResolveWarehouseName(warehouses, first.sth_cikis_depo_no);
        var shippingWarehouseName = ResolveWarehouseName(warehouses, first.sth_nakliyedeposu);

        var header = new StockMovementDocumentHeaderDto(
            first.sth_evrakno_seri ?? string.Empty,
            first.sth_evrakno_sira ?? 0,
            first.sth_evraktip ?? 0,
            rows.Select(row => row.sth_tip ?? 0).Distinct().OrderBy(value => value).ToArray(),
            first.sth_cins ?? 0,
            first.sth_normal_iade ?? 0,
            first.sth_tarih,
            first.sth_belge_tarih,
            first.sth_malkbl_sevk_tarihi,
            first.sth_belge_no ?? string.Empty,
            first.sth_cari_kodu ?? string.Empty,
            BuildCustomerTitle(customer),
            first.sth_giris_depo_no ?? 0,
            inputWarehouseName,
            first.sth_cikis_depo_no ?? 0,
            outputWarehouseName,
            first.sth_nakliyedeposu ?? 0,
            shippingWarehouseName,
            first.sth_aciklama ?? string.Empty,
            first.sth_HareketGrupKodu1 ?? string.Empty,
            first.sth_HareketGrupKodu2 ?? string.Empty,
            first.sth_HareketGrupKodu3 ?? string.Empty,
            first.sth_cari_srm_merkezi ?? string.Empty,
            first.sth_stok_srm_merkezi ?? string.Empty,
            first.sth_proje_kodu ?? string.Empty,
            lines.Length,
            lines.Sum(line => line.Quantity),
            lines.Sum(line => line.Amount),
            rows.Min(row => row.sth_create_date),
            rows.Max(row => row.sth_lastup_date),
            ResolveStockDocumentTypeName(first.sth_evraktip ?? 0, first.sth_normal_iade ?? 0),
            rows.Select(row => row.sth_tip ?? 0).Distinct().OrderBy(value => value).Select(ResolveStockMovementTypeName).ToArray(),
            ResolveStockMovementKindName(first.sth_cins ?? 0),
            ResolveNormalReturnName(first.sth_normal_iade ?? 0));

        return new StockMovementDocumentDto(header, lines);
    }

    private async Task<InventoryCountDocumentDto> MapInventoryCountDocumentAsync(
        MikroDbContext lookupContext,
        IReadOnlyCollection<SAYIM_SONUCLARI> rows,
        CancellationToken cancellationToken)
    {
        var stockCodes = rows
            .Select(row => row.sym_Stokkodu)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var warehouseNos = rows
            .Select(row => row.sym_depono)
            .Where(value => value.HasValue && value.Value > 0)
            .Select(value => value!.Value)
            .Distinct()
            .ToArray();

        var stocks = await LoadStocksAsync(lookupContext, stockCodes, cancellationToken);
        var warehouses = await LoadWarehousesAsync(lookupContext, warehouseNos, cancellationToken);
        var first = rows.First();

        var lines = rows
            .OrderBy(row => row.sym_satirno)
            .ThenBy(row => row.sym_Stokkodu)
            .Select(row =>
            {
                var stock = ResolveStock(stocks, row.sym_Stokkodu);
                var unitPointer = NormalizeUnitPointer(row.sym_birim_pntr);

                return new InventoryCountDocumentLineDto(
                    row.sym_Guid,
                    row.sym_satirno ?? 0,
                    row.sym_Stokkodu ?? string.Empty,
                    stock?.sto_isim ?? string.Empty,
                    row.sym_barkod ?? string.Empty,
                    unitPointer,
                    ResolveUnitName(unitPointer, stock),
                    row.sym_miktar1 ?? 0d,
                    row.sym_miktar2 ?? 0d,
                    row.sym_miktar3 ?? 0d,
                    row.sym_miktar4 ?? 0d,
                    row.sym_miktar5 ?? 0d,
                    row.sym_reyonkodu ?? string.Empty,
                    row.sym_koridorkodu ?? string.Empty,
                    row.sym_rafkodu ?? string.Empty,
                    row.sym_parti_kodu ?? string.Empty,
                    row.sym_lot_no ?? 0,
                    row.sym_serino ?? string.Empty,
                    row.sym_special1 ?? string.Empty,
                    row.sym_special2 ?? string.Empty,
                    row.sym_special3 ?? string.Empty,
                    row.sym_lastup_date);
            })
            .ToArray();

        var header = new InventoryCountDocumentHeaderDto(
            first.sym_tarihi,
            rows.Min(row => row.sym_create_date),
            first.sym_evrakno ?? 0,
            first.sym_depono ?? 0,
            ResolveWarehouseName(warehouses, first.sym_depono),
            first.sym_parti_kodu ?? string.Empty,
            lines.Length,
            lines.Sum(line => line.Quantity1),
            rows.Max(row => row.sym_lastup_date));

        return new InventoryCountDocumentDto(header, lines);
    }

    private async Task<CustomerMovementDocumentDto> MapCustomerMovementDocumentAsync(
        MikroDbContext lookupContext,
        IReadOnlyCollection<CARI_HESAP_HAREKETLERI> rows,
        CancellationToken cancellationToken)
    {
        var customerCodes = rows
            .SelectMany(row => new[] { row.cha_kod, row.cha_ciro_cari_kodu })
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var customers = await LoadCustomersAsync(lookupContext, customerCodes, cancellationToken);
        var first = rows.First();

        var lines = rows
            .OrderBy(row => row.cha_satir_no)
            .ThenBy(row => row.cha_kod)
            .Select(row =>
            {
                var customer = ResolveCustomer(customers, row.cha_kod);

                return new CustomerMovementDocumentLineDto(
                    row.cha_Guid,
                    row.cha_satir_no ?? 0,
                    row.cha_kod ?? string.Empty,
                    row.cha_ciro_cari_kodu ?? string.Empty,
                    BuildCustomerTitle(customer),
                    row.cha_tip ?? 0,
                    row.cha_cinsi ?? 0,
                    row.cha_normal_Iade ?? 0,
                    row.cha_miktari ?? 0d,
                    row.cha_meblag ?? 0d,
                    row.cha_aratoplam ?? 0d,
                    row.cha_vade ?? 0,
                    row.cha_ft_iskonto1 ?? 0d,
                    row.cha_ft_iskonto2 ?? 0d,
                    row.cha_ft_iskonto3 ?? 0d,
                    row.cha_ft_iskonto4 ?? 0d,
                    row.cha_ft_iskonto5 ?? 0d,
                    row.cha_ft_iskonto6 ?? 0d,
                    row.cha_ft_masraf1 ?? 0d,
                    row.cha_ft_masraf2 ?? 0d,
                    row.cha_ft_masraf3 ?? 0d,
                    row.cha_ft_masraf4 ?? 0d,
                    row.cha_vergi1 ?? 0d,
                    row.cha_vergi2 ?? 0d,
                    row.cha_vergi3 ?? 0d,
                    row.cha_vergi4 ?? 0d,
                    row.cha_vergi5 ?? 0d,
                    row.cha_aciklama ?? string.Empty,
                    row.cha_special1 ?? string.Empty,
                    row.cha_special2 ?? string.Empty,
                    row.cha_special3 ?? string.Empty,
                    row.cha_satici_kodu ?? string.Empty,
                    row.cha_projekodu ?? string.Empty,
                    row.cha_srmrkkodu ?? string.Empty,
                    row.cha_lastup_date,
                    ResolveCustomerMovementTypeName(row.cha_tip ?? 0),
                    ResolveCustomerMovementKindName(row.cha_cinsi ?? 0),
                    ResolveNormalReturnName(row.cha_normal_Iade ?? 0));
            })
            .ToArray();

        var firstCustomer = ResolveCustomer(customers, first.cha_kod);
        var header = new CustomerMovementDocumentHeaderDto(
            first.cha_evrakno_seri ?? string.Empty,
            first.cha_evrakno_sira ?? 0,
            first.cha_evrak_tip ?? 0,
            rows.Select(row => row.cha_tip ?? 0).Distinct().OrderBy(value => value).ToArray(),
            first.cha_cinsi ?? 0,
            first.cha_normal_Iade ?? 0,
            first.cha_tarihi,
            first.cha_belge_tarih,
            first.cha_belge_no ?? string.Empty,
            first.cha_kod ?? string.Empty,
            first.cha_ciro_cari_kodu ?? string.Empty,
            BuildCustomerTitle(firstCustomer),
            first.cha_aciklama ?? string.Empty,
            first.cha_satici_kodu ?? string.Empty,
            first.cha_projekodu ?? string.Empty,
            first.cha_srmrkkodu ?? string.Empty,
            lines.Length,
            lines.Sum(line => line.Quantity),
            lines.Sum(line => line.Amount),
            lines.Sum(line => line.SubAmount),
            rows.Min(row => row.cha_create_date),
            rows.Max(row => row.cha_lastup_date),
            ResolveCustomerDocumentTypeName(first.cha_evrak_tip ?? 0),
            rows.Select(row => row.cha_tip ?? 0).Distinct().OrderBy(value => value).Select(ResolveCustomerMovementTypeName).ToArray(),
            ResolveCustomerMovementKindName(first.cha_cinsi ?? 0),
            ResolveNormalReturnName(first.cha_normal_Iade ?? 0));

        return new CustomerMovementDocumentDto(header, lines);
    }

    private async Task<CompanyOrderDocumentDto> MapCompanyOrderDocumentAsync(
        MikroDbContext lookupContext,
        IReadOnlyCollection<SIPARISLER> rows,
        CancellationToken cancellationToken)
    {
        var stockCodes = rows
            .Select(row => row.sip_stok_kod)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var customerCodes = rows
            .Select(row => row.sip_musteri_kod)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var warehouseNos = rows
            .Select(row => row.sip_depono)
            .Where(value => value.HasValue && value.Value > 0)
            .Select(value => value!.Value)
            .Distinct()
            .ToArray();

        var stocks = await LoadStocksAsync(lookupContext, stockCodes, cancellationToken);
        var customers = await LoadCustomersAsync(lookupContext, customerCodes, cancellationToken);
        var warehouses = await LoadWarehousesAsync(lookupContext, warehouseNos, cancellationToken);
        var first = rows.First();

        var lines = rows
            .OrderBy(row => row.sip_satirno)
            .ThenBy(row => row.sip_stok_kod)
            .Select(row =>
            {
                var stock = ResolveStock(stocks, row.sip_stok_kod);
                var unitPointer = NormalizeUnitPointer(row.sip_birim_pntr);
                var quantity = row.sip_miktar ?? 0d;
                var deliveredQuantity = row.sip_teslim_miktar ?? 0d;
                var amount = row.sip_tutar ?? 0d;

                return new CompanyOrderDocumentLineDto(
                    row.sip_Guid,
                    row.sip_satirno ?? 0,
                    row.sip_teslim_tarih,
                    row.sip_stok_kod ?? string.Empty,
                    stock?.sto_isim ?? string.Empty,
                    unitPointer,
                    ResolveUnitName(unitPointer, stock),
                    quantity,
                    deliveredQuantity,
                    Math.Max(0d, quantity - deliveredQuantity),
                    row.sip_b_fiyat ?? (quantity == 0d ? 0d : amount / quantity),
                    amount,
                    row.sip_fiyat_liste_no ?? 0,
                    row.sip_gecerlilik_tarihi,
                    row.sip_rezervasyon_miktari ?? 0d,
                    row.sip_rezerveden_teslim_edilen ?? 0d,
                    row.sip_iskonto_1 ?? 0d,
                    row.sip_iskonto_2 ?? 0d,
                    row.sip_iskonto_3 ?? 0d,
                    row.sip_iskonto_4 ?? 0d,
                    row.sip_iskonto_5 ?? 0d,
                    row.sip_iskonto_6 ?? 0d,
                    row.sip_masraf_1 ?? 0d,
                    row.sip_masraf_2 ?? 0d,
                    row.sip_masraf_3 ?? 0d,
                    row.sip_masraf_4 ?? 0d,
                    row.sip_vergi_pntr ?? 0,
                    row.sip_vergi ?? 0d,
                    row.sip_aciklama ?? string.Empty,
                    row.sip_aciklama2 ?? string.Empty,
                    row.sip_special1 ?? string.Empty,
                    row.sip_special2 ?? string.Empty,
                    row.sip_special3 ?? string.Empty,
                    row.sip_paket_kod ?? string.Empty,
                    row.sip_parti_kodu ?? string.Empty,
                    row.sip_lot_no ?? 0,
                    row.sip_projekodu ?? string.Empty,
                    row.sip_cari_sormerk ?? string.Empty,
                    row.sip_stok_sormerk ?? string.Empty,
                    row.sip_cagrilabilir_fl ?? false,
                    row.sip_kapat_fl ?? false,
                    row.sip_kapatmanedenkod ?? string.Empty,
                    row.sip_lastup_date);
            })
            .ToArray();

        var customer = ResolveCustomer(customers, first.sip_musteri_kod);
        var warehouseName = ResolveWarehouseName(warehouses, first.sip_depono);
        var header = new CompanyOrderDocumentHeaderDto(
            first.sip_evrakno_seri ?? string.Empty,
            first.sip_evrakno_sira ?? 0,
            first.sip_tip ?? 0,
            first.sip_cins ?? 0,
            first.sip_tarih,
            first.sip_teslim_tarih,
            first.sip_belge_tarih,
            first.sip_belgeno ?? string.Empty,
            first.sip_depono ?? 0,
            warehouseName,
            first.sip_musteri_kod ?? string.Empty,
            BuildCustomerTitle(customer),
            first.sip_satici_kod ?? string.Empty,
            first.sip_aciklama ?? string.Empty,
            first.sip_aciklama2 ?? string.Empty,
            first.sip_teslimturu ?? string.Empty,
            first.sip_adresno ?? 0,
            first.sip_doviz_cinsi ?? 0,
            first.sip_doviz_kuru ?? 0d,
            first.sip_alt_doviz_kuru ?? 0d,
            first.sip_cagrilabilir_fl ?? false,
            first.sip_kapat_fl ?? false,
            first.sip_kapatmanedenkod ?? string.Empty,
            first.sip_projekodu ?? string.Empty,
            first.sip_cari_sormerk ?? string.Empty,
            first.sip_stok_sormerk ?? string.Empty,
            lines.Length,
            lines.Sum(line => line.Quantity),
            lines.Sum(line => line.DeliveredQuantity),
            lines.Sum(line => line.RemainingQuantity),
            lines.Sum(line => line.Amount),
            rows.Min(row => row.sip_create_date),
            rows.Max(row => row.sip_lastup_date),
            ResolveOrderTypeName(first.sip_tip ?? 0),
            ResolveOrderKindName(first.sip_cins ?? 0));

        return new CompanyOrderDocumentDto(header, lines);
    }

    private async Task<WarehouseOrderDocumentDto> MapWarehouseOrderDocumentAsync(
        MikroDbContext lookupContext,
        IReadOnlyCollection<DEPOLAR_ARASI_SIPARISLER> rows,
        CancellationToken cancellationToken)
    {
        var stockCodes = rows
            .Select(row => row.ssip_stok_kod)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var warehouseNos = rows
            .SelectMany(row => new[] { row.ssip_girdepo, row.ssip_cikdepo })
            .Where(value => value.HasValue && value.Value > 0)
            .Select(value => value!.Value)
            .Distinct()
            .ToArray();

        var stocks = await LoadStocksAsync(lookupContext, stockCodes, cancellationToken);
        var warehouses = await LoadWarehousesAsync(lookupContext, warehouseNos, cancellationToken);
        var first = rows.First();

        var lines = rows
            .OrderBy(row => row.ssip_satirno)
            .ThenBy(row => row.ssip_stok_kod)
            .Select(row =>
            {
                var stock = ResolveStock(stocks, row.ssip_stok_kod);
                var unitPointer = NormalizeUnitPointer(row.ssip_birim_pntr);
                var quantity = row.ssip_miktar ?? 0d;
                var deliveredQuantity = row.ssip_teslim_miktar ?? 0d;
                var amount = row.ssip_tutar ?? 0d;

                return new WarehouseOrderDocumentLineDto(
                    row.ssip_Guid,
                    row.ssip_satirno ?? 0,
                    row.ssip_teslim_tarih,
                    row.ssip_stok_kod ?? string.Empty,
                    stock?.sto_isim ?? string.Empty,
                    unitPointer,
                    ResolveUnitName(unitPointer, stock),
                    quantity,
                    deliveredQuantity,
                    Math.Max(0d, quantity - deliveredQuantity),
                    row.ssip_b_fiyat ?? (quantity == 0d ? 0d : amount / quantity),
                    amount,
                    row.ssip_aciklama ?? string.Empty,
                    row.ssip_fiyat_liste_no ?? 0,
                    row.ssip_gecerlilik_tarihi,
                    row.ssip_rezervasyon_miktari ?? 0d,
                    row.ssip_rezerveden_teslim_edilen ?? 0d,
                    row.ssip_special1 ?? string.Empty,
                    row.ssip_special2 ?? string.Empty,
                    row.ssip_special3 ?? string.Empty,
                    row.ssip_girdepo ?? 0,
                    ResolveWarehouseName(warehouses, row.ssip_girdepo),
                    row.ssip_cikdepo ?? 0,
                    ResolveWarehouseName(warehouses, row.ssip_cikdepo),
                    row.ssip_kapat_fl ?? false,
                    row.ssip_kapatmanedenkod ?? string.Empty,
                    row.ssip_paket_kod ?? string.Empty,
                    row.ssip_projekodu ?? string.Empty,
                    row.ssip_sormerkezi ?? string.Empty,
                    row.ssip_lastup_date);
            })
            .ToArray();

        var openLines = lines.Count(line => !line.IsClosed && line.RemainingQuantity > 0);
        var closedLines = lines.Length - openLines;

        var header = new WarehouseOrderDocumentHeaderDto(
            first.ssip_evrakno_seri ?? string.Empty,
            first.ssip_evrakno_sira ?? 0,
            first.ssip_tarih,
            first.ssip_teslim_tarih,
            first.ssip_belge_tarih,
            first.ssip_belgeno ?? string.Empty,
            first.ssip_girdepo ?? 0,
            ResolveWarehouseName(warehouses, first.ssip_girdepo),
            first.ssip_cikdepo ?? 0,
            ResolveWarehouseName(warehouses, first.ssip_cikdepo),
            first.ssip_aciklama ?? string.Empty,
            first.ssip_kapat_fl ?? false,
            first.ssip_kapatmanedenkod ?? string.Empty,
            first.ssip_projekodu ?? string.Empty,
            first.ssip_sormerkezi ?? string.Empty,
            lines.Length,
            lines.Sum(line => line.Quantity),
            lines.Sum(line => line.DeliveredQuantity),
            lines.Sum(line => line.RemainingQuantity),
            lines.Sum(line => line.Amount),
            rows.Min(row => row.ssip_create_date),
            rows.Max(row => row.ssip_lastup_date),
            openLines,
            closedLines);

        return new WarehouseOrderDocumentDto(header, lines);
    }

    private async Task<BanknoteTrackDto> MapBanknoteTrackAsync(
        MikroDbContext lookupContext,
        BanknoteTrackEntity entity,
        CancellationToken cancellationToken)
    {
        var warehouseName = await lookupContext.DEPOLARs
            .AsNoTracking()
            .Where(warehouse => warehouse.dep_no == entity.WarehouseNo)
            .Select(warehouse => warehouse.dep_adi ?? string.Empty)
            .FirstOrDefaultAsync(cancellationToken) ?? string.Empty;

        var totalAmount = Math.Round(entity.TotalAmount, 2, MidpointRounding.AwayFromZero);
        var deliveryTotalAmount = Math.Round(entity.DeliveryTotalAmount, 2, MidpointRounding.AwayFromZero);

        return new BanknoteTrackDto(
            entity.Id,
            entity.WarehouseNo,
            warehouseName,
            entity.BanknoteTrackDate,
            totalAmount,
            deliveryTotalAmount,
            Math.Round(deliveryTotalAmount - totalAmount, 2, MidpointRounding.AwayFromZero),
            entity.Deliverer,
            entity.Receiver,
            entity.CreateDate);
    }

    private static async Task<Dictionary<string, STOKLAR>> LoadStocksAsync(
        MikroDbContext lookupContext,
        IReadOnlyCollection<string> stockCodes,
        CancellationToken cancellationToken)
    {
        if (stockCodes.Count == 0)
        {
            return new Dictionary<string, STOKLAR>(StringComparer.OrdinalIgnoreCase);
        }

        var rows = await lookupContext.STOKLARs
            .AsNoTracking()
            .Where(stock => stockCodes.Contains(stock.sto_kod))
            .ToArrayAsync(cancellationToken);

        return rows.ToDictionary(stock => stock.sto_kod, StringComparer.OrdinalIgnoreCase);
    }

    private static async Task<Dictionary<string, CARI_HESAPLAR>> LoadCustomersAsync(
        MikroDbContext lookupContext,
        IReadOnlyCollection<string> customerCodes,
        CancellationToken cancellationToken)
    {
        if (customerCodes.Count == 0)
        {
            return new Dictionary<string, CARI_HESAPLAR>(StringComparer.OrdinalIgnoreCase);
        }

        var rows = await lookupContext.CARI_HESAPLARs
            .AsNoTracking()
            .Where(customer => customer.cari_kod != null && customerCodes.Contains(customer.cari_kod))
            .ToArrayAsync(cancellationToken);

        return rows
            .Where(customer => !string.IsNullOrWhiteSpace(customer.cari_kod))
            .ToDictionary(customer => customer.cari_kod!, StringComparer.OrdinalIgnoreCase);
    }

    private static async Task<Dictionary<int, string>> LoadWarehousesAsync(
        MikroDbContext lookupContext,
        IReadOnlyCollection<int> warehouseNos,
        CancellationToken cancellationToken)
    {
        if (warehouseNos.Count == 0)
        {
            return new Dictionary<int, string>();
        }

        var rows = await lookupContext.DEPOLARs
            .AsNoTracking()
            .Where(warehouse => warehouse.dep_no.HasValue && warehouseNos.Contains(warehouse.dep_no.Value))
            .Select(warehouse => new { WarehouseNo = warehouse.dep_no.GetValueOrDefault(), warehouse.dep_adi })
            .ToArrayAsync(cancellationToken);

        return rows.ToDictionary(warehouse => warehouse.WarehouseNo, warehouse => warehouse.dep_adi ?? string.Empty);
    }

    private async Task EnsureCustomerCardReferencesExistAsync(
        CustomerCardPatchDto patch,
        CancellationToken cancellationToken)
    {
        var customerCodes = new[] { patch.ParentCustomerCode }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => NormalizeRequiredText(value!, 25, nameof(patch.ParentCustomerCode)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var warehouseNos = new[] { patch.DefaultInputWarehouseNo, patch.DefaultOutputWarehouseNo }
            .Where(value => value.HasValue && value.Value > 0)
            .Select(value => value!.Value)
            .Distinct()
            .ToArray();

        await EnsureCustomerCodesExistAsync(customerCodes, cancellationToken);
        await EnsureWarehouseNosExistAsync(warehouseNos, cancellationToken);
    }

    private async Task EnsureStockMovementReferencesExistAsync(
        UpdateStockMovementDocumentRequest request,
        CancellationToken cancellationToken)
    {
        var stockCodes = request.Lines
            .Select(line => line.StockCode)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => NormalizeRequiredText(value!, 25, nameof(StockMovementLinePatchDto.StockCode)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var customerCodes = new[] { request.Header?.CustomerCode }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => NormalizeRequiredText(value!, 25, nameof(StockMovementHeaderPatchDto.CustomerCode)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var warehouseNos = request.Lines
            .SelectMany(line => new[] { line.InputWarehouseNo, line.OutputWarehouseNo })
            .Concat(new[]
            {
                request.Header?.InputWarehouseNo,
                request.Header?.OutputWarehouseNo,
                request.Header?.ShippingWarehouseNo
            })
            .Where(value => value.HasValue && value.Value > 0)
            .Select(value => value!.Value)
            .Distinct()
            .ToArray();

        await EnsureStockCodesExistAsync(stockCodes, cancellationToken);
        await EnsureCustomerCodesExistAsync(customerCodes, cancellationToken);
        await EnsureWarehouseNosExistAsync(warehouseNos, cancellationToken);
    }

    private async Task EnsureInventoryCountReferencesExistAsync(
        UpdateInventoryCountDocumentRequest request,
        CancellationToken cancellationToken)
    {
        var stockCodes = request.Lines
            .Select(line => line.StockCode)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => NormalizeRequiredText(value!, 25, nameof(InventoryCountLinePatchDto.StockCode)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var warehouseNos = new[] { request.Header?.WarehouseNo }
            .Where(value => value.HasValue && value.Value > 0)
            .Select(value => value!.Value)
            .Distinct()
            .ToArray();

        await EnsureStockCodesExistAsync(stockCodes, cancellationToken);
        await EnsureWarehouseNosExistAsync(warehouseNos, cancellationToken);
    }

    private async Task EnsureCustomerMovementReferencesExistAsync(
        UpdateCustomerMovementDocumentRequest request,
        CancellationToken cancellationToken)
    {
        var customerCodes = request.Lines
            .SelectMany(line => new[] { line.CustomerCode, line.TurnoverCustomerCode })
            .Concat(new[] { request.Header?.CustomerCode, request.Header?.TurnoverCustomerCode })
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => NormalizeRequiredText(value!, 25, "CustomerCode"))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        await EnsureCustomerCodesExistAsync(customerCodes, cancellationToken);
    }

    private async Task EnsureCompanyOrderReferencesExistAsync(
        UpdateCompanyOrderDocumentRequest request,
        CancellationToken cancellationToken)
    {
        var stockCodes = request.Lines
            .Select(line => line.StockCode)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => NormalizeRequiredText(value!, 25, nameof(CompanyOrderLinePatchDto.StockCode)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var customerCodes = new[] { request.Header?.CustomerCode }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => NormalizeRequiredText(value!, 25, nameof(CompanyOrderHeaderPatchDto.CustomerCode)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var warehouseNos = new[] { request.Header?.WarehouseNo }
            .Where(value => value.HasValue && value.Value > 0)
            .Select(value => value!.Value)
            .Distinct()
            .ToArray();

        await EnsureStockCodesExistAsync(stockCodes, cancellationToken);
        await EnsureCustomerCodesExistAsync(customerCodes, cancellationToken);
        await EnsureWarehouseNosExistAsync(warehouseNos, cancellationToken);
    }

    private async Task EnsureWarehouseOrderReferencesExistAsync(
        UpdateWarehouseOrderDocumentRequest request,
        CancellationToken cancellationToken)
    {
        var stockCodes = request.Lines
            .Select(line => line.StockCode)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => NormalizeRequiredText(value!, 25, nameof(WarehouseOrderLinePatchDto.StockCode)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var warehouseNos = request.Lines
            .SelectMany(line => new[] { line.InWarehouseNo, line.OutWarehouseNo })
            .Concat(new[] { request.Header?.InWarehouseNo, request.Header?.OutWarehouseNo })
            .Where(value => value.HasValue && value.Value > 0)
            .Select(value => value!.Value)
            .Distinct()
            .ToArray();

        await EnsureStockCodesExistAsync(stockCodes, cancellationToken);
        await EnsureWarehouseNosExistAsync(warehouseNos, cancellationToken);
    }

    private async Task EnsureStockCodesExistAsync(
        IReadOnlyCollection<string> stockCodes,
        CancellationToken cancellationToken)
    {
        if (stockCodes.Count == 0)
        {
            return;
        }

        var existingCodes = await mikroWriteDbContext.STOKLARs
            .AsNoTracking()
            .Where(stock => stockCodes.Contains(stock.sto_kod))
            .Select(stock => stock.sto_kod)
            .ToArrayAsync(cancellationToken);
        var missingCodes = stockCodes
            .Except(existingCodes, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (missingCodes.Length > 0)
        {
            throw new KeyNotFoundException($"Stock card was not found: {string.Join(", ", missingCodes)}");
        }
    }

    private async Task EnsureCustomerCodesExistAsync(
        IReadOnlyCollection<string> customerCodes,
        CancellationToken cancellationToken)
    {
        if (customerCodes.Count == 0)
        {
            return;
        }

        var existingCodes = await mikroWriteDbContext.CARI_HESAPLARs
            .AsNoTracking()
            .Where(customer => customerCodes.Contains(customer.cari_kod))
            .Select(customer => customer.cari_kod)
            .ToArrayAsync(cancellationToken);
        var missingCodes = customerCodes
            .Except(existingCodes, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (missingCodes.Length > 0)
        {
            throw new KeyNotFoundException($"Customer was not found: {string.Join(", ", missingCodes)}");
        }
    }

    private async Task EnsureWarehouseNosExistAsync(
        IReadOnlyCollection<int> warehouseNos,
        CancellationToken cancellationToken)
    {
        if (warehouseNos.Count == 0)
        {
            return;
        }

        var existingNos = await mikroWriteDbContext.DEPOLARs
            .AsNoTracking()
            .Where(warehouse => warehouse.dep_no.HasValue && warehouseNos.Contains(warehouse.dep_no.Value))
            .Select(warehouse => warehouse.dep_no.GetValueOrDefault())
            .ToArrayAsync(cancellationToken);
        var missingNos = warehouseNos
            .Except(existingNos)
            .ToArray();

        if (missingNos.Length > 0)
        {
            throw new KeyNotFoundException($"Warehouse was not found: {string.Join(", ", missingNos)}");
        }
    }

    private static WarehouseCardDetailDto MapWarehouseCardDetail(DEPOLAR warehouse) =>
        new(
            warehouse.dep_Guid,
            warehouse.dep_no ?? 0,
            warehouse.dep_adi ?? string.Empty,
            warehouse.dep_grup_kodu ?? string.Empty,
            warehouse.dep_tipi ?? 0,
            warehouse.dep_DepoSevkOtoFiyat ?? 0,
            warehouse.dep_hareket_tipi ?? 0,
            warehouse.dep_muh_kodu ?? string.Empty,
            warehouse.dep_sor_mer_kodu ?? string.Empty,
            warehouse.dep_proje_kodu ?? string.Empty,
            warehouse.dep_special1 ?? string.Empty,
            warehouse.dep_special2 ?? string.Empty,
            warehouse.dep_special3 ?? string.Empty,
            warehouse.dep_DepoSevkUygFiyat ?? 0,
            warehouse.dep_KilitTarihi,
            warehouse.dep_cadde ?? string.Empty,
            warehouse.dep_mahalle ?? string.Empty,
            warehouse.dep_sokak ?? string.Empty,
            warehouse.dep_Semt ?? string.Empty,
            warehouse.dep_Apt_No ?? string.Empty,
            warehouse.dep_Daire_No ?? string.Empty,
            warehouse.dep_posta_Kodu ?? string.Empty,
            warehouse.dep_Ilce ?? string.Empty,
            warehouse.dep_Il ?? string.Empty,
            warehouse.dep_Ulke ?? string.Empty,
            warehouse.dep_Adres_kodu ?? string.Empty,
            warehouse.dep_gps_enlem ?? 0d,
            warehouse.dep_gps_boylam ?? 0d,
            warehouse.dep_yetkili_email ?? string.Empty,
            warehouse.dep_tel_ulke_kodu ?? string.Empty,
            warehouse.dep_tel_bolge_kodu ?? string.Empty,
            warehouse.dep_tel_no1 ?? string.Empty,
            warehouse.dep_tel_no2 ?? string.Empty,
            warehouse.dep_tel_faxno ?? string.Empty,
            warehouse.dep_envanter_harici_fl ?? false,
            warehouse.dep_detay_takibi ?? 0,
            warehouse.dep_bolge_kodu ?? string.Empty,
            warehouse.dep_gidiste_eirsaliye_fl ?? false,
            warehouse.dep_geliste_eirsaliye_fl ?? false,
            warehouse.dep_iptal ?? false,
            warehouse.dep_hidden ?? false,
            warehouse.dep_kilitli ?? false,
            warehouse.dep_create_date,
            warehouse.dep_lastup_date);

    private static CustomerCardDetailDto MapCustomerCardDetail(CARI_HESAPLAR customer) =>
        new(
            customer.cari_Guid,
            customer.cari_kod ?? string.Empty,
            customer.cari_unvan1 ?? string.Empty,
            customer.cari_unvan2 ?? string.Empty,
            customer.cari_special1 ?? string.Empty,
            customer.cari_special2 ?? string.Empty,
            customer.cari_special3 ?? string.Empty,
            customer.cari_hareket_tipi ?? 0,
            customer.cari_baglanti_tipi ?? 0,
            customer.cari_stok_alim_cinsi ?? 0,
            customer.cari_stok_satim_cinsi ?? 0,
            customer.cari_muh_kod ?? string.Empty,
            customer.cari_muh_kod1 ?? string.Empty,
            customer.cari_muh_kod2 ?? string.Empty,
            customer.cari_doviz_cinsi ?? 0,
            customer.cari_doviz_cinsi1 ?? 0,
            customer.cari_doviz_cinsi2 ?? 0,
            customer.cari_vdaire_adi ?? string.Empty,
            customer.cari_vdaire_no ?? string.Empty,
            customer.cari_sicil_no ?? string.Empty,
            customer.cari_VergiKimlikNo ?? string.Empty,
            customer.cari_satis_fk ?? 0,
            customer.cari_odeme_cinsi ?? 0,
            customer.cari_odeme_gunu ?? 0,
            customer.cari_odemeplan_no ?? 0,
            customer.cari_opsiyon_gun ?? 0,
            customer.cari_fatura_adres_no ?? 0,
            customer.cari_sevk_adres_no ?? 0,
            customer.cari_Ana_cari_kodu ?? string.Empty,
            customer.cari_sektor_kodu ?? string.Empty,
            customer.cari_bolge_kodu ?? string.Empty,
            customer.cari_grup_kodu ?? string.Empty,
            customer.cari_temsilci_kodu ?? string.Empty,
            customer.cari_firma_acik_kapal ?? false,
            customer.cari_cari_kilitli_flg ?? false,
            customer.cari_efatura_fl ?? false,
            customer.cari_def_efatura_cinsi ?? 0,
            customer.cari_eirsaliye_fl ?? false,
            customer.cari_def_eirsaliye_cinsi ?? 0,
            customer.cari_wwwadresi ?? string.Empty,
            customer.cari_EMail ?? string.Empty,
            customer.cari_CepTel ?? string.Empty,
            customer.cari_VarsayilanGirisDepo ?? 0,
            customer.cari_VarsayilanCikisDepo ?? 0,
            customer.cari_KEP_adresi ?? string.Empty,
            customer.cari_mutabakat_mail_adresi ?? string.Empty,
            customer.cari_mersis_no ?? string.Empty,
            customer.cari_vergidairekodu ?? string.Empty,
            customer.cari_Perakende_fl ?? false,
            customer.cari_create_date,
            customer.cari_lastup_date);

    private static CustomerAddressDto MapCustomerAddress(CARI_HESAP_ADRESLERI address) =>
        new(
            address.adr_Guid,
            address.adr_cari_kod ?? string.Empty,
            address.adr_adres_no ?? 0,
            address.adr_aprint_fl ?? false,
            address.adr_cadde ?? string.Empty,
            address.adr_mahalle ?? string.Empty,
            address.adr_sokak ?? string.Empty,
            address.adr_Semt ?? string.Empty,
            address.adr_Apt_No ?? string.Empty,
            address.adr_Daire_No ?? string.Empty,
            address.adr_posta_kodu ?? string.Empty,
            address.adr_ilce ?? string.Empty,
            address.adr_il ?? string.Empty,
            address.adr_ulke ?? string.Empty,
            address.adr_Adres_kodu ?? string.Empty,
            address.adr_tel_ulke_kodu ?? string.Empty,
            address.adr_tel_bolge_kodu ?? string.Empty,
            address.adr_tel_no1 ?? string.Empty,
            address.adr_tel_no2 ?? string.Empty,
            address.adr_tel_faxno ?? string.Empty,
            address.adr_temsilci_kodu ?? string.Empty,
            address.adr_ozel_not ?? string.Empty,
            address.adr_gps_enlem ?? 0d,
            address.adr_gps_boylam ?? 0d,
            address.adr_efatura_alias ?? string.Empty,
            address.adr_eirsaliye_alias ?? string.Empty,
            address.adr_iptal ?? false,
            address.adr_hidden ?? false,
            address.adr_kilitli ?? false,
            address.adr_create_date,
            address.adr_lastup_date);

    private static StockCardDetailDto MapStockCardDetail(STOKLAR stock) =>
        new(
            stock.sto_kod,
            stock.sto_isim ?? string.Empty,
            stock.sto_kisa_ismi ?? string.Empty,
            stock.sto_yabanci_isim ?? string.Empty,
            stock.sto_sat_cari_kod ?? string.Empty,
            stock.sto_cins ?? 0,
            stock.sto_doviz_cinsi ?? 0,
            stock.sto_detay_takip ?? 0,
            stock.sto_birim1_ad ?? string.Empty,
            stock.sto_birim2_ad ?? string.Empty,
            stock.sto_birim3_ad ?? string.Empty,
            stock.sto_birim4_ad ?? string.Empty,
            stock.sto_perakende_vergi ?? 0,
            stock.sto_toptan_vergi ?? 0,
            stock.sto_kategori_kodu ?? string.Empty,
            stock.sto_anagrup_kod ?? string.Empty,
            stock.sto_altgrup_kod ?? string.Empty,
            stock.sto_marka_kodu ?? string.Empty,
            stock.sto_sektor_kodu ?? string.Empty,
            stock.sto_reyon_kodu ?? string.Empty,
            stock.sto_uretici_kodu ?? string.Empty,
            stock.sto_urun_sorkod ?? string.Empty,
            stock.sto_yer_kod ?? string.Empty,
            stock.sto_special1 ?? string.Empty,
            stock.sto_special2 ?? string.Empty,
            stock.sto_special3 ?? string.Empty,
            ToBool(stock.sto_satis_dursun),
            ToBool(stock.sto_siparis_dursun),
            ToBool(stock.sto_malkabul_dursun),
            stock.sto_pasif_fl ?? false,
            stock.sto_iskon_yapilamaz ?? false,
            stock.sto_create_date,
            stock.sto_lastup_date);

    private static StockCardWarehouseSettingsDto MapStockCardWarehouseSettings(
        STOKLAR stock,
        int warehouseNo,
        string warehouseName,
        STOK_DEPO_DETAYLARI? detail)
    {
        var globalSalesStopped = ToBool(stock.sto_satis_dursun);
        var globalOrderStopped = ToBool(stock.sto_siparis_dursun);
        var globalReceivingStopped = ToBool(stock.sto_malkabul_dursun);
        var globalIsPassive = stock.sto_pasif_fl ?? false;
        var globalDiscountDisabled = stock.sto_iskon_yapilamaz ?? false;

        return new StockCardWarehouseSettingsDto(
            stock.sto_kod,
            warehouseNo,
            warehouseName,
            detail is not null,
            HasStockCardWarehouseOverride(detail),
            globalSalesStopped,
            globalOrderStopped,
            globalReceivingStopped,
            globalIsPassive,
            globalDiscountDisabled,
            detail?.sdp_satisdursun.HasValue == true
                ? ToBool(detail.sdp_satisdursun)
                : globalSalesStopped,
            detail?.sdp_sipdursun.HasValue == true
                ? ToBool(detail.sdp_sipdursun)
                : globalOrderStopped,
            detail?.sdp_malkabuldursun.HasValue == true
                ? ToBool(detail.sdp_malkabuldursun)
                : globalReceivingStopped,
            detail?.sdp_Pasif_fl ?? globalIsPassive,
            detail?.sdp_IskontoYapilamaz ?? globalDiscountDisabled,
            detail?.sdp_lastup_date);
    }

    private static StockSalesPriceDto MapStockSalesPrice(
        STOK_SATIS_FIYAT_LISTELERI row,
        STOKLAR stock,
        IReadOnlyDictionary<int, string> warehouseNames,
        IReadOnlyDictionary<int, string> priceListNames)
    {
        var warehouseNo = row.sfiyat_deposirano.GetValueOrDefault();
        var priceListNo = row.sfiyat_listesirano.GetValueOrDefault();
        var unitPointer = NormalizeUnitPointer(row.sfiyat_birim_pntr);

        return new StockSalesPriceDto(
            row.sfiyat_Guid,
            row.sfiyat_stokkod ?? stock.sto_kod,
            priceListNo,
            priceListNames.GetValueOrDefault(priceListNo, string.Empty),
            warehouseNo,
            warehouseNames.GetValueOrDefault(warehouseNo, string.Empty),
            row.sfiyat_odemeplan.GetValueOrDefault(),
            unitPointer,
            ResolveUnitName(unitPointer, stock),
            row.sfiyat_fiyati.GetValueOrDefault(),
            row.sfiyat_doviz.GetValueOrDefault(),
            row.sfiyat_deg_nedeni.GetValueOrDefault(),
            row.sfiyat_create_date,
            row.sfiyat_lastup_date);
    }

    private static STOK_SATIS_FIYAT_LISTELERI CreateStockSalesPrice(
        UpsertStockSalesPriceRequest request,
        string stockCode,
        short updateUser,
        DateTime updatedAt) =>
        new()
        {
            sfiyat_Guid = Guid.NewGuid(),
            sfiyat_DBCno = 0,
            sfiyat_SpecRECno = 0,
            sfiyat_iptal = false,
            sfiyat_fileid = StockSalesPriceFileId,
            sfiyat_hidden = false,
            sfiyat_kilitli = false,
            sfiyat_degisti = true,
            sfiyat_checksum = 0,
            sfiyat_create_user = updateUser,
            sfiyat_create_date = updatedAt,
            sfiyat_lastup_user = updateUser,
            sfiyat_lastup_date = updatedAt,
            sfiyat_special1 = string.Empty,
            sfiyat_special2 = string.Empty,
            sfiyat_special3 = string.Empty,
            sfiyat_stokkod = stockCode,
            sfiyat_listesirano = request.PriceListNo,
            sfiyat_deposirano = request.WarehouseNo,
            sfiyat_odemeplan = request.PaymentPlanNo,
            sfiyat_birim_pntr = request.UnitPointer,
            sfiyat_fiyati = request.Price,
            sfiyat_doviz = request.CurrencyType,
            sfiyat_iskontokod = string.Empty,
            sfiyat_deg_nedeni = request.ChangeReason,
            sfiyat_primyuzdesi = 0d,
            sfiyat_kampanyakod = string.Empty,
            sfiyat_doviz_kuru = 0d
        };

    private static STOK_DEPO_DETAYLARI CreateStockCardWarehouseDetail(
        string stockCode,
        int warehouseNo,
        short updateUser,
        DateTime updatedAt) =>
        new()
        {
            sdp_Guid = Guid.NewGuid(),
            sdp_DBCno = 0,
            sdp_SpecRECno = 0,
            sdp_iptal = false,
            sdp_hidden = false,
            sdp_kilitli = false,
            sdp_degisti = true,
            sdp_checksum = 0,
            sdp_create_user = updateUser,
            sdp_create_date = updatedAt,
            sdp_lastup_user = updateUser,
            sdp_lastup_date = updatedAt,
            sdp_depo_kod = stockCode,
            sdp_depo_no = warehouseNo
        };

    private static void ApplyStockCardWarehousePatch(
        STOK_DEPO_DETAYLARI detail,
        StockCardWarehousePatchDto patch)
    {
        if (patch.ResetToGlobal)
        {
            detail.sdp_satisdursun = null;
            detail.sdp_sipdursun = null;
            detail.sdp_malkabuldursun = null;
            detail.sdp_Pasif_fl = null;
            detail.sdp_IskontoYapilamaz = null;
        }

        if (patch.SalesStopped.HasValue)
        {
            detail.sdp_satisdursun = ToByteFlag(patch.SalesStopped.Value);
        }

        if (patch.OrderStopped.HasValue)
        {
            detail.sdp_sipdursun = ToByteFlag(patch.OrderStopped.Value);
        }

        if (patch.ReceivingStopped.HasValue)
        {
            detail.sdp_malkabuldursun = ToByteFlag(patch.ReceivingStopped.Value);
        }

        if (patch.IsPassive.HasValue)
        {
            detail.sdp_Pasif_fl = patch.IsPassive.Value;
        }

        if (patch.DiscountDisabled.HasValue)
        {
            detail.sdp_IskontoYapilamaz = patch.DiscountDisabled.Value;
        }
    }

    private static bool HasStockCardWarehousePatch(StockCardWarehousePatchDto patch) =>
        patch.ResetToGlobal ||
        HasStockCardWarehouseValuePatch(patch);

    private static bool HasStockCardWarehouseValuePatch(StockCardWarehousePatchDto patch) =>
        patch.SalesStopped.HasValue ||
        patch.OrderStopped.HasValue ||
        patch.ReceivingStopped.HasValue ||
        patch.IsPassive.HasValue ||
        patch.DiscountDisabled.HasValue;

    private static bool HasStockCardWarehouseOverride(STOK_DEPO_DETAYLARI? detail) =>
        detail is not null &&
        (detail.sdp_satisdursun.HasValue ||
         detail.sdp_sipdursun.HasValue ||
         detail.sdp_malkabuldursun.HasValue ||
         detail.sdp_Pasif_fl.HasValue ||
         detail.sdp_IskontoYapilamaz.HasValue);

    private static bool ApplyWarehouseCardPatch(DEPOLAR warehouse, WarehouseCardPatchDto patch)
    {
        var changed = false;
        SetIfPresent(patch.Name, value => warehouse.dep_adi = NormalizeText(value, 50, nameof(patch.Name)), ref changed);
        SetIfPresent(patch.GroupCode, value => warehouse.dep_grup_kodu = NormalizeText(value, 25, nameof(patch.GroupCode)), ref changed);
        SetIfPresent(patch.WarehouseType, value => warehouse.dep_tipi = value, ref changed);
        SetIfPresent(patch.ShipmentAutoPriceType, value => warehouse.dep_DepoSevkOtoFiyat = value, ref changed);
        SetIfPresent(patch.MovementType, value => warehouse.dep_hareket_tipi = value, ref changed);
        SetIfPresent(patch.AccountingCode, value => warehouse.dep_muh_kodu = NormalizeText(value, 40, nameof(patch.AccountingCode)), ref changed);
        SetIfPresent(patch.ResponsibilityCenter, value => warehouse.dep_sor_mer_kodu = NormalizeText(value, 25, nameof(patch.ResponsibilityCenter)), ref changed);
        SetIfPresent(patch.ProjectCode, value => warehouse.dep_proje_kodu = NormalizeText(value, 25, nameof(patch.ProjectCode)), ref changed);
        SetIfPresent(patch.Special1, value => warehouse.dep_special1 = NormalizeText(value, 4, nameof(patch.Special1)), ref changed);
        SetIfPresent(patch.Special2, value => warehouse.dep_special2 = NormalizeText(value, 4, nameof(patch.Special2)), ref changed);
        SetIfPresent(patch.Special3, value => warehouse.dep_special3 = NormalizeText(value, 4, nameof(patch.Special3)), ref changed);
        SetIfPresent(patch.ShipmentAppliedPriceNo, value => warehouse.dep_DepoSevkUygFiyat = ValidateNonNegative(value, nameof(patch.ShipmentAppliedPriceNo)), ref changed);
        SetIfPresent(patch.LockDate, value => warehouse.dep_KilitTarihi = value.Date, ref changed);
        SetIfPresent(patch.Street, value => warehouse.dep_cadde = NormalizeText(value, 50, nameof(patch.Street)), ref changed);
        SetIfPresent(patch.Neighborhood, value => warehouse.dep_mahalle = NormalizeText(value, 50, nameof(patch.Neighborhood)), ref changed);
        SetIfPresent(patch.Avenue, value => warehouse.dep_sokak = NormalizeText(value, 50, nameof(patch.Avenue)), ref changed);
        SetIfPresent(patch.Quarter, value => warehouse.dep_Semt = NormalizeText(value, 25, nameof(patch.Quarter)), ref changed);
        SetIfPresent(patch.ApartmentNo, value => warehouse.dep_Apt_No = NormalizeText(value, 10, nameof(patch.ApartmentNo)), ref changed);
        SetIfPresent(patch.ApartmentUnitNo, value => warehouse.dep_Daire_No = NormalizeText(value, 10, nameof(patch.ApartmentUnitNo)), ref changed);
        SetIfPresent(patch.PostalCode, value => warehouse.dep_posta_Kodu = NormalizeText(value, 8, nameof(patch.PostalCode)), ref changed);
        SetIfPresent(patch.District, value => warehouse.dep_Ilce = NormalizeText(value, 50, nameof(patch.District)), ref changed);
        SetIfPresent(patch.City, value => warehouse.dep_Il = NormalizeText(value, 50, nameof(patch.City)), ref changed);
        SetIfPresent(patch.Country, value => warehouse.dep_Ulke = NormalizeText(value, 50, nameof(patch.Country)), ref changed);
        SetIfPresent(patch.AddressCode, value => warehouse.dep_Adres_kodu = NormalizeText(value, 10, nameof(patch.AddressCode)), ref changed);
        SetIfPresent(patch.Latitude, value => warehouse.dep_gps_enlem = ValidateLatitude(value, nameof(patch.Latitude)), ref changed);
        SetIfPresent(patch.Longitude, value => warehouse.dep_gps_boylam = ValidateLongitude(value, nameof(patch.Longitude)), ref changed);
        SetIfPresent(patch.AuthorizedEmail, value => warehouse.dep_yetkili_email = NormalizeText(value, 50, nameof(patch.AuthorizedEmail)), ref changed);
        SetIfPresent(patch.PhoneCountryCode, value => warehouse.dep_tel_ulke_kodu = NormalizeText(value, 5, nameof(patch.PhoneCountryCode)), ref changed);
        SetIfPresent(patch.PhoneAreaCode, value => warehouse.dep_tel_bolge_kodu = NormalizeText(value, 5, nameof(patch.PhoneAreaCode)), ref changed);
        SetIfPresent(patch.PhoneNo1, value => warehouse.dep_tel_no1 = NormalizeText(value, 10, nameof(patch.PhoneNo1)), ref changed);
        SetIfPresent(patch.PhoneNo2, value => warehouse.dep_tel_no2 = NormalizeText(value, 10, nameof(patch.PhoneNo2)), ref changed);
        SetIfPresent(patch.FaxNo, value => warehouse.dep_tel_faxno = NormalizeText(value, 10, nameof(patch.FaxNo)), ref changed);
        SetIfPresent(patch.ExcludedFromInventory, value => warehouse.dep_envanter_harici_fl = value, ref changed);
        SetIfPresent(patch.DetailTrackingType, value => warehouse.dep_detay_takibi = value, ref changed);
        SetIfPresent(patch.RegionCode, value => warehouse.dep_bolge_kodu = NormalizeText(value, 25, nameof(patch.RegionCode)), ref changed);
        SetIfPresent(patch.OutgoingEDespatchEnabled, value => warehouse.dep_gidiste_eirsaliye_fl = value, ref changed);
        SetIfPresent(patch.IncomingEDespatchEnabled, value => warehouse.dep_geliste_eirsaliye_fl = value, ref changed);
        SetIfPresent(patch.IsPassive, value => warehouse.dep_iptal = value, ref changed);
        SetIfPresent(patch.IsHidden, value => warehouse.dep_hidden = value, ref changed);
        SetIfPresent(patch.IsLocked, value => warehouse.dep_kilitli = value, ref changed);

        return changed;
    }

    private static bool ApplyCustomerCardPatch(CARI_HESAPLAR customer, CustomerCardPatchDto patch)
    {
        var changed = false;
        SetIfPresent(patch.Title1, value => customer.cari_unvan1 = NormalizeText(value, 127, nameof(patch.Title1)), ref changed);
        SetIfPresent(patch.Title2, value => customer.cari_unvan2 = NormalizeText(value, 127, nameof(patch.Title2)), ref changed);
        SetIfPresent(patch.Special1, value => customer.cari_special1 = NormalizeText(value, 4, nameof(patch.Special1)), ref changed);
        SetIfPresent(patch.Special2, value => customer.cari_special2 = NormalizeText(value, 4, nameof(patch.Special2)), ref changed);
        SetIfPresent(patch.Special3, value => customer.cari_special3 = NormalizeText(value, 4, nameof(patch.Special3)), ref changed);
        SetIfPresent(patch.MovementType, value => customer.cari_hareket_tipi = value, ref changed);
        SetIfPresent(patch.ConnectionType, value => customer.cari_baglanti_tipi = value, ref changed);
        SetIfPresent(patch.PurchaseStockType, value => customer.cari_stok_alim_cinsi = value, ref changed);
        SetIfPresent(patch.SalesStockType, value => customer.cari_stok_satim_cinsi = value, ref changed);
        SetIfPresent(patch.AccountingCode, value => customer.cari_muh_kod = NormalizeText(value, 40, nameof(patch.AccountingCode)), ref changed);
        SetIfPresent(patch.AccountingCode1, value => customer.cari_muh_kod1 = NormalizeText(value, 40, nameof(patch.AccountingCode1)), ref changed);
        SetIfPresent(patch.AccountingCode2, value => customer.cari_muh_kod2 = NormalizeText(value, 40, nameof(patch.AccountingCode2)), ref changed);
        SetIfPresent(patch.CurrencyType, value => customer.cari_doviz_cinsi = value, ref changed);
        SetIfPresent(patch.CurrencyType1, value => customer.cari_doviz_cinsi1 = value, ref changed);
        SetIfPresent(patch.CurrencyType2, value => customer.cari_doviz_cinsi2 = value, ref changed);
        SetIfPresent(patch.TaxOffice, value => customer.cari_vdaire_adi = NormalizeText(value, 50, nameof(patch.TaxOffice)), ref changed);
        SetIfPresent(patch.TaxOfficeNo, value => customer.cari_vdaire_no = NormalizeText(value, 15, nameof(patch.TaxOfficeNo)), ref changed);
        SetIfPresent(patch.RegistryNo, value => customer.cari_sicil_no = NormalizeText(value, 15, nameof(patch.RegistryNo)), ref changed);
        SetIfPresent(patch.TaxNo, value => customer.cari_VergiKimlikNo = NormalizeText(value, 10, nameof(patch.TaxNo)), ref changed);
        SetIfPresent(patch.SalesPriceListNo, value => customer.cari_satis_fk = ValidateNonNegative(value, nameof(patch.SalesPriceListNo)), ref changed);
        SetIfPresent(patch.PaymentType, value => customer.cari_odeme_cinsi = value, ref changed);
        SetIfPresent(patch.PaymentDay, value => customer.cari_odeme_gunu = value, ref changed);
        SetIfPresent(patch.PaymentPlanNo, value => customer.cari_odemeplan_no = ValidateNonNegative(value, nameof(patch.PaymentPlanNo)), ref changed);
        SetIfPresent(patch.OptionDay, value => customer.cari_opsiyon_gun = ValidateNonNegative(value, nameof(patch.OptionDay)), ref changed);
        SetIfPresent(patch.InvoiceAddressNo, value => customer.cari_fatura_adres_no = ValidateNonNegative(value, nameof(patch.InvoiceAddressNo)), ref changed);
        SetIfPresent(patch.ShippingAddressNo, value => customer.cari_sevk_adres_no = ValidateNonNegative(value, nameof(patch.ShippingAddressNo)), ref changed);
        SetIfPresent(patch.ParentCustomerCode, value => customer.cari_Ana_cari_kodu = NormalizeText(value, 25, nameof(patch.ParentCustomerCode)), ref changed);
        SetIfPresent(patch.SectorCode, value => customer.cari_sektor_kodu = NormalizeText(value, 25, nameof(patch.SectorCode)), ref changed);
        SetIfPresent(patch.RegionCode, value => customer.cari_bolge_kodu = NormalizeText(value, 25, nameof(patch.RegionCode)), ref changed);
        SetIfPresent(patch.GroupCode, value => customer.cari_grup_kodu = NormalizeText(value, 25, nameof(patch.GroupCode)), ref changed);
        SetIfPresent(patch.RepresentativeCode, value => customer.cari_temsilci_kodu = NormalizeText(value, 25, nameof(patch.RepresentativeCode)), ref changed);
        SetIfPresent(patch.IsClosed, value => customer.cari_firma_acik_kapal = value, ref changed);
        SetIfPresent(patch.IsLocked, value => customer.cari_cari_kilitli_flg = value, ref changed);
        SetIfPresent(patch.EInvoiceEnabled, value => customer.cari_efatura_fl = value, ref changed);
        SetIfPresent(patch.DefaultEInvoiceType, value => customer.cari_def_efatura_cinsi = value, ref changed);
        SetIfPresent(patch.EDespatchEnabled, value => customer.cari_eirsaliye_fl = value, ref changed);
        SetIfPresent(patch.DefaultEDespatchType, value => customer.cari_def_eirsaliye_cinsi = value, ref changed);
        SetIfPresent(patch.Website, value => customer.cari_wwwadresi = NormalizeText(value, 30, nameof(patch.Website)), ref changed);
        SetIfPresent(patch.Email, value => customer.cari_EMail = NormalizeText(value, 127, nameof(patch.Email)), ref changed);
        SetIfPresent(patch.MobilePhone, value => customer.cari_CepTel = NormalizeText(value, 20, nameof(patch.MobilePhone)), ref changed);
        SetIfPresent(patch.DefaultInputWarehouseNo, value => customer.cari_VarsayilanGirisDepo = ValidateNonNegative(value, nameof(patch.DefaultInputWarehouseNo)), ref changed);
        SetIfPresent(patch.DefaultOutputWarehouseNo, value => customer.cari_VarsayilanCikisDepo = ValidateNonNegative(value, nameof(patch.DefaultOutputWarehouseNo)), ref changed);
        SetIfPresent(patch.KepAddress, value => customer.cari_KEP_adresi = NormalizeText(value, 80, nameof(patch.KepAddress)), ref changed);
        SetIfPresent(patch.ReconciliationEmail, value => customer.cari_mutabakat_mail_adresi = NormalizeText(value, 80, nameof(patch.ReconciliationEmail)), ref changed);
        SetIfPresent(patch.MersisNo, value => customer.cari_mersis_no = NormalizeText(value, 25, nameof(patch.MersisNo)), ref changed);
        SetIfPresent(patch.TaxOfficeCode, value => customer.cari_vergidairekodu = NormalizeText(value, 10, nameof(patch.TaxOfficeCode)), ref changed);
        SetIfPresent(patch.RetailCustomer, value => customer.cari_Perakende_fl = value, ref changed);

        return changed;
    }

    private static bool ApplyCustomerAddressPatch(
        CARI_HESAP_ADRESLERI address,
        CustomerAddressPatchDto patch)
    {
        var changed = false;
        SetIfPresent(patch.IsPrintEnabled, value => address.adr_aprint_fl = value, ref changed);
        SetIfPresent(patch.Street, value => address.adr_cadde = NormalizeText(value, 50, nameof(patch.Street)), ref changed);
        SetIfPresent(patch.Neighborhood, value => address.adr_mahalle = NormalizeText(value, 50, nameof(patch.Neighborhood)), ref changed);
        SetIfPresent(patch.Avenue, value => address.adr_sokak = NormalizeText(value, 50, nameof(patch.Avenue)), ref changed);
        SetIfPresent(patch.Quarter, value => address.adr_Semt = NormalizeText(value, 25, nameof(patch.Quarter)), ref changed);
        SetIfPresent(patch.ApartmentNo, value => address.adr_Apt_No = NormalizeText(value, 10, nameof(patch.ApartmentNo)), ref changed);
        SetIfPresent(patch.ApartmentUnitNo, value => address.adr_Daire_No = NormalizeText(value, 10, nameof(patch.ApartmentUnitNo)), ref changed);
        SetIfPresent(patch.PostalCode, value => address.adr_posta_kodu = NormalizeText(value, 8, nameof(patch.PostalCode)), ref changed);
        SetIfPresent(patch.District, value => address.adr_ilce = NormalizeText(value, 50, nameof(patch.District)), ref changed);
        SetIfPresent(patch.City, value => address.adr_il = NormalizeText(value, 50, nameof(patch.City)), ref changed);
        SetIfPresent(patch.Country, value => address.adr_ulke = NormalizeText(value, 50, nameof(patch.Country)), ref changed);
        SetIfPresent(patch.AddressCode, value => address.adr_Adres_kodu = NormalizeText(value, 10, nameof(patch.AddressCode)), ref changed);
        SetIfPresent(patch.PhoneCountryCode, value => address.adr_tel_ulke_kodu = NormalizeText(value, 5, nameof(patch.PhoneCountryCode)), ref changed);
        SetIfPresent(patch.PhoneAreaCode, value => address.adr_tel_bolge_kodu = NormalizeText(value, 5, nameof(patch.PhoneAreaCode)), ref changed);
        SetIfPresent(patch.PhoneNo1, value => address.adr_tel_no1 = NormalizeText(value, 10, nameof(patch.PhoneNo1)), ref changed);
        SetIfPresent(patch.PhoneNo2, value => address.adr_tel_no2 = NormalizeText(value, 10, nameof(patch.PhoneNo2)), ref changed);
        SetIfPresent(patch.FaxNo, value => address.adr_tel_faxno = NormalizeText(value, 10, nameof(patch.FaxNo)), ref changed);
        SetIfPresent(patch.RepresentativeCode, value => address.adr_temsilci_kodu = NormalizeText(value, 25, nameof(patch.RepresentativeCode)), ref changed);
        SetIfPresent(patch.Note, value => address.adr_ozel_not = NormalizeText(value, 127, nameof(patch.Note)), ref changed);
        SetIfPresent(patch.Latitude, value => address.adr_gps_enlem = ValidateLatitude(value, nameof(patch.Latitude)), ref changed);
        SetIfPresent(patch.Longitude, value => address.adr_gps_boylam = ValidateLongitude(value, nameof(patch.Longitude)), ref changed);
        SetIfPresent(patch.EInvoiceAlias, value => address.adr_efatura_alias = NormalizeText(value, 120, nameof(patch.EInvoiceAlias)), ref changed);
        SetIfPresent(patch.EDespatchAlias, value => address.adr_eirsaliye_alias = NormalizeText(value, 120, nameof(patch.EDespatchAlias)), ref changed);
        SetIfPresent(patch.IsPassive, value => address.adr_iptal = value, ref changed);
        SetIfPresent(patch.IsHidden, value => address.adr_hidden = value, ref changed);
        SetIfPresent(patch.IsLocked, value => address.adr_kilitli = value, ref changed);

        return changed;
    }

    private static bool ApplyStockCardPatch(STOKLAR stock, StockCardPatchDto patch)
    {
        var changed = false;
        SetIfPresent(patch.Name, value => stock.sto_isim = NormalizeText(value, 127, nameof(patch.Name)), ref changed);
        SetIfPresent(patch.ShortName, value => stock.sto_kisa_ismi = NormalizeText(value, 50, nameof(patch.ShortName)), ref changed);
        SetIfPresent(patch.ForeignName, value => stock.sto_yabanci_isim = NormalizeText(value, 127, nameof(patch.ForeignName)), ref changed);
        SetIfPresent(patch.SupplierCode, value => stock.sto_sat_cari_kod = NormalizeText(value, 25, nameof(patch.SupplierCode)), ref changed);
        SetIfPresent(patch.StockType, value => stock.sto_cins = value, ref changed);
        SetIfPresent(patch.CurrencyType, value => stock.sto_doviz_cinsi = value, ref changed);
        SetIfPresent(patch.TrackingType, value => stock.sto_detay_takip = value, ref changed);
        SetIfPresent(patch.Unit1Name, value => stock.sto_birim1_ad = NormalizeText(value, 10, nameof(patch.Unit1Name)), ref changed);
        SetIfPresent(patch.Unit2Name, value => stock.sto_birim2_ad = NormalizeText(value, 10, nameof(patch.Unit2Name)), ref changed);
        SetIfPresent(patch.Unit3Name, value => stock.sto_birim3_ad = NormalizeText(value, 10, nameof(patch.Unit3Name)), ref changed);
        SetIfPresent(patch.Unit4Name, value => stock.sto_birim4_ad = NormalizeText(value, 10, nameof(patch.Unit4Name)), ref changed);
        SetIfPresent(patch.RetailTaxPointer, value => stock.sto_perakende_vergi = value, ref changed);
        SetIfPresent(patch.WholesaleTaxPointer, value => stock.sto_toptan_vergi = value, ref changed);
        SetIfPresent(patch.CategoryCode, value => stock.sto_kategori_kodu = NormalizeText(value, 25, nameof(patch.CategoryCode)), ref changed);
        SetIfPresent(patch.MainGroupCode, value => stock.sto_anagrup_kod = NormalizeText(value, 25, nameof(patch.MainGroupCode)), ref changed);
        SetIfPresent(patch.SubGroupCode, value => stock.sto_altgrup_kod = NormalizeText(value, 25, nameof(patch.SubGroupCode)), ref changed);
        SetIfPresent(patch.BrandCode, value => stock.sto_marka_kodu = NormalizeText(value, 25, nameof(patch.BrandCode)), ref changed);
        SetIfPresent(patch.SectorCode, value => stock.sto_sektor_kodu = NormalizeText(value, 25, nameof(patch.SectorCode)), ref changed);
        SetIfPresent(patch.RayonCode, value => stock.sto_reyon_kodu = NormalizeText(value, 25, nameof(patch.RayonCode)), ref changed);
        SetIfPresent(patch.ManufacturerCode, value => stock.sto_uretici_kodu = NormalizeText(value, 25, nameof(patch.ManufacturerCode)), ref changed);
        SetIfPresent(patch.ResponsibilityCode, value => stock.sto_urun_sorkod = NormalizeText(value, 25, nameof(patch.ResponsibilityCode)), ref changed);
        SetIfPresent(patch.ShelfCode, value => stock.sto_yer_kod = NormalizeText(value, 25, nameof(patch.ShelfCode)), ref changed);
        SetIfPresent(patch.Special1, value => stock.sto_special1 = NormalizeText(value, 4, nameof(patch.Special1)), ref changed);
        SetIfPresent(patch.Special2, value => stock.sto_special2 = NormalizeText(value, 4, nameof(patch.Special2)), ref changed);
        SetIfPresent(patch.Special3, value => stock.sto_special3 = NormalizeText(value, 4, nameof(patch.Special3)), ref changed);
        SetIfPresent(patch.SalesStopped, value => stock.sto_satis_dursun = ToByteFlag(value), ref changed);
        SetIfPresent(patch.OrderStopped, value => stock.sto_siparis_dursun = ToByteFlag(value), ref changed);
        SetIfPresent(patch.ReceivingStopped, value => stock.sto_malkabul_dursun = ToByteFlag(value), ref changed);
        SetIfPresent(patch.IsPassive, value => stock.sto_pasif_fl = value, ref changed);
        SetIfPresent(patch.DiscountDisabled, value => stock.sto_iskon_yapilamaz = value, ref changed);

        return changed;
    }

    private static void ApplyStockMovementHeaderPatch(
        STOK_HAREKETLERI row,
        StockMovementHeaderPatchDto patch)
    {
        if (patch.MovementDate.HasValue) row.sth_tarih = patch.MovementDate.Value.Date;
        if (patch.DocumentDate.HasValue) row.sth_belge_tarih = patch.DocumentDate.Value.Date;
        if (patch.GoodsAcceptanceDate.HasValue) row.sth_malkbl_sevk_tarihi = patch.GoodsAcceptanceDate.Value.Date;
        if (patch.DocumentNo is not null) row.sth_belge_no = NormalizeText(patch.DocumentNo, 50, nameof(patch.DocumentNo));
        if (patch.CustomerCode is not null) row.sth_cari_kodu = NormalizeText(patch.CustomerCode, 25, nameof(patch.CustomerCode));
        if (patch.InputWarehouseNo.HasValue) row.sth_giris_depo_no = ValidateNonNegative(patch.InputWarehouseNo.Value, nameof(patch.InputWarehouseNo));
        if (patch.OutputWarehouseNo.HasValue) row.sth_cikis_depo_no = ValidateNonNegative(patch.OutputWarehouseNo.Value, nameof(patch.OutputWarehouseNo));
        if (patch.ShippingWarehouseNo.HasValue) row.sth_nakliyedeposu = ValidateNonNegative(patch.ShippingWarehouseNo.Value, nameof(patch.ShippingWarehouseNo));
        if (patch.Description is not null) row.sth_aciklama = NormalizeText(patch.Description, 50, nameof(patch.Description));
        if (patch.MovementGroupCode1 is not null) row.sth_HareketGrupKodu1 = NormalizeText(patch.MovementGroupCode1, 25, nameof(patch.MovementGroupCode1));
        if (patch.MovementGroupCode2 is not null) row.sth_HareketGrupKodu2 = NormalizeText(patch.MovementGroupCode2, 25, nameof(patch.MovementGroupCode2));
        if (patch.MovementGroupCode3 is not null) row.sth_HareketGrupKodu3 = NormalizeText(patch.MovementGroupCode3, 25, nameof(patch.MovementGroupCode3));
        if (patch.CustomerResponsibilityCenter is not null) row.sth_cari_srm_merkezi = NormalizeText(patch.CustomerResponsibilityCenter, 25, nameof(patch.CustomerResponsibilityCenter));
        if (patch.StockResponsibilityCenter is not null) row.sth_stok_srm_merkezi = NormalizeText(patch.StockResponsibilityCenter, 25, nameof(patch.StockResponsibilityCenter));
        if (patch.ProjectCode is not null) row.sth_proje_kodu = NormalizeText(patch.ProjectCode, 25, nameof(patch.ProjectCode));
    }

    private static bool ApplyStockMovementLinePatch(
        STOK_HAREKETLERI row,
        StockMovementLinePatchDto patch)
    {
        var changed = false;
        SetIfPresent(patch.RowNo, value => row.sth_satirno = ValidateNonNegative(value, nameof(patch.RowNo)), ref changed);
        SetIfPresent(patch.GoodsAcceptanceDate, value => row.sth_malkbl_sevk_tarihi = value.Date, ref changed);
        SetIfPresent(patch.StockCode, value => row.sth_stok_kod = NormalizeText(value, 25, nameof(patch.StockCode)), ref changed);
        SetIfPresent(patch.UnitPointer, value => row.sth_birim_pntr = ValidateUnitPointer(value, nameof(patch.UnitPointer)), ref changed);
        SetIfPresent(patch.Quantity, value => row.sth_miktar = ValidateNonNegative(value, nameof(patch.Quantity)), ref changed);
        SetIfPresent(patch.SecondaryQuantity, value => row.sth_miktar2 = ValidateNonNegative(value, nameof(patch.SecondaryQuantity)), ref changed);
        SetIfPresent(patch.Amount, value => row.sth_tutar = ValidateNonNegative(value, nameof(patch.Amount)), ref changed);
        SetIfPresent(patch.Discount1, value => row.sth_iskonto1 = ValidateNonNegative(value, nameof(patch.Discount1)), ref changed);
        SetIfPresent(patch.Discount2, value => row.sth_iskonto2 = ValidateNonNegative(value, nameof(patch.Discount2)), ref changed);
        SetIfPresent(patch.Discount3, value => row.sth_iskonto3 = ValidateNonNegative(value, nameof(patch.Discount3)), ref changed);
        SetIfPresent(patch.Discount4, value => row.sth_iskonto4 = ValidateNonNegative(value, nameof(patch.Discount4)), ref changed);
        SetIfPresent(patch.Discount5, value => row.sth_iskonto5 = ValidateNonNegative(value, nameof(patch.Discount5)), ref changed);
        SetIfPresent(patch.Discount6, value => row.sth_iskonto6 = ValidateNonNegative(value, nameof(patch.Discount6)), ref changed);
        SetIfPresent(patch.Expense1, value => row.sth_masraf1 = ValidateNonNegative(value, nameof(patch.Expense1)), ref changed);
        SetIfPresent(patch.Expense2, value => row.sth_masraf2 = ValidateNonNegative(value, nameof(patch.Expense2)), ref changed);
        SetIfPresent(patch.Expense3, value => row.sth_masraf3 = ValidateNonNegative(value, nameof(patch.Expense3)), ref changed);
        SetIfPresent(patch.Expense4, value => row.sth_masraf4 = ValidateNonNegative(value, nameof(patch.Expense4)), ref changed);
        SetIfPresent(patch.ExpenseTaxPointer, value => row.sth_masraf_vergi_pntr = value, ref changed);
        SetIfPresent(patch.ExpenseTaxAmount, value => row.sth_masraf_vergi = ValidateNonNegative(value, nameof(patch.ExpenseTaxAmount)), ref changed);
        SetIfPresent(patch.TaxPointer, value => row.sth_vergi_pntr = value, ref changed);
        SetIfPresent(patch.TaxAmount, value => row.sth_vergi = ValidateNonNegative(value, nameof(patch.TaxAmount)), ref changed);
        SetIfPresent(patch.NetWeight, value => row.sth_netagirlik = ValidateNonNegative(value, nameof(patch.NetWeight)), ref changed);
        SetIfPresent(patch.GrossWeight, value => row.sth_brutagirlik = ValidateNonNegative(value, nameof(patch.GrossWeight)), ref changed);
        SetIfPresent(patch.Description, value => row.sth_aciklama = NormalizeText(value, 50, nameof(patch.Description)), ref changed);
        SetIfPresent(patch.Special1, value => row.sth_special1 = NormalizeText(value, 4, nameof(patch.Special1)), ref changed);
        SetIfPresent(patch.Special2, value => row.sth_special2 = NormalizeText(value, 4, nameof(patch.Special2)), ref changed);
        SetIfPresent(patch.Special3, value => row.sth_special3 = NormalizeText(value, 4, nameof(patch.Special3)), ref changed);
        SetIfPresent(patch.PartyCode, value => row.sth_parti_kodu = NormalizeText(value, 25, nameof(patch.PartyCode)), ref changed);
        SetIfPresent(patch.LotNo, value => row.sth_lot_no = ValidateNonNegative(value, nameof(patch.LotNo)), ref changed);
        SetIfPresent(patch.ProjectCode, value => row.sth_proje_kodu = NormalizeText(value, 25, nameof(patch.ProjectCode)), ref changed);
        SetIfPresent(patch.CustomerResponsibilityCenter, value => row.sth_cari_srm_merkezi = NormalizeText(value, 25, nameof(patch.CustomerResponsibilityCenter)), ref changed);
        SetIfPresent(patch.StockResponsibilityCenter, value => row.sth_stok_srm_merkezi = NormalizeText(value, 25, nameof(patch.StockResponsibilityCenter)), ref changed);
        SetIfPresent(patch.InputWarehouseNo, value => row.sth_giris_depo_no = ValidateNonNegative(value, nameof(patch.InputWarehouseNo)), ref changed);
        SetIfPresent(patch.OutputWarehouseNo, value => row.sth_cikis_depo_no = ValidateNonNegative(value, nameof(patch.OutputWarehouseNo)), ref changed);

        return changed;
    }

    private static void ApplyInventoryCountHeaderPatch(
        SAYIM_SONUCLARI row,
        InventoryCountHeaderPatchDto patch)
    {
        if (patch.DocumentDate.HasValue) row.sym_tarihi = patch.DocumentDate.Value.Date;
        if (patch.WarehouseNo.HasValue) row.sym_depono = ValidateNonNegative(patch.WarehouseNo.Value, nameof(patch.WarehouseNo));
        if (patch.Name is not null) row.sym_parti_kodu = NormalizeText(patch.Name, 25, nameof(patch.Name));
    }

    private static bool ApplyInventoryCountLinePatch(
        SAYIM_SONUCLARI row,
        InventoryCountLinePatchDto patch)
    {
        var changed = false;
        SetIfPresent(patch.RowNo, value => row.sym_satirno = ValidateNonNegative(value, nameof(patch.RowNo)), ref changed);
        SetIfPresent(patch.StockCode, value => row.sym_Stokkodu = NormalizeText(value, 25, nameof(patch.StockCode)), ref changed);
        SetIfPresent(patch.Barcode, value => row.sym_barkod = NormalizeText(value, 50, nameof(patch.Barcode)), ref changed);
        SetIfPresent(patch.UnitPointer, value => row.sym_birim_pntr = ValidateUnitPointer(value, nameof(patch.UnitPointer)), ref changed);
        SetIfPresent(patch.Quantity1, value => row.sym_miktar1 = ValidateNonNegative(value, nameof(patch.Quantity1)), ref changed);
        SetIfPresent(patch.Quantity2, value => row.sym_miktar2 = ValidateNonNegative(value, nameof(patch.Quantity2)), ref changed);
        SetIfPresent(patch.Quantity3, value => row.sym_miktar3 = ValidateNonNegative(value, nameof(patch.Quantity3)), ref changed);
        SetIfPresent(patch.Quantity4, value => row.sym_miktar4 = ValidateNonNegative(value, nameof(patch.Quantity4)), ref changed);
        SetIfPresent(patch.Quantity5, value => row.sym_miktar5 = ValidateNonNegative(value, nameof(patch.Quantity5)), ref changed);
        SetIfPresent(patch.RayonCode, value => row.sym_reyonkodu = NormalizeText(value, 4, nameof(patch.RayonCode)), ref changed);
        SetIfPresent(patch.CorridorCode, value => row.sym_koridorkodu = NormalizeText(value, 4, nameof(patch.CorridorCode)), ref changed);
        SetIfPresent(patch.ShelfCode, value => row.sym_rafkodu = NormalizeText(value, 4, nameof(patch.ShelfCode)), ref changed);
        SetIfPresent(patch.PartyCode, value => row.sym_parti_kodu = NormalizeText(value, 25, nameof(patch.PartyCode)), ref changed);
        SetIfPresent(patch.LotNo, value => row.sym_lot_no = ValidateNonNegative(value, nameof(patch.LotNo)), ref changed);
        SetIfPresent(patch.SerialNo, value => row.sym_serino = NormalizeText(value, 50, nameof(patch.SerialNo)), ref changed);
        SetIfPresent(patch.Special1, value => row.sym_special1 = NormalizeText(value, 4, nameof(patch.Special1)), ref changed);
        SetIfPresent(patch.Special2, value => row.sym_special2 = NormalizeText(value, 4, nameof(patch.Special2)), ref changed);
        SetIfPresent(patch.Special3, value => row.sym_special3 = NormalizeText(value, 4, nameof(patch.Special3)), ref changed);

        return changed;
    }

    private static bool ApplyBanknoteTrackPatch(
        BanknoteTrackEntity entity,
        BanknoteTrackPatchDto patch)
    {
        var changed = false;
        SetIfPresent(patch.BanknoteTrackDate, value => entity.BanknoteTrackDate = value.Date, ref changed);
        SetIfPresent(patch.WarehouseNo, value => entity.WarehouseNo = ValidateBanknoteTrackWarehouseNo(value), ref changed);
        SetIfPresent(patch.TotalAmount, value => entity.TotalAmount = ValidateNonNegative(value, nameof(patch.TotalAmount)), ref changed);
        SetIfPresent(patch.DeliveryTotalAmount, value => entity.DeliveryTotalAmount = ValidateNonNegative(value, nameof(patch.DeliveryTotalAmount)), ref changed);
        SetIfPresent(patch.Deliverer, value => entity.Deliverer = NormalizeText(value, 100, nameof(patch.Deliverer)), ref changed);
        SetIfPresent(patch.Receiver, value => entity.Receiver = NormalizeText(value, 100, nameof(patch.Receiver)), ref changed);

        return changed;
    }

    private static void ApplyCustomerMovementHeaderPatch(
        CARI_HESAP_HAREKETLERI row,
        CustomerMovementHeaderPatchDto patch)
    {
        if (patch.MovementDate.HasValue) row.cha_tarihi = patch.MovementDate.Value.Date;
        if (patch.DocumentDate.HasValue) row.cha_belge_tarih = patch.DocumentDate.Value.Date;
        if (patch.DocumentNo is not null) row.cha_belge_no = NormalizeText(patch.DocumentNo, 50, nameof(patch.DocumentNo));
        if (patch.CustomerCode is not null) row.cha_kod = NormalizeText(patch.CustomerCode, 25, nameof(patch.CustomerCode));
        if (patch.TurnoverCustomerCode is not null) row.cha_ciro_cari_kodu = NormalizeText(patch.TurnoverCustomerCode, 25, nameof(patch.TurnoverCustomerCode));
        if (patch.Description is not null) row.cha_aciklama = NormalizeText(patch.Description, 40, nameof(patch.Description));
        if (patch.SellerCode is not null) row.cha_satici_kodu = NormalizeText(patch.SellerCode, 25, nameof(patch.SellerCode));
        if (patch.ProjectCode is not null) row.cha_projekodu = NormalizeText(patch.ProjectCode, 25, nameof(patch.ProjectCode));
        if (patch.ResponsibilityCenter is not null) row.cha_srmrkkodu = NormalizeText(patch.ResponsibilityCenter, 25, nameof(patch.ResponsibilityCenter));
    }

    private static bool ApplyCustomerMovementLinePatch(
        CARI_HESAP_HAREKETLERI row,
        CustomerMovementLinePatchDto patch)
    {
        var changed = false;
        SetIfPresent(patch.RowNo, value => row.cha_satir_no = ValidateNonNegative(value, nameof(patch.RowNo)), ref changed);
        SetIfPresent(patch.CustomerCode, value => row.cha_kod = NormalizeText(value, 25, nameof(patch.CustomerCode)), ref changed);
        SetIfPresent(patch.TurnoverCustomerCode, value => row.cha_ciro_cari_kodu = NormalizeText(value, 25, nameof(patch.TurnoverCustomerCode)), ref changed);
        SetIfPresent(patch.Quantity, value => row.cha_miktari = ValidateNonNegative(value, nameof(patch.Quantity)), ref changed);
        SetIfPresent(patch.Amount, value => row.cha_meblag = ValidateNonNegative(value, nameof(patch.Amount)), ref changed);
        SetIfPresent(patch.SubAmount, value => row.cha_aratoplam = ValidateNonNegative(value, nameof(patch.SubAmount)), ref changed);
        SetIfPresent(patch.DueDay, value => row.cha_vade = ValidateNonNegative(value, nameof(patch.DueDay)), ref changed);
        SetIfPresent(patch.Discount1, value => row.cha_ft_iskonto1 = ValidateNonNegative(value, nameof(patch.Discount1)), ref changed);
        SetIfPresent(patch.Discount2, value => row.cha_ft_iskonto2 = ValidateNonNegative(value, nameof(patch.Discount2)), ref changed);
        SetIfPresent(patch.Discount3, value => row.cha_ft_iskonto3 = ValidateNonNegative(value, nameof(patch.Discount3)), ref changed);
        SetIfPresent(patch.Discount4, value => row.cha_ft_iskonto4 = ValidateNonNegative(value, nameof(patch.Discount4)), ref changed);
        SetIfPresent(patch.Discount5, value => row.cha_ft_iskonto5 = ValidateNonNegative(value, nameof(patch.Discount5)), ref changed);
        SetIfPresent(patch.Discount6, value => row.cha_ft_iskonto6 = ValidateNonNegative(value, nameof(patch.Discount6)), ref changed);
        SetIfPresent(patch.Expense1, value => row.cha_ft_masraf1 = ValidateNonNegative(value, nameof(patch.Expense1)), ref changed);
        SetIfPresent(patch.Expense2, value => row.cha_ft_masraf2 = ValidateNonNegative(value, nameof(patch.Expense2)), ref changed);
        SetIfPresent(patch.Expense3, value => row.cha_ft_masraf3 = ValidateNonNegative(value, nameof(patch.Expense3)), ref changed);
        SetIfPresent(patch.Expense4, value => row.cha_ft_masraf4 = ValidateNonNegative(value, nameof(patch.Expense4)), ref changed);
        SetIfPresent(patch.Tax1, value => row.cha_vergi1 = ValidateNonNegative(value, nameof(patch.Tax1)), ref changed);
        SetIfPresent(patch.Tax2, value => row.cha_vergi2 = ValidateNonNegative(value, nameof(patch.Tax2)), ref changed);
        SetIfPresent(patch.Tax3, value => row.cha_vergi3 = ValidateNonNegative(value, nameof(patch.Tax3)), ref changed);
        SetIfPresent(patch.Tax4, value => row.cha_vergi4 = ValidateNonNegative(value, nameof(patch.Tax4)), ref changed);
        SetIfPresent(patch.Tax5, value => row.cha_vergi5 = ValidateNonNegative(value, nameof(patch.Tax5)), ref changed);
        SetIfPresent(patch.Description, value => row.cha_aciklama = NormalizeText(value, 40, nameof(patch.Description)), ref changed);
        SetIfPresent(patch.Special1, value => row.cha_special1 = NormalizeText(value, 4, nameof(patch.Special1)), ref changed);
        SetIfPresent(patch.Special2, value => row.cha_special2 = NormalizeText(value, 4, nameof(patch.Special2)), ref changed);
        SetIfPresent(patch.Special3, value => row.cha_special3 = NormalizeText(value, 4, nameof(patch.Special3)), ref changed);
        SetIfPresent(patch.SellerCode, value => row.cha_satici_kodu = NormalizeText(value, 25, nameof(patch.SellerCode)), ref changed);
        SetIfPresent(patch.ProjectCode, value => row.cha_projekodu = NormalizeText(value, 25, nameof(patch.ProjectCode)), ref changed);
        SetIfPresent(patch.ResponsibilityCenter, value => row.cha_srmrkkodu = NormalizeText(value, 25, nameof(patch.ResponsibilityCenter)), ref changed);

        return changed;
    }

    private static void ApplyCompanyOrderHeaderPatch(
        SIPARISLER row,
        CompanyOrderHeaderPatchDto patch)
    {
        if (patch.OrderDate.HasValue) row.sip_tarih = patch.OrderDate.Value.Date;
        if (patch.DeliveryDate.HasValue) row.sip_teslim_tarih = patch.DeliveryDate.Value.Date;
        if (patch.DocumentDate.HasValue) row.sip_belge_tarih = patch.DocumentDate.Value.Date;
        if (patch.DocumentNo is not null) row.sip_belgeno = NormalizeText(patch.DocumentNo, 50, nameof(patch.DocumentNo));
        if (patch.CustomerCode is not null) row.sip_musteri_kod = NormalizeText(patch.CustomerCode, 25, nameof(patch.CustomerCode));
        if (patch.WarehouseNo.HasValue) row.sip_depono = ValidateNonNegative(patch.WarehouseNo.Value, nameof(patch.WarehouseNo));
        if (patch.SellerCode is not null) row.sip_satici_kod = NormalizeText(patch.SellerCode, 25, nameof(patch.SellerCode));
        if (patch.Description1 is not null) row.sip_aciklama = NormalizeText(patch.Description1, 50, nameof(patch.Description1));
        if (patch.Description2 is not null) row.sip_aciklama2 = NormalizeText(patch.Description2, 50, nameof(patch.Description2));
        if (patch.DeliveryType is not null) row.sip_teslimturu = NormalizeText(patch.DeliveryType, 4, nameof(patch.DeliveryType));
        if (patch.AddressNo.HasValue) row.sip_adresno = ValidateNonNegative(patch.AddressNo.Value, nameof(patch.AddressNo));
        if (patch.CurrencyType.HasValue) row.sip_doviz_cinsi = patch.CurrencyType.Value;
        if (patch.CurrencyRate.HasValue) row.sip_doviz_kuru = ValidateNonNegative(patch.CurrencyRate.Value, nameof(patch.CurrencyRate));
        if (patch.AlternativeCurrencyRate.HasValue) row.sip_alt_doviz_kuru = ValidateNonNegative(patch.AlternativeCurrencyRate.Value, nameof(patch.AlternativeCurrencyRate));
        if (patch.CanBeCalled.HasValue) row.sip_cagrilabilir_fl = patch.CanBeCalled.Value;
        if (patch.IsClosed.HasValue) row.sip_kapat_fl = patch.IsClosed.Value;
        if (patch.CloseReasonCode is not null) row.sip_kapatmanedenkod = NormalizeText(patch.CloseReasonCode, 25, nameof(patch.CloseReasonCode));
        if (patch.ProjectCode is not null) row.sip_projekodu = NormalizeText(patch.ProjectCode, 25, nameof(patch.ProjectCode));
        if (patch.CustomerResponsibilityCenter is not null) row.sip_cari_sormerk = NormalizeText(patch.CustomerResponsibilityCenter, 25, nameof(patch.CustomerResponsibilityCenter));
        if (patch.StockResponsibilityCenter is not null) row.sip_stok_sormerk = NormalizeText(patch.StockResponsibilityCenter, 25, nameof(patch.StockResponsibilityCenter));
    }

    private static bool ApplyCompanyOrderLinePatch(
        SIPARISLER row,
        CompanyOrderLinePatchDto patch)
    {
        var changed = false;
        SetIfPresent(patch.RowNo, value => row.sip_satirno = ValidateNonNegative(value, nameof(patch.RowNo)), ref changed);
        SetIfPresent(patch.DeliveryDate, value => row.sip_teslim_tarih = value.Date, ref changed);
        SetIfPresent(patch.StockCode, value => row.sip_stok_kod = NormalizeText(value, 25, nameof(patch.StockCode)), ref changed);
        SetIfPresent(patch.UnitPointer, value => row.sip_birim_pntr = ValidateUnitPointer(value, nameof(patch.UnitPointer)), ref changed);
        SetIfPresent(patch.Quantity, value => row.sip_miktar = ValidateNonNegative(value, nameof(patch.Quantity)), ref changed);
        SetIfPresent(patch.DeliveredQuantity, value => row.sip_teslim_miktar = ValidateNonNegative(value, nameof(patch.DeliveredQuantity)), ref changed);
        SetIfPresent(patch.UnitPrice, value => row.sip_b_fiyat = ValidateNonNegative(value, nameof(patch.UnitPrice)), ref changed);
        SetIfPresent(patch.Amount, value => row.sip_tutar = ValidateNonNegative(value, nameof(patch.Amount)), ref changed);
        SetIfPresent(patch.PriceListNo, value => row.sip_fiyat_liste_no = ValidateNonNegative(value, nameof(patch.PriceListNo)), ref changed);
        SetIfPresent(patch.ValidUntil, value => row.sip_gecerlilik_tarihi = value.Date, ref changed);
        SetIfPresent(patch.ReservedQuantity, value => row.sip_rezervasyon_miktari = ValidateNonNegative(value, nameof(patch.ReservedQuantity)), ref changed);
        SetIfPresent(patch.DeliveredFromReservation, value => row.sip_rezerveden_teslim_edilen = ValidateNonNegative(value, nameof(patch.DeliveredFromReservation)), ref changed);
        SetIfPresent(patch.Discount1, value => row.sip_iskonto_1 = ValidateNonNegative(value, nameof(patch.Discount1)), ref changed);
        SetIfPresent(patch.Discount2, value => row.sip_iskonto_2 = ValidateNonNegative(value, nameof(patch.Discount2)), ref changed);
        SetIfPresent(patch.Discount3, value => row.sip_iskonto_3 = ValidateNonNegative(value, nameof(patch.Discount3)), ref changed);
        SetIfPresent(patch.Discount4, value => row.sip_iskonto_4 = ValidateNonNegative(value, nameof(patch.Discount4)), ref changed);
        SetIfPresent(patch.Discount5, value => row.sip_iskonto_5 = ValidateNonNegative(value, nameof(patch.Discount5)), ref changed);
        SetIfPresent(patch.Discount6, value => row.sip_iskonto_6 = ValidateNonNegative(value, nameof(patch.Discount6)), ref changed);
        SetIfPresent(patch.Expense1, value => row.sip_masraf_1 = ValidateNonNegative(value, nameof(patch.Expense1)), ref changed);
        SetIfPresent(patch.Expense2, value => row.sip_masraf_2 = ValidateNonNegative(value, nameof(patch.Expense2)), ref changed);
        SetIfPresent(patch.Expense3, value => row.sip_masraf_3 = ValidateNonNegative(value, nameof(patch.Expense3)), ref changed);
        SetIfPresent(patch.Expense4, value => row.sip_masraf_4 = ValidateNonNegative(value, nameof(patch.Expense4)), ref changed);
        SetIfPresent(patch.TaxPointer, value => row.sip_vergi_pntr = value, ref changed);
        SetIfPresent(patch.TaxAmount, value => row.sip_vergi = ValidateNonNegative(value, nameof(patch.TaxAmount)), ref changed);
        SetIfPresent(patch.Description1, value => row.sip_aciklama = NormalizeText(value, 50, nameof(patch.Description1)), ref changed);
        SetIfPresent(patch.Description2, value => row.sip_aciklama2 = NormalizeText(value, 50, nameof(patch.Description2)), ref changed);
        SetIfPresent(patch.Special1, value => row.sip_special1 = NormalizeText(value, 4, nameof(patch.Special1)), ref changed);
        SetIfPresent(patch.Special2, value => row.sip_special2 = NormalizeText(value, 4, nameof(patch.Special2)), ref changed);
        SetIfPresent(patch.Special3, value => row.sip_special3 = NormalizeText(value, 4, nameof(patch.Special3)), ref changed);
        SetIfPresent(patch.PackageCode, value => row.sip_paket_kod = NormalizeText(value, 25, nameof(patch.PackageCode)), ref changed);
        SetIfPresent(patch.PartyCode, value => row.sip_parti_kodu = NormalizeText(value, 25, nameof(patch.PartyCode)), ref changed);
        SetIfPresent(patch.LotNo, value => row.sip_lot_no = ValidateNonNegative(value, nameof(patch.LotNo)), ref changed);
        SetIfPresent(patch.ProjectCode, value => row.sip_projekodu = NormalizeText(value, 25, nameof(patch.ProjectCode)), ref changed);
        SetIfPresent(patch.CustomerResponsibilityCenter, value => row.sip_cari_sormerk = NormalizeText(value, 25, nameof(patch.CustomerResponsibilityCenter)), ref changed);
        SetIfPresent(patch.StockResponsibilityCenter, value => row.sip_stok_sormerk = NormalizeText(value, 25, nameof(patch.StockResponsibilityCenter)), ref changed);
        SetIfPresent(patch.CanBeCalled, value => row.sip_cagrilabilir_fl = value, ref changed);
        SetIfPresent(patch.IsClosed, value => row.sip_kapat_fl = value, ref changed);
        SetIfPresent(patch.CloseReasonCode, value => row.sip_kapatmanedenkod = NormalizeText(value, 25, nameof(patch.CloseReasonCode)), ref changed);

        return changed;
    }

    private static void ApplyWarehouseOrderHeaderPatch(
        DEPOLAR_ARASI_SIPARISLER row,
        WarehouseOrderHeaderPatchDto patch)
    {
        if (patch.OrderDate.HasValue) row.ssip_tarih = patch.OrderDate.Value.Date;
        if (patch.DeliveryDate.HasValue) row.ssip_teslim_tarih = patch.DeliveryDate.Value.Date;
        if (patch.DocumentDate.HasValue) row.ssip_belge_tarih = patch.DocumentDate.Value.Date;
        if (patch.DocumentNo is not null) row.ssip_belgeno = NormalizeText(patch.DocumentNo, 50, nameof(patch.DocumentNo));
        if (patch.InWarehouseNo.HasValue) row.ssip_girdepo = ValidateNonNegative(patch.InWarehouseNo.Value, nameof(patch.InWarehouseNo));
        if (patch.OutWarehouseNo.HasValue) row.ssip_cikdepo = ValidateNonNegative(patch.OutWarehouseNo.Value, nameof(patch.OutWarehouseNo));
        if (patch.Description is not null) row.ssip_aciklama = NormalizeText(patch.Description, 50, nameof(patch.Description));
        if (patch.IsClosed.HasValue) row.ssip_kapat_fl = patch.IsClosed.Value;
        if (patch.CloseReasonCode is not null) row.ssip_kapatmanedenkod = NormalizeText(patch.CloseReasonCode, 25, nameof(patch.CloseReasonCode));
        if (patch.ProjectCode is not null) row.ssip_projekodu = NormalizeText(patch.ProjectCode, 25, nameof(patch.ProjectCode));
        if (patch.ResponsibilityCenter is not null) row.ssip_sormerkezi = NormalizeText(patch.ResponsibilityCenter, 25, nameof(patch.ResponsibilityCenter));
    }

    private static bool ApplyWarehouseOrderLinePatch(
        DEPOLAR_ARASI_SIPARISLER row,
        WarehouseOrderLinePatchDto patch)
    {
        var changed = false;
        SetIfPresent(patch.RowNo, value => row.ssip_satirno = ValidateNonNegative(value, nameof(patch.RowNo)), ref changed);
        SetIfPresent(patch.DeliveryDate, value => row.ssip_teslim_tarih = value.Date, ref changed);
        SetIfPresent(patch.StockCode, value => row.ssip_stok_kod = NormalizeText(value, 25, nameof(patch.StockCode)), ref changed);
        SetIfPresent(patch.UnitPointer, value => row.ssip_birim_pntr = ValidateUnitPointer(value, nameof(patch.UnitPointer)), ref changed);
        SetIfPresent(patch.Quantity, value => row.ssip_miktar = ValidateNonNegative(value, nameof(patch.Quantity)), ref changed);
        SetIfPresent(patch.DeliveredQuantity, value => row.ssip_teslim_miktar = ValidateNonNegative(value, nameof(patch.DeliveredQuantity)), ref changed);
        SetIfPresent(patch.UnitPrice, value => row.ssip_b_fiyat = ValidateNonNegative(value, nameof(patch.UnitPrice)), ref changed);
        SetIfPresent(patch.Amount, value => row.ssip_tutar = ValidateNonNegative(value, nameof(patch.Amount)), ref changed);
        SetIfPresent(patch.Description, value => row.ssip_aciklama = NormalizeText(value, 50, nameof(patch.Description)), ref changed);
        SetIfPresent(patch.PriceListNo, value => row.ssip_fiyat_liste_no = ValidateNonNegative(value, nameof(patch.PriceListNo)), ref changed);
        SetIfPresent(patch.ValidUntil, value => row.ssip_gecerlilik_tarihi = value.Date, ref changed);
        SetIfPresent(patch.ReservedQuantity, value => row.ssip_rezervasyon_miktari = ValidateNonNegative(value, nameof(patch.ReservedQuantity)), ref changed);
        SetIfPresent(patch.DeliveredFromReservation, value => row.ssip_rezerveden_teslim_edilen = ValidateNonNegative(value, nameof(patch.DeliveredFromReservation)), ref changed);
        SetIfPresent(patch.Special1, value => row.ssip_special1 = NormalizeText(value, 4, nameof(patch.Special1)), ref changed);
        SetIfPresent(patch.Special2, value => row.ssip_special2 = NormalizeText(value, 4, nameof(patch.Special2)), ref changed);
        SetIfPresent(patch.Special3, value => row.ssip_special3 = NormalizeText(value, 4, nameof(patch.Special3)), ref changed);
        SetIfPresent(patch.InWarehouseNo, value => row.ssip_girdepo = ValidateNonNegative(value, nameof(patch.InWarehouseNo)), ref changed);
        SetIfPresent(patch.OutWarehouseNo, value => row.ssip_cikdepo = ValidateNonNegative(value, nameof(patch.OutWarehouseNo)), ref changed);
        SetIfPresent(patch.IsClosed, value => row.ssip_kapat_fl = value, ref changed);
        SetIfPresent(patch.CloseReasonCode, value => row.ssip_kapatmanedenkod = NormalizeText(value, 25, nameof(patch.CloseReasonCode)), ref changed);
        SetIfPresent(patch.PackageCode, value => row.ssip_paket_kod = NormalizeText(value, 25, nameof(patch.PackageCode)), ref changed);
        SetIfPresent(patch.ProjectCode, value => row.ssip_projekodu = NormalizeText(value, 25, nameof(patch.ProjectCode)), ref changed);
        SetIfPresent(patch.ResponsibilityCenter, value => row.ssip_sormerkezi = NormalizeText(value, 25, nameof(patch.ResponsibilityCenter)), ref changed);

        return changed;
    }

    private static void EnsureSingleStockMovementDocument(IReadOnlyCollection<STOK_HAREKETLERI> rows)
    {
        var documentCount = rows
            .Select(row => new
            {
                row.sth_evrakno_seri,
                row.sth_evrakno_sira,
                row.sth_evraktip,
                row.sth_cins,
                row.sth_normal_iade,
                row.sth_giris_depo_no,
                row.sth_cikis_depo_no
            })
            .Distinct()
            .Count();

        if (documentCount > 1)
        {
            throw CreateMikroDocumentAmbiguousConflict();
        }
    }

    internal static IReadOnlyCollection<IReadOnlyCollection<STOK_HAREKETLERI>> GroupStockMovementDocuments(
        IEnumerable<STOK_HAREKETLERI> rows) =>
        rows
            .GroupBy(row => new
            {
                row.sth_evrakno_seri,
                row.sth_evrakno_sira,
                row.sth_evraktip,
                row.sth_cins,
                row.sth_normal_iade,
                row.sth_giris_depo_no,
                row.sth_cikis_depo_no
            })
            .Select(group => (IReadOnlyCollection<STOK_HAREKETLERI>)group
                .OrderBy(row => row.sth_satirno)
                .ThenBy(row => row.sth_stok_kod)
                .ThenBy(row => row.sth_Guid)
                .ToArray())
            .ToArray();

    private static void EnsureSingleCustomerMovementDocument(IReadOnlyCollection<CARI_HESAP_HAREKETLERI> rows)
    {
        var documentCount = rows
            .Select(row => new
            {
                row.cha_evrakno_seri,
                row.cha_evrakno_sira,
                row.cha_evrak_tip,
                row.cha_cinsi,
                row.cha_normal_Iade
            })
            .Distinct()
            .Count();

        if (documentCount > 1)
        {
            throw CreateMikroDocumentAmbiguousConflict();
        }
    }

    internal static IReadOnlyCollection<IReadOnlyCollection<CARI_HESAP_HAREKETLERI>> GroupCustomerMovementDocuments(
        IEnumerable<CARI_HESAP_HAREKETLERI> rows) =>
        rows
            .GroupBy(row => new
            {
                row.cha_evrakno_seri,
                row.cha_evrakno_sira,
                row.cha_evrak_tip,
                row.cha_cinsi,
                row.cha_normal_Iade
            })
            .Select(group => (IReadOnlyCollection<CARI_HESAP_HAREKETLERI>)group
                .OrderBy(row => row.cha_satir_no)
                .ThenBy(row => row.cha_kod)
                .ThenBy(row => row.cha_Guid)
                .ToArray())
            .ToArray();

    private static void EnsureSingleCompanyOrderDocument(IReadOnlyCollection<SIPARISLER> rows)
    {
        var documentCount = rows
            .Select(row => new
            {
                row.sip_tip,
                row.sip_cins,
                row.sip_evrakno_seri,
                row.sip_evrakno_sira,
                row.sip_depono,
                row.sip_musteri_kod
            })
            .Distinct()
            .Count();

        if (documentCount > 1)
        {
            throw CreateMikroDocumentAmbiguousConflict();
        }
    }

    internal static IReadOnlyCollection<IReadOnlyCollection<SIPARISLER>> GroupCompanyOrderDocuments(
        IEnumerable<SIPARISLER> rows) =>
        rows
            .GroupBy(row => new
            {
                row.sip_tip,
                row.sip_cins,
                row.sip_evrakno_seri,
                row.sip_evrakno_sira,
                row.sip_depono,
                row.sip_musteri_kod
            })
            .Select(group => (IReadOnlyCollection<SIPARISLER>)group
                .OrderBy(row => row.sip_satirno)
                .ThenBy(row => row.sip_stok_kod)
                .ThenBy(row => row.sip_Guid)
                .ToArray())
            .ToArray();

    private static void EnsureSingleWarehouseOrderDocument(IReadOnlyCollection<DEPOLAR_ARASI_SIPARISLER> rows)
    {
        var documentCount = rows
            .Select(row => new
            {
                row.ssip_evrakno_seri,
                row.ssip_evrakno_sira,
                row.ssip_girdepo,
                row.ssip_cikdepo
            })
            .Distinct()
            .Count();

        if (documentCount > 1)
        {
            throw CreateMikroDocumentAmbiguousConflict();
        }
    }

    internal static IReadOnlyCollection<IReadOnlyCollection<DEPOLAR_ARASI_SIPARISLER>> GroupWarehouseOrderDocuments(
        IEnumerable<DEPOLAR_ARASI_SIPARISLER> rows) =>
        rows
            .GroupBy(row => new
            {
                row.ssip_evrakno_seri,
                row.ssip_evrakno_sira,
                row.ssip_girdepo,
                row.ssip_cikdepo
            })
            .Select(group => (IReadOnlyCollection<DEPOLAR_ARASI_SIPARISLER>)group
                .OrderBy(row => row.ssip_satirno)
                .ThenBy(row => row.ssip_stok_kod)
                .ThenBy(row => row.ssip_Guid)
                .ToArray())
            .ToArray();

    private static MikroDocumentCandidateDto MapStockMovementCandidate(StockMovementDocumentDto document)
    {
        var header = document.Header;
        return new MikroDocumentCandidateDto(
            "stock-movement",
            "Stok Hareket Evraki",
            "STOK_HAREKETLERI",
            header.DocumentSerie,
            header.DocumentOrderNo,
            header.DocumentType,
            ResolveStockDocumentTypeName(header.DocumentType, header.NormalReturn),
            header.MovementTypes,
            header.MovementTypes.Select(ResolveStockMovementTypeName).ToArray(),
            header.MovementKind,
            ResolveStockMovementKindName(header.MovementKind),
            header.NormalReturn,
            ResolveNormalReturnName(header.NormalReturn),
            null,
            string.Empty,
            null,
            string.Empty,
            header.MovementDate ?? header.DocumentDate,
            header.CustomerCode,
            header.CustomerTitle,
            null,
            string.Empty,
            header.InputWarehouseNo,
            header.InputWarehouseName,
            header.OutputWarehouseNo,
            header.OutputWarehouseName,
            header.LineCount,
            header.TotalQuantity,
            header.TotalAmount);
    }

    private static MikroDocumentCandidateDto MapCustomerMovementCandidate(CustomerMovementDocumentDto document)
    {
        var header = document.Header;
        return new MikroDocumentCandidateDto(
            "customer-movement",
            "Cari Hareket Evraki",
            "CARI_HESAP_HAREKETLERI",
            header.DocumentSerie,
            header.DocumentOrderNo,
            header.DocumentType,
            ResolveCustomerDocumentTypeName(header.DocumentType),
            header.MovementTypes,
            header.MovementTypes.Select(ResolveCustomerMovementTypeName).ToArray(),
            header.MovementKind,
            ResolveCustomerMovementKindName(header.MovementKind),
            header.NormalReturn,
            ResolveNormalReturnName(header.NormalReturn),
            null,
            string.Empty,
            null,
            string.Empty,
            header.MovementDate ?? header.DocumentDate,
            header.CustomerCode,
            header.CustomerTitle,
            null,
            string.Empty,
            null,
            string.Empty,
            null,
            string.Empty,
            header.LineCount,
            header.TotalQuantity,
            header.TotalAmount);
    }

    private static MikroDocumentCandidateDto MapCompanyOrderCandidate(CompanyOrderDocumentDto document)
    {
        var header = document.Header;
        return new MikroDocumentCandidateDto(
            "company-order",
            "Firma Siparis Evraki",
            "SIPARISLER",
            header.DocumentSerie,
            header.DocumentOrderNo,
            null,
            string.Empty,
            Array.Empty<byte>(),
            Array.Empty<string>(),
            null,
            string.Empty,
            null,
            string.Empty,
            header.OrderType,
            ResolveOrderTypeName(header.OrderType),
            header.OrderKind,
            ResolveOrderKindName(header.OrderKind),
            header.OrderDate ?? header.DocumentDate,
            header.CustomerCode,
            header.CustomerTitle,
            header.WarehouseNo,
            header.WarehouseName,
            null,
            string.Empty,
            null,
            string.Empty,
            header.LineCount,
            header.TotalQuantity,
            header.TotalAmount);
    }

    private static MikroDocumentCandidateDto MapWarehouseOrderCandidate(WarehouseOrderDocumentDto document)
    {
        var header = document.Header;
        return new MikroDocumentCandidateDto(
            "warehouse-order",
            "Depo Siparis Evraki",
            "DEPOLAR_ARASI_SIPARISLER",
            header.DocumentSerie,
            header.DocumentOrderNo,
            null,
            string.Empty,
            Array.Empty<byte>(),
            Array.Empty<string>(),
            null,
            string.Empty,
            null,
            string.Empty,
            null,
            string.Empty,
            null,
            string.Empty,
            header.OrderDate ?? header.DocumentDate,
            string.Empty,
            string.Empty,
            null,
            string.Empty,
            header.InWarehouseNo,
            header.InWarehouseName,
            header.OutWarehouseNo,
            header.OutWarehouseName,
            header.LineCount,
            header.TotalQuantity,
            header.TotalAmount);
    }

    internal static string ResolveStockDocumentTypeName(byte documentType, byte normalReturn) =>
        documentType switch
        {
            0 => "Depo Çıkış Fişi",
            1 => normalReturn == 1 ? "Çıkış İrsaliyesi (İade)" : "Çıkış İrsaliyesi",
            2 => "Depolar Arası Sevk Fişi",
            3 => normalReturn == 1 ? "Giriş Faturası (İade)" : "Giriş Faturası",
            4 => normalReturn == 1 ? "Çıkış Faturası (İade)" : "Çıkış Faturası",
            5 => "İthalat Masrafları Dağıtım Dekontu",
            6 => "Stok Virman Fişi",
            7 => "Üretim Fişi",
            8 => "İlave Enflasyon Maliyet Fişi",
            9 => "Stoklara İlave Maliyet Yedirme Fişi",
            10 => "Antrepolardan Mal Millileştirme Fişi",
            11 => "Antrepolar Arası Transfer Fişi",
            12 => "Depo Giriş Fişi",
            13 => normalReturn == 1 ? "Giriş İrsaliyesi (İade)" : "Giriş İrsaliyesi",
            14 => "Fason Fişi",
            15 => "Depolar Arası Satış Fişi",
            16 => "Gider Pusulası Fişi",
            17 => normalReturn == 1 ? "Depo İade Evrakı" : "Depolar Arası Nakliye Fişi",
            18 => "Stoktan Demirbaşa Virman Dekontu",
            _ => $"Mikro Stok Evrak Tipi {documentType}"
        };

    internal static string ResolveCustomerDocumentTypeName(byte documentType) =>
        documentType switch
        {
            0 => "Alış Faturası",
            1 => "Tahsilat Makbuzu",
            2 => "Kasa Tahsilat Fişi",
            3 => "Senet Giriş Bordrosu",
            4 => "Çek Giriş Bordrosu",
            5 => "Portföydeki Çek Karşılığı Nakit Tahsilat Bordrosu",
            6 => "Portföydeki Senet Karşılığı Nakit Tahsilat Bordrosu",
            7 => "Bankadan Para Çekme",
            8 => "Bankaya Para Yatırma",
            9 => "Kredi Virman",
            10 => "Kredi Kabul",
            11 => "Tahsile Çek Çıkış Bordrosu",
            12 => "Tahsilden Karşılıksız Çek İade Bordrosu",
            13 => "Tahsilden Çek İade Bordrosu",
            14 => "Tahsilden Çek Ödendi Bordrosu",
            15 => "Tahsile Senet Çıkış Bordrosu",
            16 => "Tahsilden Protestolu Senet İade Bordrosu",
            17 => "Tahsilden Senet İade Bordrosu",
            18 => "Tahsilden Senet Ödendi Bordrosu",
            19 => "Teminata Çek Çıkış Bordrosu",
            20 => "Teminattan Karşılıksız Çek İade Bordrosu",
            21 => "Teminattan Çek İade Bordrosu",
            22 => "Teminattan Çek Ödendi Bordrosu",
            23 => "Teminata Senet Çıkış Bordrosu",
            24 => "Teminattan Protestolu Senet İade Bordrosu",
            25 => "Teminattan Senet İade Bordrosu",
            26 => "Teminattan Senet Ödendi Bordrosu",
            27 => "Firma Çekleri Ödendi Bordrosu",
            28 => "Firma Senetleri Ödendi Bordrosu",
            29 => "Açılış Fişi",
            30 => "Değerli Kağıtlar Açılış Fişi",
            31 => "Borç Dekontu",
            32 => "Alacak Dekontu",
            33 => "Genel Amaçlı Virman Dekontu",
            34 => "Bankaya Gelen Havale Fişi",
            35 => "Bankadan Gönderilen Havale Fişi",
            36 => "Bankadan Firma Senedi Ödeme Fişi",
            37 => "Kasa Masraf Fişi",
            38 => "Bankadan Firma Çeki Ödeme Fişi",
            39 => "Protestolu Senet İade Giriş Bordrosu",
            40 => "Karşılıksız Çek İade Giriş Bordrosu",
            41 => "Mevduattan Karşılıksız Çek İade Giriş Bordrosu",
            42 => "Mevduattan Protestolu Senet İade Giriş Bordrosu",
            43 => "Çek İade Giriş Bordrosu",
            44 => "Senet İade Giriş Bordrosu",
            45 => "Protestolu Senet İade Çıkış Bordrosu",
            46 => "Karşılıksız Çek İade Çıkış Bordrosu",
            47 => "Çek İade Çıkış Bordrosu",
            48 => "Senet İade Çıkış Bordrosu",
            49 => "Kasadan Verilen Ödeme Emrini Kapatma Fişi",
            50 => "Bankadan Verilen Ödeme Emrini Kapatma Fişi",
            51 => "Firma Kredi Kartı Ödeme Fişi",
            52 => "Kasadan Alınan Ödeme Sözünü Kapatma Fişi",
            53 => "Bankadan Alınan Ödeme Sözünü Kapatma Fişi",
            54 => "Müşteri Kredi Kartı Ödeme Fişi",
            55 => "Alınan Gider Makbuzu",
            56 => "Alınan Serbest Meslek Makbuzu",
            57 => "Cariler Arası Virman Dekontu",
            58 => "Bankalar Arası Virman Dekontu",
            59 => "Kur Farkları Virman Dekontu",
            60 => "Pos Satış Hasılatı Dağılım Virman Dekontu",
            61 => "Gider Pusulası",
            62 => "Karşılıksız Portföyden Portföye Transfer Fişi",
            63 => "Satış Faturası",
            64 => "Tediye Makbuzu",
            65 => "Kasa Tediye Fişi",
            66 => "Senet Çıkış Bordrosu",
            67 => "Çek Çıkış Bordrosu",
            68 => "Protestolu Portföydeki Senet Karşılığı Nakit Fişi",
            69 => "Karşılıksız Portföydeki Çek Karşılığı Nakit Fişi",
            70 => "Kasalar Arası Çek Transfer Fişi",
            71 => "Kasalar Arası Senet Transfer Fişi",
            72 => "Kasalar Arası Karşılıksız Çek Transfer Fişi",
            73 => "Kasalar Arası Protestolu Senet Transfer Fişi",
            74 => "Karşılıksız Çıkan Çek Transfer Fişi",
            75 => "Ödenmeyen Senet Transfer Fişi",
            76 => "Kredi Kartı Masraf Virman Dekontu",
            77 => "Bankalar Arası Çek Transferi",
            78 => "Tahsildeki Senedi Cariye İade Bordrosu",
            79 => "Teminattaki Senedi Cariye İade Bordrosu",
            80 => "Tahsildeki Çeki Cariye İade Bordrosu",
            81 => "Teminattaki Çeki Cariye İade Bordrosu",
            82 => "Ödeme Emri Giriş Bordrosu",
            83 => "Ödeme Emri Çıkış Bordrosu",
            84 => "Tahsildeki Protestolu Senedi Cariye İade Bordrosu",
            85 => "Teminattaki Protestolu Senedi Cariye İade Bordrosu",
            86 => "Tahsildeki Karşılıksız Çeki Cariye İade Bordrosu",
            87 => "Teminattaki Karşılıksız Çeki Cariye İade Bordrosu",
            88 => "Kesilen Serbest Meslek Makbuzu",
            89 => "Döviz Alış Belgesi",
            90 => "Döviz Satış Belgesi",
            91 => "Grup Şirketler Arası Virman Dekontu",
            92 => "Firma Havale Emri Kapatma",
            93 => "Müşteri Havale Sözü Kapatma",
            94 => "Personel Tahakkuku Virman Dekontu",
            95 => "İthalat Masrafları Dağıtım Dekontu",
            96 => "Finansal Kiralama Sözleşme Evrağı",
            97 => "Cari Vade Farkı Sıfırlama Fişi",
            98 => "Tahsil Edilen Avans Makbuzu",
            99 => "Ödenen Avans Makbuzu",
            100 => "Cari Borç Dekontu",
            101 => "Cari Alacak Dekontu",
            102 => "Değişik Dövizli Değerli Kağıtları Değerleme Dekontu",
            103 => "Müşteri Kredi Kartı İade Çıkış Bordrosu",
            104 => "Bankalar Arası Ödeme Emirleri Transfer Bordrosu",
            105 => "Alternatif Döviz Dönüşüm Farkı Virman Dekontu",
            106 => "Amortisman Giderleştirme Virman Dekontu",
            107 => "Hizmet Maliyeti Yansıtma Dekontu",
            108 => "Kredi Sözleşmesi Kabul Fişi",
            109 => "Kredi Sözleşmesi Taksit Ödeme Fişi",
            110 => "Kasalar Arası Virman Dekontu",
            111 => "Kredi Kabul Virman Dekontu",
            112 => "Kredi Geri Ödeme Virman Dekontu",
            113 => "Kredi Gider Tahakkuku Virman Dekontu",
            114 => "Kredi Anapara Vadesi Değişim Virman Dekontu",
            115 => "Kredi Gideri Vadesi Değişim Virman Dekontu",
            116 => "Döneme Yayılan Hizmet Giderleştirme/Gelirleştirme Dekontu",
            117 => "Döneme Yayılan Hizmet Gelecek Yıldan Gelecek Aylara Aktarma Dekontu",
            118 => "Firma Kredi Kartı İade Giriş Bordrosu",
            119 => "Teminat Mektubu Giriş Bordrosu",
            120 => "Teminat Mektubu Çıkış Bordrosu",
            121 => "Depozito Giriş Bordrosu",
            122 => "Depozito Çıkış Bordrosu",
            123 => "Depozito Çeklerinin Portföye Alınması Bordrosu",
            124 => "Depozito Senetlerinin Portföye Alınması Bordrosu",
            125 => "Teminat Mektubu İade Çıkış Bordrosu",
            126 => "Teminat Mektubu İade Giriş Bordrosu",
            127 => "Depozito İade Çıkış Bordrosu",
            128 => "Depozito İade Giriş Bordrosu",
            129 => "Ödendiden Tahsile Müşteri Kredi Kartı İade Fişi",
            130 => "Firma Reel Kredi Kartı Dönem Kesinleştirme Virman Dekontu",
            131 => "Firma Reel Kredi Kartı Ödeme Virman Dekontu",
            132 => "Müşteri Ödeme Sözü İade Çıkış Bordrosu",
            133 => "Kısmen Ödenen Senet Transfer Fişi",
            134 => "Müşteri Havale Sözü İade Çıkış Bordrosu",
            135 => "Kısmen Ödenen Çek Kasalar Arası Transfer Fişi",
            136 => "Kısmen Ödenen Karşılıksız Çek Kasalar Arası Transfer Fişi",
            137 => "Stoktan Demirbaşa Virman Dekontu",
            _ => $"Mikro Cari Evrak Tipi {documentType}"
        };

    internal static string ResolveStockMovementTypeName(byte movementType) =>
        movementType switch
        {
            0 => "Giriş",
            1 => "Çıkış",
            2 => "Depolar Arası",
            _ => $"Hareket Tipi {movementType}"
        };

    internal static string ResolveCustomerMovementTypeName(byte movementType) =>
        movementType switch
        {
            0 => "Borç",
            1 => "Alacak",
            2 => "Borç-Alacak",
            _ => $"Hareket Tipi {movementType}"
        };

    internal static string ResolveStockMovementKindName(byte movementKind) =>
        movementKind switch
        {
            0 => "Toptan",
            1 => "Perakende",
            2 => "Dış Ticaret",
            3 => "Stok Virman",
            4 => "Fire",
            5 => "Sarf",
            6 => "Transfer",
            7 => "Üretim",
            8 => "Fason",
            9 => "Değer Farkı",
            10 => "Sayım",
            11 => "Stok Devir",
            12 => "İthalat/İhracat",
            13 => "Hal İçin",
            14 => "Müstahsil",
            15 => "Müstahsil Değer Farkı",
            16 => "Halden Alış",
            17 => "Gider Pusulası",
            _ => $"Cins {movementKind}"
        };

    internal static string ResolveCustomerMovementKindName(byte movementKind) =>
        movementKind switch
        {
            0 => "Nakit",
            1 => "Müşteri Çeki",
            2 => "Müşteri Senedi",
            3 => "Firma Çeki",
            4 => "Firma Senedi",
            5 => "Dekont",
            6 => "Toptan Fatura",
            7 => "Perakende Fatura",
            8 => "Hizmet Faturası",
            9 => "Serbest Meslek Makbuzu",
            10 => "Vade Farkı Faturası",
            11 => "Kur Farkı Faturası",
            12 => "Fason Faturası",
            13 => "Dış Ticaret Faturası",
            14 => "Demirbaş Faturası",
            15 => "Değer Farkı Faturası",
            16 => "Devir",
            17 => "Müşteri Havale Sözü",
            18 => "Müşteri Ödeme Sözü",
            19 => "Müşteri Kredi Kartı",
            20 => "Firma Havale Emri",
            21 => "Firma Ödeme Emri",
            22 => "Firma Kredi Kartı",
            23 => "Vade Farkı Sıfırlama",
            24 => "Hal İçin Fatura",
            25 => "Müstahsil Faturası",
            26 => "Gider Pusulası",
            27 => "Gider Makbuzu",
            28 => "İthalat Masraf Faturası",
            29 => "İthalat/İhracat Faturası",
            30 => "Finansal Kiralama Sözleşmesi",
            31 => "Finansal Kiralama Faturası",
            32 => "FUTURE_2",
            33 => "Avans Makbuzu",
            34 => "Müstahsil Değer Farkı",
            35 => "Halden Alış Faturası",
            36 => "Hediye Çeki Faturası",
            37 => "Müşteri Teminat Mektubu",
            38 => "Firma Teminat Mektubu",
            39 => "Depozito Çeki",
            40 => "Depozito Senedi",
            41 => "Firma Reel Kredi Kartı",
            _ => $"Cins {movementKind}"
        };

    internal static string ResolveNormalReturnName(byte normalReturn) =>
        normalReturn switch
        {
            0 => "Normal",
            1 => "İade",
            _ => $"İade Kodu {normalReturn}"
        };

    internal static string ResolveOrderTypeName(byte orderType) =>
        orderType switch
        {
            0 => "Alınan Firma Siparişi (Müşteri)",
            1 => "Verilen Firma Siparişi (Satıcı)",
            _ => $"Sipariş Tipi {orderType}"
        };

    internal static string ResolveOrderKindName(byte orderKind) =>
        orderKind switch
        {
            0 => "Normal Sipariş",
            1 => "Konsinye Sipariş",
            2 => "Proforma Sipariş",
            3 => "İthalat / İhracat Siparişi",
            4 => "Fason Sipariş",
            5 => "Dahili Sarf Siparişi",
            6 => "Depolar Arası Sipariş",
            7 => "Satınalma Talebi",
            8 => "Üretim Talebi",
            9 => "İş Emri",
            10 => "Fason Talebi",
            _ => $"Sipariş Cinsi {orderKind}"
        };

    private static void EnsureSingleInventoryCountDocument(IReadOnlyCollection<SAYIM_SONUCLARI> rows)
    {
        var documentCount = rows
            .Select(row => new
            {
                row.sym_tarihi,
                row.sym_depono,
                row.sym_evrakno
            })
            .Distinct()
            .Count();

        if (documentCount > 1)
        {
            throw new InvalidOperationException(
                "More than one inventory count document matched. Add warehouse no, document no and document date filters.");
        }
    }

    private static void EnsureInventoryCountRowsAreEditable(IReadOnlyCollection<SAYIM_SONUCLARI> rows)
    {
        if (rows.Any(row => row.sym_kilitli == true))
        {
            throw new InvalidOperationException("Inventory count document is locked and can not be updated.");
        }
    }

    private static void ValidateStockMovementLookup(StockMovementDocumentLookupRequest request)
    {
        _ = NormalizeRequiredText(request.DocumentSerie, 20, nameof(request.DocumentSerie));
        if (request.DocumentOrderNo < 0)
        {
            throw new ArgumentException("Document order no can not be negative.", nameof(request.DocumentOrderNo));
        }

        if (request.WarehouseNo is <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }
    }

    private static void ValidateInventoryCountLookup(InventoryCountDocumentLookupRequest request)
    {
        if (request.WarehouseNo <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }

        if (request.DocumentNo < 0)
        {
            throw new ArgumentException("Document no can not be negative.", nameof(request.DocumentNo));
        }

        if (request.DocumentDate == default)
        {
            throw new ArgumentException("Document date is required.", nameof(request.DocumentDate));
        }
    }

    private static void ValidateInventoryCountSearch(InventoryCountDocumentSearchRequest request)
    {
        if (request.WarehouseNo is <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }

        if (request.DocumentNo < 0)
        {
            throw new ArgumentException("Document no can not be negative.", nameof(request.DocumentNo));
        }
    }

    private static void ValidateBanknoteTrackLookup(BanknoteTrackEditingLookupRequest request)
    {
        if (request.BanknoteTrackId == Guid.Empty)
        {
            throw new ArgumentException("Banknote track id is required.", nameof(request.BanknoteTrackId));
        }

        if (request.WarehouseNo <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }
    }

    private static void ValidateCustomerMovementLookup(CustomerMovementDocumentLookupRequest request)
    {
        _ = NormalizeRequiredText(request.DocumentSerie, 20, nameof(request.DocumentSerie));
        if (request.DocumentOrderNo < 0)
        {
            throw new ArgumentException("Document order no can not be negative.", nameof(request.DocumentOrderNo));
        }

        if (request.CustomerCode is not null)
        {
            _ = NormalizeText(request.CustomerCode, 25, nameof(request.CustomerCode));
        }
    }

    private static void ValidateCompanyOrderLookup(CompanyOrderDocumentLookupRequest request)
    {
        _ = NormalizeRequiredText(request.DocumentSerie, 20, nameof(request.DocumentSerie));
        if (request.DocumentOrderNo < 0)
        {
            throw new ArgumentException("Document order no can not be negative.", nameof(request.DocumentOrderNo));
        }

        if (request.WarehouseNo is <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }

        if (request.CustomerCode is not null)
        {
            _ = NormalizeText(request.CustomerCode, 25, nameof(request.CustomerCode));
        }
    }

    private static void ValidateWarehouseOrderLookup(WarehouseOrderDocumentLookupRequest request)
    {
        _ = NormalizeRequiredText(request.DocumentSerie, 20, nameof(request.DocumentSerie));
        if (request.DocumentOrderNo < 0)
        {
            throw new ArgumentException("Document order no can not be negative.", nameof(request.DocumentOrderNo));
        }

        if (request.WarehouseNo is <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }

        if (request.InWarehouseNo is <= 0)
        {
            throw new ArgumentException("In warehouse no must be greater than zero.", nameof(request.InWarehouseNo));
        }

        if (request.OutWarehouseNo is <= 0)
        {
            throw new ArgumentException("Out warehouse no must be greater than zero.", nameof(request.OutWarehouseNo));
        }
    }

    private static void ValidateStockSalesPriceRequest(UpsertStockSalesPriceRequest request)
    {
        ValidateStockSalesPriceKey(
            request.WarehouseNo,
            request.PriceListNo,
            request.PaymentPlanNo,
            request.UnitPointer);

        if (double.IsNaN(request.Price) || double.IsInfinity(request.Price) || request.Price <= 0d)
        {
            throw new ArgumentException("Price must be a finite value greater than zero.", nameof(request.Price));
        }
    }

    private async Task<IReadOnlyList<BulkWarehouseTarget>> ResolveBulkWarehouseTargetsAsync(
        IReadOnlyCollection<int> requestedWarehouseNos,
        bool applyToAllActiveWarehouses,
        CancellationToken cancellationToken)
    {
        var requested = requestedWarehouseNos
            .Where(warehouseNo => warehouseNo > 0)
            .Distinct()
            .OrderBy(warehouseNo => warehouseNo)
            .ToArray();
        if (!applyToAllActiveWarehouses && requested.Length == 0)
        {
            throw new ArgumentException(
                "At least one warehouse must be selected when applyToAllActiveWarehouses is false.",
                nameof(requestedWarehouseNos));
        }

        if (requested.Length > 500)
        {
            throw new ArgumentException("At most 500 warehouses can be selected.", nameof(requestedWarehouseNos));
        }

        var query = mikroWriteDbContext.DEPOLARs
            .AsNoTracking()
            .Where(item =>
                item.dep_no.HasValue &&
                item.dep_no.Value > 0 &&
                item.dep_iptal != true &&
                item.dep_hidden != true);
        if (!applyToAllActiveWarehouses)
        {
            query = query.Where(item => requested.Contains(item.dep_no!.Value));
        }

        var targets = await query
            .OrderBy(item => item.dep_no)
            .Select(item => new BulkWarehouseTarget(
                item.dep_no!.Value,
                item.dep_adi ?? string.Empty))
            .ToArrayAsync(cancellationToken);
        if (targets.Length == 0)
        {
            throw new KeyNotFoundException("No active warehouse was found for the bulk operation.");
        }

        if (!applyToAllActiveWarehouses && targets.Length != requested.Length)
        {
            var found = targets.Select(item => item.WarehouseNo).ToHashSet();
            var missing = requested.Where(warehouseNo => !found.Contains(warehouseNo));
            throw new KeyNotFoundException(
                $"Active warehouse was not found: {string.Join(", ", missing)}");
        }

        return targets;
    }

    private static void ValidateStockSalesPriceKey(
        int warehouseNo,
        int priceListNo,
        int paymentPlanNo,
        byte unitPointer)
    {
        if (warehouseNo <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(warehouseNo));
        }

        if (priceListNo <= 0)
        {
            throw new ArgumentException("Price list no must be greater than zero.", nameof(priceListNo));
        }

        if (paymentPlanNo < 0)
        {
            throw new ArgumentException("Payment plan no can not be negative.", nameof(paymentPlanNo));
        }

        _ = ValidateUnitPointer(unitPointer, nameof(unitPointer));
    }

    private sealed record BulkWarehouseTarget(int WarehouseNo, string WarehouseName);

    private static void ValidateStockMovementUpdate(UpdateStockMovementDocumentRequest request)
    {
        if (request.Lines is null)
        {
            throw new ArgumentException("Lines collection is required.", nameof(request.Lines));
        }

        var duplicateLine = request.Lines
            .GroupBy(line => line.MovementGuid)
            .FirstOrDefault(group => group.Key == Guid.Empty || group.Count() > 1)
            ?.Key;

        if (duplicateLine is not null)
        {
            throw new ArgumentException("Line movement guid values must be unique and non-empty.", nameof(request.Lines));
        }
    }

    private static void ValidateInventoryCountUpdate(UpdateInventoryCountDocumentRequest request)
    {
        if (request.Lines is null)
        {
            throw new ArgumentException("Lines collection is required.", nameof(request.Lines));
        }

        var duplicateLine = request.Lines
            .GroupBy(line => line.CountGuid)
            .FirstOrDefault(group => group.Key == Guid.Empty || group.Count() > 1)
            ?.Key;

        if (duplicateLine is not null)
        {
            throw new ArgumentException("Line count guid values must be unique and non-empty.", nameof(request.Lines));
        }
    }

    private static void ValidateBanknoteTrackUpdate(UpdateBanknoteTrackDocumentRequest request)
    {
        if (request.Patch is null)
        {
            throw new ArgumentException("Patch is required.", nameof(request.Patch));
        }

        if (!HasBanknoteTrackPatch(request.Patch))
        {
            throw new ArgumentException("At least one banknote track field must be provided.", nameof(request.Patch));
        }

        if (request.Patch.BanknoteTrackDate is { } banknoteTrackDate &&
            banknoteTrackDate == default)
        {
            throw new ArgumentException("Banknote track date can not be default.", nameof(request.Patch.BanknoteTrackDate));
        }

        if (request.Patch.WarehouseNo is <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.Patch.WarehouseNo));
        }
    }

    private static void ValidateCustomerMovementUpdate(UpdateCustomerMovementDocumentRequest request)
    {
        if (request.Lines is null)
        {
            throw new ArgumentException("Lines collection is required.", nameof(request.Lines));
        }

        var duplicateLine = request.Lines
            .GroupBy(line => line.MovementGuid)
            .FirstOrDefault(group => group.Key == Guid.Empty || group.Count() > 1)
            ?.Key;

        if (duplicateLine is not null)
        {
            throw new ArgumentException("Line movement guid values must be unique and non-empty.", nameof(request.Lines));
        }
    }

    private static void ValidateCompanyOrderUpdate(UpdateCompanyOrderDocumentRequest request)
    {
        if (request.Lines is null)
        {
            throw new ArgumentException("Lines collection is required.", nameof(request.Lines));
        }

        var duplicateLine = request.Lines
            .GroupBy(line => line.OrderGuid)
            .FirstOrDefault(group => group.Key == Guid.Empty || group.Count() > 1)
            ?.Key;

        if (duplicateLine is not null)
        {
            throw new ArgumentException("Line order guid values must be unique and non-empty.", nameof(request.Lines));
        }
    }

    private static void ValidateWarehouseOrderUpdate(UpdateWarehouseOrderDocumentRequest request)
    {
        if (request.Lines is null)
        {
            throw new ArgumentException("Lines collection is required.", nameof(request.Lines));
        }

        var duplicateLine = request.Lines
            .GroupBy(line => line.OrderGuid)
            .FirstOrDefault(group => group.Key == Guid.Empty || group.Count() > 1)
            ?.Key;

        if (duplicateLine is not null)
        {
            throw new ArgumentException("Line order guid values must be unique and non-empty.", nameof(request.Lines));
        }
    }

    private static bool HasStockMovementHeaderPatch(StockMovementHeaderPatchDto patch) =>
        patch.MovementDate.HasValue ||
        patch.DocumentDate.HasValue ||
        patch.GoodsAcceptanceDate.HasValue ||
        patch.DocumentNo is not null ||
        patch.CustomerCode is not null ||
        patch.InputWarehouseNo.HasValue ||
        patch.OutputWarehouseNo.HasValue ||
        patch.ShippingWarehouseNo.HasValue ||
        patch.Description is not null ||
        patch.MovementGroupCode1 is not null ||
        patch.MovementGroupCode2 is not null ||
        patch.MovementGroupCode3 is not null ||
        patch.CustomerResponsibilityCenter is not null ||
        patch.StockResponsibilityCenter is not null ||
        patch.ProjectCode is not null;

    private static bool HasInventoryCountHeaderPatch(InventoryCountHeaderPatchDto patch) =>
        patch.DocumentDate.HasValue ||
        patch.WarehouseNo.HasValue ||
        patch.Name is not null;

    private static bool HasBanknoteTrackPatch(BanknoteTrackPatchDto patch) =>
        patch.BanknoteTrackDate.HasValue ||
        patch.WarehouseNo.HasValue ||
        patch.TotalAmount.HasValue ||
        patch.DeliveryTotalAmount.HasValue ||
        patch.Deliverer is not null ||
        patch.Receiver is not null;

    private static bool HasCustomerMovementHeaderPatch(CustomerMovementHeaderPatchDto patch) =>
        patch.MovementDate.HasValue ||
        patch.DocumentDate.HasValue ||
        patch.DocumentNo is not null ||
        patch.CustomerCode is not null ||
        patch.TurnoverCustomerCode is not null ||
        patch.Description is not null ||
        patch.SellerCode is not null ||
        patch.ProjectCode is not null ||
        patch.ResponsibilityCenter is not null;

    private static bool HasCompanyOrderHeaderPatch(CompanyOrderHeaderPatchDto patch) =>
        patch.OrderDate.HasValue ||
        patch.DeliveryDate.HasValue ||
        patch.DocumentDate.HasValue ||
        patch.DocumentNo is not null ||
        patch.CustomerCode is not null ||
        patch.WarehouseNo.HasValue ||
        patch.SellerCode is not null ||
        patch.Description1 is not null ||
        patch.Description2 is not null ||
        patch.DeliveryType is not null ||
        patch.AddressNo.HasValue ||
        patch.CurrencyType.HasValue ||
        patch.CurrencyRate.HasValue ||
        patch.AlternativeCurrencyRate.HasValue ||
        patch.CanBeCalled.HasValue ||
        patch.IsClosed.HasValue ||
        patch.CloseReasonCode is not null ||
        patch.ProjectCode is not null ||
        patch.CustomerResponsibilityCenter is not null ||
        patch.StockResponsibilityCenter is not null;

    private static bool HasWarehouseOrderHeaderPatch(WarehouseOrderHeaderPatchDto patch) =>
        patch.OrderDate.HasValue ||
        patch.DeliveryDate.HasValue ||
        patch.DocumentDate.HasValue ||
        patch.DocumentNo is not null ||
        patch.InWarehouseNo.HasValue ||
        patch.OutWarehouseNo.HasValue ||
        patch.Description is not null ||
        patch.IsClosed.HasValue ||
        patch.CloseReasonCode is not null ||
        patch.ProjectCode is not null ||
        patch.ResponsibilityCenter is not null;

    private static bool HasWarehouseCardPatch(WarehouseCardPatchDto patch) =>
        patch.Name is not null ||
        patch.GroupCode is not null ||
        patch.WarehouseType.HasValue ||
        patch.ShipmentAutoPriceType.HasValue ||
        patch.MovementType.HasValue ||
        patch.AccountingCode is not null ||
        patch.ResponsibilityCenter is not null ||
        patch.ProjectCode is not null ||
        patch.Special1 is not null ||
        patch.Special2 is not null ||
        patch.Special3 is not null ||
        patch.ShipmentAppliedPriceNo.HasValue ||
        patch.LockDate.HasValue ||
        patch.Street is not null ||
        patch.Neighborhood is not null ||
        patch.Avenue is not null ||
        patch.Quarter is not null ||
        patch.ApartmentNo is not null ||
        patch.ApartmentUnitNo is not null ||
        patch.PostalCode is not null ||
        patch.District is not null ||
        patch.City is not null ||
        patch.Country is not null ||
        patch.AddressCode is not null ||
        patch.Latitude.HasValue ||
        patch.Longitude.HasValue ||
        patch.AuthorizedEmail is not null ||
        patch.PhoneCountryCode is not null ||
        patch.PhoneAreaCode is not null ||
        patch.PhoneNo1 is not null ||
        patch.PhoneNo2 is not null ||
        patch.FaxNo is not null ||
        patch.ExcludedFromInventory.HasValue ||
        patch.DetailTrackingType.HasValue ||
        patch.RegionCode is not null ||
        patch.OutgoingEDespatchEnabled.HasValue ||
        patch.IncomingEDespatchEnabled.HasValue ||
        patch.IsPassive.HasValue ||
        patch.IsHidden.HasValue ||
        patch.IsLocked.HasValue;

    private static bool HasCustomerCardPatch(CustomerCardPatchDto patch) =>
        patch.Title1 is not null ||
        patch.Title2 is not null ||
        patch.Special1 is not null ||
        patch.Special2 is not null ||
        patch.Special3 is not null ||
        patch.MovementType.HasValue ||
        patch.ConnectionType.HasValue ||
        patch.PurchaseStockType.HasValue ||
        patch.SalesStockType.HasValue ||
        patch.AccountingCode is not null ||
        patch.AccountingCode1 is not null ||
        patch.AccountingCode2 is not null ||
        patch.CurrencyType.HasValue ||
        patch.CurrencyType1.HasValue ||
        patch.CurrencyType2.HasValue ||
        patch.TaxOffice is not null ||
        patch.TaxOfficeNo is not null ||
        patch.RegistryNo is not null ||
        patch.TaxNo is not null ||
        patch.SalesPriceListNo.HasValue ||
        patch.PaymentType.HasValue ||
        patch.PaymentDay.HasValue ||
        patch.PaymentPlanNo.HasValue ||
        patch.OptionDay.HasValue ||
        patch.InvoiceAddressNo.HasValue ||
        patch.ShippingAddressNo.HasValue ||
        patch.ParentCustomerCode is not null ||
        patch.SectorCode is not null ||
        patch.RegionCode is not null ||
        patch.GroupCode is not null ||
        patch.RepresentativeCode is not null ||
        patch.IsClosed.HasValue ||
        patch.IsLocked.HasValue ||
        patch.EInvoiceEnabled.HasValue ||
        patch.DefaultEInvoiceType.HasValue ||
        patch.EDespatchEnabled.HasValue ||
        patch.DefaultEDespatchType.HasValue ||
        patch.Website is not null ||
        patch.Email is not null ||
        patch.MobilePhone is not null ||
        patch.DefaultInputWarehouseNo.HasValue ||
        patch.DefaultOutputWarehouseNo.HasValue ||
        patch.KepAddress is not null ||
        patch.ReconciliationEmail is not null ||
        patch.MersisNo is not null ||
        patch.TaxOfficeCode is not null ||
        patch.RetailCustomer.HasValue;

    private static bool HasCustomerAddressPatch(CustomerAddressPatchDto patch) =>
        patch.IsPrintEnabled.HasValue ||
        patch.Street is not null ||
        patch.Neighborhood is not null ||
        patch.Avenue is not null ||
        patch.Quarter is not null ||
        patch.ApartmentNo is not null ||
        patch.ApartmentUnitNo is not null ||
        patch.PostalCode is not null ||
        patch.District is not null ||
        patch.City is not null ||
        patch.Country is not null ||
        patch.AddressCode is not null ||
        patch.PhoneCountryCode is not null ||
        patch.PhoneAreaCode is not null ||
        patch.PhoneNo1 is not null ||
        patch.PhoneNo2 is not null ||
        patch.FaxNo is not null ||
        patch.RepresentativeCode is not null ||
        patch.Note is not null ||
        patch.Latitude.HasValue ||
        patch.Longitude.HasValue ||
        patch.EInvoiceAlias is not null ||
        patch.EDespatchAlias is not null ||
        patch.IsPassive.HasValue ||
        patch.IsHidden.HasValue ||
        patch.IsLocked.HasValue;

    private static STOKLAR? ResolveStock(IReadOnlyDictionary<string, STOKLAR> stocks, string? stockCode) =>
        !string.IsNullOrWhiteSpace(stockCode) && stocks.TryGetValue(stockCode, out var stock)
            ? stock
            : null;

    private static CARI_HESAPLAR? ResolveCustomer(IReadOnlyDictionary<string, CARI_HESAPLAR> customers, string? customerCode) =>
        !string.IsNullOrWhiteSpace(customerCode) && customers.TryGetValue(customerCode, out var customer)
            ? customer
            : null;

    private static string ResolveWarehouseName(IReadOnlyDictionary<int, string> warehouses, int? warehouseNo) =>
        warehouseNo.HasValue && warehouses.TryGetValue(warehouseNo.Value, out var name)
            ? name
            : string.Empty;

    private static byte NormalizeUnitPointer(byte? unitPointer) =>
        unitPointer is >= 1 and <= 4 ? unitPointer.Value : (byte)1;

    private static string ResolveUnitName(byte unitPointer, STOKLAR? stock) =>
        unitPointer switch
        {
            2 => stock?.sto_birim2_ad ?? stock?.sto_birim1_ad ?? string.Empty,
            3 => stock?.sto_birim3_ad ?? stock?.sto_birim1_ad ?? string.Empty,
            4 => stock?.sto_birim4_ad ?? stock?.sto_birim1_ad ?? string.Empty,
            _ => stock?.sto_birim1_ad ?? string.Empty
        };

    private static string BuildCustomerTitle(CARI_HESAPLAR? customer) =>
        customer is null
            ? string.Empty
            : string.Join(
                " ",
                new[] { customer.cari_unvan1, customer.cari_unvan2 }
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .Select(value => value!.Trim()));

    private static string NormalizeRequiredText(string value, int maxLength, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Value is required.", parameterName);
        }

        return NormalizeText(value, maxLength, parameterName);
    }

    private static string NormalizeText(string value, int maxLength, string parameterName)
    {
        var normalized = value.Trim();
        if (normalized.Length > maxLength)
        {
            throw new ArgumentException($"Value can not be longer than {maxLength} characters.", parameterName);
        }

        return normalized;
    }

    private void EnsureMicroDocumentEditingDatabaseMode(string detail)
    {
        var mode = mikroWriteRoutingOptions.CurrentValue.MicroDocumentEditing;
        if (mode == MikroWriteMode.Database)
        {
            return;
        }

        if (mode is MikroWriteMode.MikroApi or MikroWriteMode.DualShadow)
        {
            throw new NotSupportedException(
                $"MikroWriteRouting:MicroDocumentEditing mode '{mode}' is not wired for this operation. {detail}");
        }

        throw new InvalidOperationException(
            $"Unsupported MikroWriteRouting:MicroDocumentEditing mode '{mode}'.");
    }

    private static void ValidateUpdateUser(int warehouseNo)
    {
        if (warehouseNo < 0)
        {
            throw new ArgumentException("Current user warehouse no can not be negative.", nameof(warehouseNo));
        }
    }

    private static int ValidateNonNegative(int value, string parameterName)
    {
        if (value < 0)
        {
            throw new ArgumentException("Value can not be negative.", parameterName);
        }

        return value;
    }

    private static int ValidateBanknoteTrackWarehouseNo(int value)
    {
        if (value <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", "WarehouseNo");
        }

        return value;
    }

    private static double ValidateNonNegative(double value, string parameterName)
    {
        if (value < 0d)
        {
            throw new ArgumentException("Value can not be negative.", parameterName);
        }

        return value;
    }

    private static double ValidateLatitude(double value, string parameterName)
    {
        if (double.IsNaN(value) || double.IsInfinity(value) || value is < -90d or > 90d)
        {
            throw new ArgumentException("Latitude must be between -90 and 90.", parameterName);
        }

        return value;
    }

    private static double ValidateLongitude(double value, string parameterName)
    {
        if (double.IsNaN(value) || double.IsInfinity(value) || value is < -180d or > 180d)
        {
            throw new ArgumentException("Longitude must be between -180 and 180.", parameterName);
        }

        return value;
    }

    private static byte ValidateUnitPointer(byte value, string parameterName)
    {
        if (value is < 1 or > 4)
        {
            throw new ArgumentException("Unit pointer must be between 1 and 4.", parameterName);
        }

        return value;
    }

    private static short ResolveMikroUserNo(int warehouseNo) =>
        warehouseNo is > 0 and <= short.MaxValue
            ? Convert.ToInt16(warehouseNo)
            : FallbackMikroUserNo;

    private static byte ToByteFlag(bool value) => value ? (byte)1 : (byte)0;

    private static bool ToBool(byte? value) => value.GetValueOrDefault() != 0;

    private static void SetIfPresent<T>(T? value, Action<T> setter, ref bool changed)
        where T : struct
    {
        if (!value.HasValue)
        {
            return;
        }

        setter(value.Value);
        changed = true;
    }

    private async Task SaveDocumentDeleteChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw CreateMikroDocumentChangedConflict(exception);
        }
    }

    private static OperationConflictException CreateMikroDocumentChangedConflict(Exception? innerException = null) =>
        new(
            OperationConflictErrorCodes.MikroDocumentChanged,
            "Mikro evraki silme sirasinda baska bir islem tarafindan degistirildi. Ekrani yenileyip evraki tekrar kontrol edin.",
            retryable: false,
            innerException);

    private static OperationConflictException CreateMikroDocumentAmbiguousConflict() =>
        new(
            OperationConflictErrorCodes.MikroDocumentAmbiguous,
            OperationConflictMessages.MikroDocumentAmbiguous,
            retryable: false);

    private static void SetIfPresent(string? value, Action<string> setter, ref bool changed)
    {
        if (value is null)
        {
            return;
        }

        setter(value);
        changed = true;
    }
}
