using System.Text.Json;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal sealed class TrendyolGoAdministrationService(
    AuthDbContext authDbContext,
    ITrendyolGoIntegrationService integrationService,
    TrendyolGoRuntimeSettingsProvider runtimeSettingsProvider,
    IOptionsMonitor<TrendyolGoOptions> options,
    IClock clock) : ITrendyolGoAdministrationService
{
    public async Task<bool> IsBranchPosPriceSyncEnabledAsync(CancellationToken cancellationToken) =>
        await runtimeSettingsProvider.GetBranchPosPriceSyncEnabledAsync(cancellationToken);

    public async Task<IReadOnlyCollection<TrendyolGoBranchPosSyncTaskDto>> ListBranchPosSyncTasksAsync(
        int take,
        CancellationToken cancellationToken,
        int historySkip = 0)
    {
        if (options.CurrentValue.IsDirect) return [];
        take = Math.Clamp(take, 1, 500);
        var configuredStores = options.CurrentValue.Stores
            .Where(item => item.StoreId > 0)
            .ToDictionary(item => item.StoreId, item => item.StoreName);
        var databaseStores = runtimeSettingsProvider.StorageEnabled ? await authDbContext.TrendyolGoStoreSettings
            .AsNoTracking()
            .Select(item => new { item.StoreId, item.StoreName })
            .ToDictionaryAsync(item => item.StoreId, item => item.StoreName, cancellationToken) : new Dictionary<long, string>();
        var query = BranchPosSummaryQuery();
        var active = query.Where(item => item.Status == TrendyolGoBranchPosPriceSyncStatus.Pending ||
                item.Status == TrendyolGoBranchPosPriceSyncStatus.Processing);
        var history = query.Where(item => item.Status != TrendyolGoBranchPosPriceSyncStatus.Pending &&
                item.Status != TrendyolGoBranchPosPriceSyncStatus.Processing)
            .OrderByDescending(item => item.CreatedAtUtc).ThenBy(item => item.Id)
            .Skip(Math.Max(0, historySkip)).Take(take);

        // Page history in SQL; active rows must never consume the history limit.
        var rows = await active.Concat(history).ToArrayAsync(cancellationToken);
        return rows.DistinctBy(item => item.Id).OrderByDescending(item => item.CreatedAtUtc).Select(item =>
        {
            var payloadSummary = item.PayloadJson is null
                ? new BranchPosPayloadSummary(item.ItemCount, item.BlockedItemCount)
                : ReadBranchPosPayloadSummary(item.PayloadJson);
            var storeName = databaseStores.GetValueOrDefault(item.StoreId)
                ?? configuredStores.GetValueOrDefault(item.StoreId)
                ?? $"Magaza {item.StoreId}";
            return new TrendyolGoBranchPosSyncTaskDto(
                item.Id,
                item.StoreId,
                item.WarehouseNo,
                storeName,
                item.Status.ToString(),
                item.AttemptCount,
                DateTime.SpecifyKind(item.NextAttemptAtUtc, DateTimeKind.Utc),
                payloadSummary.ItemCount,
                payloadSummary.BlockedItemCount,
                item.LastError,
                DateTime.SpecifyKind(item.CreatedAtUtc, DateTimeKind.Utc),
                item.CompletedAtUtc.HasValue ? DateTime.SpecifyKind(item.CompletedAtUtc.Value, DateTimeKind.Utc) : null);
        }).ToArray();
    }

    public async Task<IReadOnlyCollection<TrendyolGoBranchPosDailyTotalDto>> GetBranchPosDailyTotalsAsync(
        DateOnly date, CancellationToken cancellationToken)
    {
        if (date == default || date > DateOnly.FromDateTime(clock.UtcNow.AddHours(3)))
            throw new ArgumentException("Geçerli bir geçmiş gün veya bugünü seçin.", nameof(date));
        if (options.CurrentValue.IsDirect) return [];

        var start = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-3);
        var end = start.AddDays(1);
        // Use completion time, including tasks enqueued earlier. SQL returns only
        // counters, including for old, uncompressed payloads. No history page limit.
        var tasks = await BranchPosSummaryQuery()
            .Where(x => x.Status == TrendyolGoBranchPosPriceSyncStatus.Succeeded &&
                        x.CompletedAtUtc >= start && x.CompletedAtUtc < end)
            .Select(x => new { x.WarehouseNo, x.CompletedAtUtc, x.ItemCount, x.BlockedItemCount,
                x.WrittenItemCount, x.PayloadJson })
            .ToArrayAsync(cancellationToken);
        if (tasks.Length == 0) return [];
        var names = (await runtimeSettingsProvider.GetAsync(cancellationToken)).Stores
            .ToLookup(x => x.WarehouseNo, x => x.StoreName);
        return tasks.GroupBy(x => x.WarehouseNo).OrderBy(g => g.Key).Select(group =>
        {
            var counts = group.Select(x => x.PayloadJson is null
                ? new BranchPosPayloadSummary(x.ItemCount, x.BlockedItemCount, x.WrittenItemCount)
                : ReadBranchPosPayloadSummary(x.PayloadJson)).ToArray();
            var unknown = counts.Count(x => x.WrittenItemCount is null);
            return new TrendyolGoBranchPosDailyTotalDto(group.Key, names[group.Key].FirstOrDefault() ?? "",
                counts.Length, counts.Sum(x => (long)x.ItemCount), counts.Sum(x => (long)x.BlockedItemCount),
                unknown == 0 ? counts.Sum(x => (long)x.WrittenItemCount!.Value) : null, unknown,
                DateTime.SpecifyKind(group.Max(x => x.CompletedAtUtc!.Value), DateTimeKind.Utc));
        }).ToArray();
    }

    private IQueryable<TrendyolGoBranchPosTaskSummary> BranchPosSummaryQuery() =>
        authDbContext.Database.IsSqlServer()
            ? authDbContext.Database.SqlQueryRaw<TrendyolGoBranchPosTaskSummary>(TrendyolGoBranchPosTaskSummary.Query)
            : authDbContext.TrendyolGoBranchPosPriceSyncTasks.AsNoTracking().Select(item => new TrendyolGoBranchPosTaskSummary
            {
                Id = item.Id, StoreId = item.StoreId, WarehouseNo = item.WarehouseNo,
                Status = item.Status, AttemptCount = item.AttemptCount, NextAttemptAtUtc = item.NextAttemptAtUtc,
                LastError = item.LastError, CreatedAtUtc = item.CreatedAtUtc, CompletedAtUtc = item.CompletedAtUtc,
                PayloadJson = item.PayloadJson
            });

    public async Task<TrendyolGoBranchPosSyncTaskDto> RetryBranchPosSyncTaskAsync(
        Guid taskId,
        CancellationToken cancellationToken)
    {
        if (options.CurrentValue.IsDirect)
            throw new InvalidOperationException("Doğrudan modda kalıcı kasa görevi yeniden denenemez.");
        if (taskId == Guid.Empty)
        {
            throw new ArgumentException("Kasa aktarim gorev kimligi gecersiz.", nameof(taskId));
        }

        var task = await authDbContext.TrendyolGoBranchPosPriceSyncTasks
            .SingleOrDefaultAsync(item => item.Id == taskId, cancellationToken)
            ?? throw new KeyNotFoundException("Kasa aktarim gorevi bulunamadi.");

        var runtime = await runtimeSettingsProvider.GetAsync(cancellationToken);
        if (!runtime.BranchPosPriceSyncEnabled)
        {
            throw new InvalidOperationException(
                "Sube kasa aktarimi kapali. Gorevi yeniden denemeden once kasa aktarimini etkinlestirin.");
        }

        task.Retry(clock.UtcNow);
        await authDbContext.SaveChangesAsync(cancellationToken);

        var storeName = runtime.Stores
            .FirstOrDefault(item => item.StoreId == task.StoreId)?.StoreName
            ?? $"Magaza {task.StoreId}";
        var payloadSummary = ReadBranchPosPayloadSummary(task.PayloadJson);
        return new TrendyolGoBranchPosSyncTaskDto(
            task.Id,
            task.StoreId,
            task.WarehouseNo,
            storeName,
            task.Status.ToString(),
            task.AttemptCount,
            task.NextAttemptAtUtc,
            payloadSummary.ItemCount,
            payloadSummary.BlockedItemCount,
            task.LastError,
            task.CreatedAtUtc,
            task.CompletedAtUtc);
    }

    public async Task<TrendyolGoAdministrationOverview> GetOverviewAsync(
        string? search,
        CancellationToken cancellationToken)
    {
        var runtime = await runtimeSettingsProvider.GetAsync(cancellationToken);
        var configured = options.CurrentValue;
        if (!runtimeSettingsProvider.StorageEnabled)
            return ConfigurationOverview(runtime, configured, await ListBranchPosSyncTasksAsync(100, cancellationToken));
        var databaseStores = await authDbContext.TrendyolGoStoreSettings
            .AsNoTracking()
            .ToDictionaryAsync(item => item.StoreId, cancellationToken);
        var configuredStores = configured.Stores
            .Where(item => item.StoreId > 0 && item.WarehouseNo > 0)
            .ToDictionary(item => item.StoreId);
        var categoriesQuery = authDbContext.TrendyolGoCategories.AsNoTracking().Where(item => item.IsActive);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            categoriesQuery = categoriesQuery.Where(item =>
                item.Name.Contains(term) || item.Path.Contains(term) || item.CategoryId.ToString().Contains(term));
        }

        var categories = await categoriesQuery
            .OrderBy(item => item.Path)
            .Take(2000)
            .Select(item => new TrendyolGoCategoryDto(
                item.CategoryId, item.Name, item.ParentCategoryId, item.Path,
                item.IsLeaf, item.IsActive, item.SyncedAtUtc))
            .ToArrayAsync(cancellationToken);
        var categoryNames = await authDbContext.TrendyolGoCategories
            .AsNoTracking()
            .ToDictionaryAsync(item => item.CategoryId, cancellationToken);
        var mappings = await authDbContext.TrendyolGoCategoryMappings
            .AsNoTracking()
            .Where(item => item.IsActive)
            .OrderBy(item => item.MikroCategoryCode)
            .ThenBy(item => item.MikroMainGroupCode)
            .ToArrayAsync(cancellationToken);
        var productOverrides = await authDbContext.TrendyolGoProductCategoryOverrides
            .AsNoTracking()
            .Where(item => item.IsActive)
            .OrderBy(item => item.StockCode)
            .ToArrayAsync(cancellationToken);
        var brandMappings = await authDbContext.TrendyolGoBrandMappings
            .AsNoTracking()
            .Where(item => item.IsActive)
            .OrderBy(item => item.MikroBrandCode)
            .ToArrayAsync(cancellationToken);
        var productBrandOverrides = await authDbContext.TrendyolGoProductBrandOverrides
            .AsNoTracking()
            .Where(item => item.IsActive)
            .OrderBy(item => item.StockCode)
            .ToArrayAsync(cancellationToken);
        var branchPosTasks = await ListBranchPosSyncTasksAsync(100, cancellationToken);
        var activeCategoryCount = await authDbContext.TrendyolGoCategories.CountAsync(item => item.IsActive, cancellationToken);
        var activeLeafCategoryCount = await authDbContext.TrendyolGoCategories.CountAsync(
            item => item.IsActive && item.IsLeaf, cancellationToken);

        return new TrendyolGoAdministrationOverview(
            new TrendyolGoRuntimeSettingsDto(
                runtime.PriceListNo,
                runtime.PaymentPlanNo,
                runtime.StockReserveQuantity,
                runtime.BranchPosPriceSyncEnabled,
                configured.Catalog.DefaultBrandId,
                configured.Catalog.DefaultCategoryId,
                runtime.Source,
                runtime.UpdatedBy,
                runtime.UpdatedAtUtc,
                runtime.UseStockSummaryTable),
            configuredStores.Keys
                .Concat(databaseStores.Keys)
                .Distinct()
                .Select(storeId =>
                {
                    if (databaseStores.TryGetValue(storeId, out var databaseStore))
                    {
                        return new TrendyolGoStoreSettingDto(
                            databaseStore.StoreId,
                            databaseStore.WarehouseNo,
                            databaseStore.StoreName,
                            databaseStore.StockReserveQuantity,
                            databaseStore.IsActive,
                            "Database",
                            databaseStore.UpdatedBy,
                            databaseStore.UpdatedAtUtc);
                    }

                    var configuredStore = configuredStores[storeId];
                    return new TrendyolGoStoreSettingDto(
                        configuredStore.StoreId,
                        configuredStore.WarehouseNo,
                        configuredStore.StoreName,
                        configuredStore.StockReserveQuantity,
                        true,
                        "Configuration",
                        null,
                        null);
                })
                .OrderBy(item => item.WarehouseNo)
                .ToArray(),
            categories,
            mappings.Select(item => ToDto(item, categoryNames)).ToArray(),
            brandMappings.Select(ToDto).ToArray(),
            productOverrides.Select(item => ToDto(item, categoryNames)).ToArray(),
            branchPosTasks,
            activeCategoryCount,
            activeLeafCategoryCount,
            productBrandOverrides.Select(ToDto).ToArray());
    }

    public async Task<TrendyolGoRuntimeSettingsDto> UpdateRuntimeSettingsAsync(
        TrendyolGoRuntimeSettingsUpdate request,
        string actor,
        CancellationToken cancellationToken)
    {
        RequireStorage();
        var entity = await authDbContext.TrendyolGoRuntimeSettings
            .SingleOrDefaultAsync(item => item.Id == TrendyolGoRuntimeSetting.SingletonId, cancellationToken);
        if (entity is null)
        {
            entity = new TrendyolGoRuntimeSetting(
                request.PriceListNo, request.PaymentPlanNo, request.StockReserveQuantity,
                request.BranchPosPriceSyncEnabled, actor, clock.UtcNow, request.UseStockSummaryTable);
            authDbContext.TrendyolGoRuntimeSettings.Add(entity);
        }
        else
        {
            entity.Update(
                request.PriceListNo, request.PaymentPlanNo, request.StockReserveQuantity,
                request.BranchPosPriceSyncEnabled, actor, clock.UtcNow, request.UseStockSummaryTable);
        }

        await authDbContext.SaveChangesAsync(cancellationToken);
        return new TrendyolGoRuntimeSettingsDto(
            entity.PriceListNo, entity.PaymentPlanNo, entity.StockReserveQuantity,
            entity.BranchPosPriceSyncEnabled, options.CurrentValue.Catalog.DefaultBrandId,
            options.CurrentValue.Catalog.DefaultCategoryId, "Database", entity.UpdatedBy, entity.UpdatedAtUtc,
            entity.UseStockSummaryTable);
    }

    public async Task<TrendyolGoStoreSettingDto> UpsertStoreAsync(
        TrendyolGoStoreSettingUpdate request,
        string actor,
        CancellationToken cancellationToken)
    {
        RequireStorage();
        if (request.StoreId <= 0) throw new ArgumentOutOfRangeException(nameof(request.StoreId));
        var runtime = await runtimeSettingsProvider.GetAsync(cancellationToken);
        if (request.IsActive && runtime.Stores.Any(item =>
                item.StoreId != request.StoreId && item.WarehouseNo == request.WarehouseNo))
        {
            throw new InvalidOperationException($"Depo {request.WarehouseNo} baska bir Trendyol Go magazasina bagli.");
        }

        var entity = await authDbContext.TrendyolGoStoreSettings
            .SingleOrDefaultAsync(item => item.StoreId == request.StoreId, cancellationToken);
        if (entity is null)
        {
            entity = new TrendyolGoStoreSetting(
                request.StoreId, request.WarehouseNo, request.StoreName,
                request.StockReserveQuantity, actor, clock.UtcNow);
            if (!request.IsActive)
            {
                entity.Update(request.WarehouseNo, request.StoreName, request.StockReserveQuantity, false, actor, clock.UtcNow);
            }
            authDbContext.TrendyolGoStoreSettings.Add(entity);
        }
        else
        {
            entity.Update(
                request.WarehouseNo, request.StoreName, request.StockReserveQuantity,
                request.IsActive, actor, clock.UtcNow);
        }

        await authDbContext.SaveChangesAsync(cancellationToken);
        return new TrendyolGoStoreSettingDto(
            entity.StoreId, entity.WarehouseNo, entity.StoreName, entity.StockReserveQuantity,
            entity.IsActive, "Database", entity.UpdatedBy, entity.UpdatedAtUtc);
    }

    public async Task DeleteStoreAsync(long storeId, string actor, CancellationToken cancellationToken)
    {
        RequireStorage();
        var runtime = await runtimeSettingsProvider.GetAsync(cancellationToken);
        var current = runtime.Stores.SingleOrDefault(item => item.StoreId == storeId)
            ?? throw new KeyNotFoundException($"Trendyol Go magazasi {storeId} bulunamadi.");
        var entity = await authDbContext.TrendyolGoStoreSettings
            .SingleOrDefaultAsync(item => item.StoreId == storeId, cancellationToken);
        if (entity is null)
        {
            entity = new TrendyolGoStoreSetting(
                current.StoreId, current.WarehouseNo, current.StoreName,
                current.StockReserveQuantity, actor, clock.UtcNow);
            authDbContext.TrendyolGoStoreSettings.Add(entity);
        }

        entity.Update(current.WarehouseNo, current.StoreName, current.StockReserveQuantity, false, actor, clock.UtcNow);
        await authDbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<TrendyolGoCategorySyncResult> RefreshCategoriesAsync(CancellationToken cancellationToken)
    {
        RequireStorage();
        var response = await integrationService.ListCategoriesAsync(cancellationToken);
        var parsed = ParseCategories(response);
        if (parsed.Count == 0)
        {
            throw new InvalidOperationException("Trendyol Go kategori servisi okunabilir kategori dondurmedi.");
        }

        var now = clock.UtcNow;
        var existing = await authDbContext.TrendyolGoCategories.ToDictionaryAsync(item => item.CategoryId, cancellationToken);
        var incomingIds = parsed.Select(item => item.CategoryId).ToHashSet();
        foreach (var item in parsed)
        {
            if (existing.TryGetValue(item.CategoryId, out var entity))
            {
                entity.Update(item.Name, item.ParentCategoryId, item.Path, item.IsLeaf, item.IsActive, now);
            }
            else
            {
                authDbContext.TrendyolGoCategories.Add(new TrendyolGoCategory(
                    item.CategoryId, item.Name, item.ParentCategoryId, item.Path,
                    item.IsLeaf, item.IsActive, now));
            }
        }

        foreach (var stale in existing.Values.Where(item => !incomingIds.Contains(item.CategoryId)))
        {
            stale.Update(stale.Name, stale.ParentCategoryId, stale.Path, stale.IsLeaf, false, now);
        }

        await authDbContext.SaveChangesAsync(cancellationToken);
        return new TrendyolGoCategorySyncResult(parsed.Count, parsed.Count(item => item.IsActive), now);
    }

    public async Task<TrendyolGoCategoryMappingDto> UpsertCategoryMappingAsync(
        TrendyolGoCategoryMappingUpdate request,
        string actor,
        CancellationToken cancellationToken)
    {
        RequireStorage();
        var category = await RequireLeafCategoryAsync(request.CategoryId, cancellationToken);
        var key = TrendyolGoCategoryMapping.BuildKey(request.MikroCategoryCode, request.MikroMainGroupCode);
        TrendyolGoCategoryMapping? entity = null;
        if (request.Id is Guid id && id != Guid.Empty)
        {
            entity = await authDbContext.TrendyolGoCategoryMappings.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
            if (entity is null)
            {
                throw new KeyNotFoundException($"Kategori eslemesi {id} bulunamadi.");
            }

            var keyOwnedByAnotherRule = await authDbContext.TrendyolGoCategoryMappings
                .AnyAsync(item => item.Id != id && item.MappingKey == key, cancellationToken);
            if (keyOwnedByAnotherRule)
            {
                throw new InvalidOperationException(
                    "Ayni Mikro kategori ve ana grup icin baska bir Trendyol Go kategori eslemesi zaten var.");
            }
        }
        else
        {
            entity = await authDbContext.TrendyolGoCategoryMappings
                .SingleOrDefaultAsync(item => item.MappingKey == key, cancellationToken);
        }

        if (entity is null)
        {
            entity = new TrendyolGoCategoryMapping(
                Guid.NewGuid(), request.MikroCategoryCode, request.MikroMainGroupCode,
                request.CategoryId, actor, clock.UtcNow);
            authDbContext.TrendyolGoCategoryMappings.Add(entity);
        }
        else
        {
            entity.Update(
                request.MikroCategoryCode, request.MikroMainGroupCode,
                request.CategoryId, actor, clock.UtcNow);
        }

        await authDbContext.SaveChangesAsync(cancellationToken);
        return ToDto(entity, new Dictionary<long, TrendyolGoCategory> { [category.CategoryId] = category });
    }

    public async Task DeleteCategoryMappingAsync(Guid id, string actor, CancellationToken cancellationToken)
    {
        RequireStorage();
        var entity = await authDbContext.TrendyolGoCategoryMappings.SingleOrDefaultAsync(item => item.Id == id, cancellationToken)
            ?? throw new KeyNotFoundException($"Kategori eslemesi {id} bulunamadi.");
        entity.Deactivate(actor, clock.UtcNow);
        await authDbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<TrendyolGoBrandMappingDto> UpsertBrandMappingAsync(
        TrendyolGoBrandMappingUpdate request,
        string actor,
        CancellationToken cancellationToken)
    {
        RequireStorage();
        var code = request.MikroBrandCode?.Trim();
        if (string.IsNullOrWhiteSpace(code)) throw new ArgumentException("Mikro marka kodu zorunludur.");
        if (request.TrendyolBrandId <= 0) throw new ArgumentOutOfRangeException(nameof(request.TrendyolBrandId));

        TrendyolGoBrandMapping? entity = null;
        if (request.Id is Guid id && id != Guid.Empty)
        {
            entity = await authDbContext.TrendyolGoBrandMappings
                .SingleOrDefaultAsync(item => item.Id == id, cancellationToken)
                ?? throw new KeyNotFoundException($"Marka eslemesi {id} bulunamadi.");

            var codeOwnedByAnotherMapping = await authDbContext.TrendyolGoBrandMappings
                .AnyAsync(
                    item => item.Id != id && item.MikroBrandCode == code,
                    cancellationToken);
            if (codeOwnedByAnotherMapping)
            {
                throw new InvalidOperationException(
                    "Ayni Mikro marka kodu icin baska bir Trendyol Go marka eslemesi zaten var.");
            }
        }
        else
        {
            entity = await authDbContext.TrendyolGoBrandMappings
                .SingleOrDefaultAsync(item => item.MikroBrandCode == code, cancellationToken);
        }

        if (entity is null)
        {
            entity = new TrendyolGoBrandMapping(
                Guid.NewGuid(), code, request.TrendyolBrandId,
                request.TrendyolBrandName, actor, clock.UtcNow);
            authDbContext.TrendyolGoBrandMappings.Add(entity);
        }
        else
        {
            entity.Update(code, request.TrendyolBrandId, request.TrendyolBrandName, actor, clock.UtcNow);
        }

        await authDbContext.SaveChangesAsync(cancellationToken);
        return ToDto(entity);
    }

    public async Task DeleteBrandMappingAsync(Guid id, string actor, CancellationToken cancellationToken)
    {
        RequireStorage();
        var entity = await authDbContext.TrendyolGoBrandMappings
            .SingleOrDefaultAsync(item => item.Id == id, cancellationToken)
            ?? throw new KeyNotFoundException($"Marka eslemesi {id} bulunamadi.");
        entity.Deactivate(actor, clock.UtcNow);
        await authDbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<TrendyolGoProductCategoryOverrideDto> UpsertProductOverrideAsync(
        TrendyolGoProductCategoryOverrideUpdate request,
        string actor,
        CancellationToken cancellationToken)
    {
        RequireStorage();
        var category = await RequireLeafCategoryAsync(request.CategoryId, cancellationToken);
        var stockCode = request.StockCode?.Trim();
        if (string.IsNullOrWhiteSpace(stockCode)) throw new ArgumentException("Stok kodu zorunludur.");
        TrendyolGoProductCategoryOverride? entity = null;
        if (request.Id is Guid id && id != Guid.Empty)
        {
            entity = await authDbContext.TrendyolGoProductCategoryOverrides.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
            if (entity is null)
            {
                throw new KeyNotFoundException($"Urun kategori istisnasi {id} bulunamadi.");
            }

            var stockCodeOwnedByAnotherOverride = await authDbContext.TrendyolGoProductCategoryOverrides
                .AnyAsync(item => item.Id != id && item.StockCode == stockCode, cancellationToken);
            if (stockCodeOwnedByAnotherOverride)
            {
                throw new InvalidOperationException(
                    $"Stok kodu {stockCode} icin baska bir Trendyol Go kategori istisnasi zaten var.");
            }
        }
        else
        {
            entity = await authDbContext.TrendyolGoProductCategoryOverrides
                .SingleOrDefaultAsync(item => item.StockCode == stockCode, cancellationToken);
        }

        if (entity is null)
        {
            entity = new TrendyolGoProductCategoryOverride(Guid.NewGuid(), stockCode, request.CategoryId, actor, clock.UtcNow);
            authDbContext.TrendyolGoProductCategoryOverrides.Add(entity);
        }
        else
        {
            entity.Update(stockCode, request.CategoryId, actor, clock.UtcNow);
        }

        await authDbContext.SaveChangesAsync(cancellationToken);
        return ToDto(entity, new Dictionary<long, TrendyolGoCategory> { [category.CategoryId] = category });
    }

    public async Task<IReadOnlyCollection<TrendyolGoProductCategoryOverrideDto>> UpsertProductOverridesAsync(
        TrendyolGoProductCategoryOverridesUpdate request,
        string actor,
        CancellationToken cancellationToken)
    {
        RequireStorage();
        var stockCodes = request.StockCodes
            .Select(item => item?.Trim())
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (stockCodes.Length == 0)
        {
            throw new ArgumentException("En az bir stok kodu zorunludur.", nameof(request));
        }
        if (stockCodes.Any(item => item.Length > 100))
        {
            throw new ArgumentException("Stok kodu 100 karakterden uzun olamaz.", nameof(request));
        }

        var category = await RequireLeafCategoryAsync(request.CategoryId, cancellationToken);
        var existing = new List<TrendyolGoProductCategoryOverride>();
        foreach (var chunk in stockCodes.Chunk(1000))
        {
            existing.AddRange(await authDbContext.TrendyolGoProductCategoryOverrides
                .Where(item => chunk.Contains(item.StockCode))
                .ToArrayAsync(cancellationToken));
        }
        var existingByStockCode = existing.ToDictionary(
            item => item.StockCode,
            StringComparer.OrdinalIgnoreCase);
        var now = clock.UtcNow;
        var result = new List<TrendyolGoProductCategoryOverride>(stockCodes.Length);

        foreach (var stockCode in stockCodes)
        {
            if (existingByStockCode.TryGetValue(stockCode, out var entity))
            {
                entity.Update(stockCode, request.CategoryId, actor, now);
                result.Add(entity);
                continue;
            }

            entity = new TrendyolGoProductCategoryOverride(
                Guid.NewGuid(), stockCode, request.CategoryId, actor, now);
            authDbContext.TrendyolGoProductCategoryOverrides.Add(entity);
            result.Add(entity);
        }

        // Tek SaveChanges, grubun tamamini atomik yazar; yarim kalmis kategori istisnasi birakmaz.
        await authDbContext.SaveChangesAsync(cancellationToken);
        var categories = new Dictionary<long, TrendyolGoCategory> { [category.CategoryId] = category };
        return result.Select(item => ToDto(item, categories)).ToArray();
    }

    public async Task DeleteProductOverrideAsync(Guid id, string actor, CancellationToken cancellationToken)
    {
        RequireStorage();
        var entity = await authDbContext.TrendyolGoProductCategoryOverrides.SingleOrDefaultAsync(item => item.Id == id, cancellationToken)
            ?? throw new KeyNotFoundException($"Urun kategori istisnasi {id} bulunamadi.");
        entity.Deactivate(actor, clock.UtcNow);
        await authDbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyCollection<TrendyolGoProductBrandOverrideDto>> UpsertProductBrandOverridesAsync(
        TrendyolGoProductBrandOverridesUpdate request,
        string actor,
        CancellationToken cancellationToken)
    {
        RequireStorage();
        if (request.TrendyolBrandId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Trendyol marka id pozitif olmalidir.");
        }

        var stockCodes = request.StockCodes
            .Select(item => item?.Trim())
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (stockCodes.Length == 0)
        {
            throw new ArgumentException("En az bir stok kodu zorunludur.", nameof(request));
        }

        if (stockCodes.Any(item => item.Length > 100))
        {
            throw new ArgumentException("Stok kodu 100 karakterden uzun olamaz.", nameof(request));
        }

        var existing = new List<TrendyolGoProductBrandOverride>();
        foreach (var chunk in stockCodes.Chunk(1000))
        {
            existing.AddRange(await authDbContext.TrendyolGoProductBrandOverrides
                .Where(item => chunk.Contains(item.StockCode))
                .ToArrayAsync(cancellationToken));
        }

        var existingByStockCode = existing.ToDictionary(
            item => item.StockCode,
            StringComparer.OrdinalIgnoreCase);
        var now = clock.UtcNow;
        var result = new List<TrendyolGoProductBrandOverride>(stockCodes.Length);

        foreach (var stockCode in stockCodes)
        {
            if (existingByStockCode.TryGetValue(stockCode, out var entity))
            {
                entity.Update(stockCode, request.TrendyolBrandId, request.TrendyolBrandName, actor, now);
                result.Add(entity);
                continue;
            }

            entity = new TrendyolGoProductBrandOverride(
                Guid.NewGuid(), stockCode, request.TrendyolBrandId, request.TrendyolBrandName, actor, now);
            authDbContext.TrendyolGoProductBrandOverrides.Add(entity);
            result.Add(entity);
        }

        await authDbContext.SaveChangesAsync(cancellationToken);
        return result.Select(ToDto).ToArray();
    }

    public async Task DeleteProductBrandOverrideAsync(Guid id, string actor, CancellationToken cancellationToken)
    {
        RequireStorage();
        var entity = await authDbContext.TrendyolGoProductBrandOverrides
            .SingleOrDefaultAsync(item => item.Id == id, cancellationToken)
            ?? throw new KeyNotFoundException($"Urun marka istisnasi {id} bulunamadi.");
        entity.Deactivate(actor, clock.UtcNow);
        await authDbContext.SaveChangesAsync(cancellationToken);
    }

    private void RequireStorage()
    {
        if (!runtimeSettingsProvider.StorageEnabled)
            throw new OperationConflictException("TRENDYOL_STORAGE_DISABLED",
                "Veritabani yonetim ayarlari kapali. Magaza ve eslestirmeleri kaydetmek icin API Ayarlari ekranindan bu ozelligi etkinlestirin. Aktarim kuyruklari etkilenmez.", false);
    }

    private static TrendyolGoAdministrationOverview ConfigurationOverview(
        TrendyolGoRuntimeSettingsSnapshot runtime, TrendyolGoOptions configured,
        IReadOnlyCollection<TrendyolGoBranchPosSyncTaskDto> posTasks) => new(
        new TrendyolGoRuntimeSettingsDto(runtime.PriceListNo, runtime.PaymentPlanNo,
            runtime.StockReserveQuantity, runtime.BranchPosPriceSyncEnabled, configured.Catalog.DefaultBrandId,
            configured.Catalog.DefaultCategoryId, "Configuration", null, null, runtime.UseStockSummaryTable),
        runtime.Stores.Select(item => new TrendyolGoStoreSettingDto(item.StoreId, item.WarehouseNo,
            item.StoreName, item.StockReserveQuantity, true, "Configuration", null, null)).ToArray(),
        [], [], [], [], posTasks, 0, 0, [], false);

    private async Task<TrendyolGoCategory> RequireLeafCategoryAsync(long categoryId, CancellationToken cancellationToken)
    {
        var category = await authDbContext.TrendyolGoCategories
            .SingleOrDefaultAsync(item => item.CategoryId == categoryId && item.IsActive, cancellationToken)
            ?? throw new KeyNotFoundException($"Aktif Trendyol Go kategorisi {categoryId} bulunamadi. Kategori agacini yenileyin.");
        if (!category.IsLeaf)
        {
            throw new InvalidOperationException($"Kategori {categoryId} secilebilir son kategori (leaf) degil.");
        }

        return category;
    }

    private static TrendyolGoCategoryMappingDto ToDto(
        TrendyolGoCategoryMapping item,
        IReadOnlyDictionary<long, TrendyolGoCategory> categories)
    {
        categories.TryGetValue(item.CategoryId, out var category);
        return new TrendyolGoCategoryMappingDto(
            item.Id, item.MikroCategoryCode, item.MikroMainGroupCode,
            item.CategoryId, category?.Name, category?.Path, item.IsActive,
            item.UpdatedBy, item.UpdatedAtUtc);
    }

    private static TrendyolGoBrandMappingDto ToDto(TrendyolGoBrandMapping item) =>
        new(
            item.Id,
            item.MikroBrandCode,
            item.TrendyolBrandId,
            item.TrendyolBrandName,
            item.IsActive,
            item.UpdatedBy,
            item.UpdatedAtUtc);

    private static TrendyolGoProductBrandOverrideDto ToDto(TrendyolGoProductBrandOverride item) =>
        new(
            item.Id,
            item.StockCode,
            item.TrendyolBrandId,
            item.TrendyolBrandName,
            item.IsActive,
            item.UpdatedBy,
            item.UpdatedAtUtc);

    private static TrendyolGoProductCategoryOverrideDto ToDto(
        TrendyolGoProductCategoryOverride item,
        IReadOnlyDictionary<long, TrendyolGoCategory> categories)
    {
        categories.TryGetValue(item.CategoryId, out var category);
        return new TrendyolGoProductCategoryOverrideDto(
            item.Id, item.StockCode, item.CategoryId, category?.Name, category?.Path,
            item.IsActive, item.UpdatedBy, item.UpdatedAtUtc);
    }

    internal static IReadOnlyCollection<ParsedCategory> ParseCategories(JsonElement root)
    {
        var parsed = new Dictionary<long, ParsedCategory>();
        ParseNode(root, null, [], parsed);
        var resolved = ResolveFlatCategoryPaths(parsed);
        return resolved.Values.OrderBy(item => item.Path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static Dictionary<long, ParsedCategory> ResolveFlatCategoryPaths(
        Dictionary<long, ParsedCategory> parsed)
    {
        var resolved = new Dictionary<long, ParsedCategory>(parsed.Count);
        foreach (var entry in parsed)
        {
            var item = entry.Value;
            if (item.ParentCategoryId is null || item.Path.Contains(" > ", StringComparison.Ordinal))
            {
                resolved[entry.Key] = item;
                continue;
            }

            var parts = new List<string> { item.Name };
            var visited = new HashSet<long> { item.CategoryId };
            var cursorParentId = item.ParentCategoryId;
            while (cursorParentId is > 0 &&
                   visited.Add(cursorParentId.Value) &&
                   parsed.TryGetValue(cursorParentId.Value, out var parent))
            {
                parts.Add(parent.Name);
                cursorParentId = parent.ParentCategoryId;
            }

            parts.Reverse();
            resolved[entry.Key] = item with { Path = string.Join(" > ", parts) };
        }

        return resolved;
    }

    private static void ParseNode(
        JsonElement node,
        long? parentCategoryId,
        IReadOnlyCollection<string> parentPath,
        IDictionary<long, ParsedCategory> parsed)
    {
        if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in node.EnumerateArray())
            {
                ParseNode(child, parentCategoryId, parentPath, parsed);
            }
            return;
        }

        if (node.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var id = ReadLong(node, "id", "categoryId");
        var name = ReadString(node, "name", "categoryName", "title");
        var explicitParentId = ReadLong(node, "parentId", "parentCategoryId");
        var resolvedParentId = parentCategoryId ?? (explicitParentId is > 0 ? explicitParentId : null);
        var children = FindChildren(node);
        var currentParentId = resolvedParentId;
        var currentPath = parentPath;
        if (id is > 0 && !string.IsNullOrWhiteSpace(name))
        {
            var pathParts = parentPath.Append(name.Trim()).ToArray();
            var isLeaf = ReadBoolean(node, "leaf", "isLeaf") ?? children.Count == 0;
            var isActive = ReadBoolean(node, "active", "isActive") ?? true;
            parsed[id.Value] = new ParsedCategory(
                id.Value, name.Trim(), resolvedParentId, string.Join(" > ", pathParts), isLeaf, isActive);
            currentParentId = id;
            currentPath = pathParts;
        }

        if (children.Count > 0)
        {
            foreach (var child in children)
            {
                ParseNode(child, currentParentId, currentPath, parsed);
            }
            return;
        }

        if (id is null)
        {
            foreach (var property in node.EnumerateObject())
            {
                if (property.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                {
                    ParseNode(property.Value, parentCategoryId, parentPath, parsed);
                }
            }
        }
    }

    private static List<JsonElement> FindChildren(JsonElement node)
    {
        foreach (var name in new[] { "subCategories", "children", "categories", "items" })
        {
            if (node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array)
            {
                return value.EnumerateArray().ToList();
            }
        }
        return [];
    }

    private static long? ReadLong(JsonElement node, params string[] names)
    {
        foreach (var name in names)
        {
            if (!node.TryGetProperty(name, out var value))
            {
                continue;
            }

            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var parsed))
            {
                return parsed;
            }
            if (value.ValueKind == JsonValueKind.String &&
                long.TryParse(value.GetString(), System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out parsed))
            {
                return parsed;
            }
        }
        return null;
    }

    private static string? ReadString(JsonElement node, params string[] names)
    {
        foreach (var name in names)
        {
            if (node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String) return value.GetString();
        }
        return null;
    }

    private static bool? ReadBoolean(JsonElement node, params string[] names)
    {
        foreach (var name in names)
        {
            if (!node.TryGetProperty(name, out var value)) continue;
            if (value.ValueKind == JsonValueKind.True) return true;
            if (value.ValueKind == JsonValueKind.False) return false;
        }
        return null;
    }

    private static BranchPosPayloadSummary ReadBranchPosPayloadSummary(string payloadJson)
    {
        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
                return new BranchPosPayloadSummary(
                    document.RootElement.TryGetProperty("ItemCount", out var count) && count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out var itemCount) ? itemCount : 0,
                    document.RootElement.TryGetProperty("BlockedItemCount", out var blocked) && blocked.ValueKind == JsonValueKind.Number && blocked.TryGetInt32(out var blockedCount) ? blockedCount : 0,
                    document.RootElement.TryGetProperty("WrittenItemCount", out var written) && written.ValueKind == JsonValueKind.Number && written.TryGetInt32(out var n) ? n : null);
            var items = JsonSerializer.Deserialize<BranchPosPriceItem[]>(payloadJson) ?? [];
            return new BranchPosPayloadSummary(items.Length, items.Count(item => item.SalesBlocked != 0), items.FirstOrDefault()?.WrittenItemCount);
        }
        catch (JsonException)
        {
            return new BranchPosPayloadSummary(0, 0);
        }
    }

    internal sealed record ParsedCategory(
        long CategoryId,
        string Name,
        long? ParentCategoryId,
        string Path,
        bool IsLeaf,
        bool IsActive);

    private sealed record BranchPosPayloadSummary(int ItemCount, int BlockedItemCount, int? WrittenItemCount = null);
}
