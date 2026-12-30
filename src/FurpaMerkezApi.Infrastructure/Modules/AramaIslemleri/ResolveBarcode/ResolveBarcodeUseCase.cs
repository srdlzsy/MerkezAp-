using System.Data;
using System.Data.Common;
using System.Diagnostics;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.Common;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.ResolveBarcode;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.SearchProducts;
using FurpaMerkezApi.Infrastructure.Common;
using FurpaMerkezApi.Infrastructure.Modules.Common;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.AramaIslemleri.ResolveBarcode;

public sealed class ResolveBarcodeUseCase(
    MikroDbContext mikroDbContext,
    IOptionsMonitor<CompanyReceivingRulesOptions> companyReceivingRulesOptions,
    ILogger<ResolveBarcodeUseCase>? logger = null,
    MikroWaitDiagnostics? diagnostics = null) : IResolveBarcodeUseCase
{
    internal static readonly TimeSpan ResolutionTimeout = TimeSpan.FromSeconds(15);
    private const int RawSqlTimeoutSeconds = 30;
    private const long SlowResolutionWarningThresholdMs = 1000;
    private readonly ILogger<ResolveBarcodeUseCase> _logger = logger ?? NullLogger<ResolveBarcodeUseCase>.Instance;

    public async Task<BarcodeResolutionDto> ExecuteAsync(
        BarcodeResolutionRequest request,
        CancellationToken cancellationToken)
    {
        if (request.WarehouseNo <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }

        if (request.SourceWarehouseNo is <= 0)
        {
            throw new ArgumentException(
                "Source warehouse no must be greater than zero.",
                nameof(request.SourceWarehouseNo));
        }

        var rawBarcode = NormalizeOrNull(request.Barcode)
            ?? throw new ArgumentException("Barcode is required.", nameof(request.Barcode));
        var screenCode = NormalizeOrNull(request.ScreenCode);
        var operationType = NormalizeOperationType(request.OperationType) ?? NormalizeOperationType(screenCode);
        var supplierCode = NormalizeOrNull(request.SupplierCode);

        var timing = new BarcodeResolutionTimingTracker();
        using var observation = diagnostics?.WatchRead(mikroDbContext, "Barkod çözümleme", request.WarehouseNo);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(ResolutionTimeout);

        try
        {
            var result = await ExecuteCoreAsync(
                request,
                rawBarcode,
                screenCode,
                operationType,
                supplierCode,
                timing,
                timeoutCts.Token);

            var totalElapsedMs = timing.TotalElapsedMs;
            if (totalElapsedMs >= SlowResolutionWarningThresholdMs)
            {
                var slowest = timing.GetSlowestPhase();
                _logger.LogWarning(
                    "Slow barcode resolution detected. Barcode={Barcode}, Warehouse={WarehouseNo}, OperationType={OperationType}, Supplier={SupplierCode}, ResolveDurationMs={ResolveDurationMs}, SlowPhase={SlowPhase}, SlowPhaseDurationMs={SlowPhaseDurationMs}, PhaseBreakdown={PhaseBreakdown}",
                    rawBarcode,
                    request.WarehouseNo,
                    operationType ?? "none",
                    supplierCode ?? "none",
                    totalElapsedMs,
                    slowest.Phase,
                    slowest.DurationMs,
                    timing.FormatBreakdown());
            }

            return result;
        }
        catch (OperationCanceledException exception) when (
            timeoutCts.IsCancellationRequested &&
            !cancellationToken.IsCancellationRequested)
        {
            var activePhase = timing.CurrentPhase ?? timing.GetSlowestPhase().Phase;
            _logger.LogWarning(
                exception,
                "Barcode resolution timed out after {TimeoutSeconds}s. Barcode={Barcode}, Warehouse={WarehouseNo}, OperationType={OperationType}, Supplier={SupplierCode}, ResolveDurationMs={ResolveDurationMs}, SlowPhase={SlowPhase}, PhaseBreakdown={PhaseBreakdown}",
                ResolutionTimeout.TotalSeconds,
                rawBarcode,
                request.WarehouseNo,
                operationType ?? "none",
                supplierCode ?? "none",
                timing.TotalElapsedMs,
                activePhase,
                timing.FormatBreakdown());
            throw new BarcodeResolutionTimeoutException(exception);
        }
    }

    private async Task<BarcodeResolutionDto> ExecuteCoreAsync(
        BarcodeResolutionRequest request,
        string rawBarcode,
        string? screenCode,
        string? operationType,
        string? supplierCode,
        BarcodeResolutionTimingTracker timing,
        CancellationToken cancellationToken)
    {
        var lookup = BarcodeLookupNormalizer.Normalize(rawBarcode);
        var lookupCandidates = BarcodeLookupNormalizer.GetLookupCandidates(lookup);
        var targetWarehouseNo = request.TargetWarehouseNo is > 0 ? request.TargetWarehouseNo : null;
        var sourceWarehouseNo = request.SourceWarehouseNo is > 0 ? request.SourceWarehouseNo : null;
        var warnings = new List<string>();
        var errors = new List<string>();

        if (request.TargetWarehouseNo is <= 0)
        {
            warnings.Add("Target warehouse no must be greater than zero. Target warehouse check was skipped.");
        }

        if (lookup.IsBarcodeCheckDigitInvalid())
        {
            warnings.Add("EAN-13 check digit appears invalid.");
        }

        var barcodeMatch = await timing.MeasureAsync(
            "barcode-lookup",
            () => FindBarcodeRowAsync(lookupCandidates, cancellationToken));
        string? stockCode = null;
        string? resolutionSource = null;
        var matchedUnitPointer = 1;
        string? matchedBarcode = null;
        BarcodeStockReferenceMatch? stockSeed = null;

        if (barcodeMatch is null)
        {
            stockSeed = await timing.MeasureAsync(
                "stock-seed",
                () => FindStockSeedAsync(lookupCandidates, cancellationToken));

            if (stockSeed is null)
            {
                var partialMatches = await timing.MeasureAsync(
                    "partial-barcode",
                    () => FindPartialBarcodeRowsAsync(lookup, cancellationToken));
                var distinctStockCodes = partialMatches
                    .Select(row => NormalizeOrNull(row.StockCode))
                    .OfType<string>()
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();

                if (distinctStockCodes.Length == 1)
                {
                    barcodeMatch = partialMatches
                        .FirstOrDefault(row => string.Equals(
                            NormalizeOrNull(row.StockCode),
                            distinctStockCodes[0],
                            StringComparison.Ordinal));
                    warnings.Add("Barkod tam bulunamadi; girilen son hane bilgisiyle eslesen barkod kullanildi.");
                }
                else if (distinctStockCodes.Length > 1)
                {
                    errors.Add("Girilen barkod sonu birden fazla stoga denk geldi. Tam barkod okutulmali veya yazilmalidir.");
                    return CreateMissingResponse(
                        lookup,
                        request.WarehouseNo,
                        screenCode,
                        operationType,
                        targetWarehouseNo,
                        supplierCode,
                        "ambiguous-partial-barcode",
                        null,
                        null,
                        null,
                        "Girilen barkod sonu birden fazla stoga denk geldi.",
                        warnings,
                        errors);
                }
            }
        }

        if (barcodeMatch is not null)
        {
            stockCode = NormalizeOrNull(barcodeMatch.StockCode);
            matchedUnitPointer = Math.Max((int)barcodeMatch.UnitPointer.GetValueOrDefault(1), 1);
            matchedBarcode = barcodeMatch.Barcode;
            resolutionSource = lookup.IsVariableWeightBarcode &&
                               lookupCandidates.Contains(barcodeMatch.Barcode, StringComparer.Ordinal)
                ? "variable-weight"
                : "barcode";
        }
        else
        {
            if (stockSeed is null)
            {
                errors.Add("Barkod veya stok referansi sistemde bulunamadi.");
                return CreateMissingResponse(
                    lookup,
                    request.WarehouseNo,
                    screenCode,
                    operationType,
                    targetWarehouseNo,
                    supplierCode,
                    "not-found",
                    null,
                    null,
                    null,
                    "Barkod veya stok referansi sistemde bulunamadi.",
                    warnings,
                    errors);
            }

            stockCode = stockSeed.StockCode;
            resolutionSource = stockSeed.Source;
            matchedBarcode = resolutionSource == "stock-code" ? null : stockSeed.MatchedReference;
        }

        if (string.IsNullOrWhiteSpace(stockCode))
        {
            errors.Add("Barkod kaydi bulundu ancak bagli stok kodu bos geldi.");
            return CreateMissingResponse(
                lookup,
                request.WarehouseNo,
                screenCode,
                operationType,
                targetWarehouseNo,
                supplierCode,
                resolutionSource,
                null,
                matchedBarcode,
                matchedUnitPointer,
                "Barkod kaydi bulundu ancak bagli stok kodu bos geldi.",
                warnings,
                errors);
        }

        var stock = await timing.MeasureAsync(
            "stock-snapshot",
            () => mikroDbContext.STOKLARs
                .AsNoTracking()
                .Where(item => item.sto_kod == stockCode)
                .Select(item => new StockSnapshot(
                    item.sto_kod,
                    item.sto_isim,
                    item.sto_kuresel_urun_numarasi,
                    item.sto_sat_cari_kod,
                    item.sto_model_kodu,
                    item.sto_birim1_ad,
                    item.sto_birim1_katsayi,
                    item.sto_birim2_ad,
                    item.sto_birim2_katsayi,
                    item.sto_birim3_ad,
                    item.sto_birim3_katsayi,
                    item.sto_birim4_ad,
                    item.sto_birim4_katsayi,
                    item.sto_satis_dursun,
                    item.sto_siparis_dursun,
                    item.sto_malkabul_dursun,
                    item.sto_pasif_fl))
                .FirstOrDefaultAsync(cancellationToken));

        if (stock is null)
        {
            errors.Add("Stok karti bulunamadi.");
            return CreateMissingResponse(
                lookup,
                request.WarehouseNo,
                screenCode,
                operationType,
                targetWarehouseNo,
                supplierCode,
                resolutionSource,
                stockCode,
                matchedBarcode,
                matchedUnitPointer,
                "Stok karti bulunamadi.",
                warnings,
                errors);
        }

        var warehouseDetail = await timing.MeasureAsync(
            "warehouse-detail",
            () => mikroDbContext.STOK_DEPO_DETAYLARIs
                .AsNoTracking()
                .Where(item => item.sdp_depo_kod == stockCode && item.sdp_depo_no == request.WarehouseNo)
                .Select(item => new WarehouseDetailSnapshot(
                    item.sdp_satisdursun,
                    item.sdp_sipdursun,
                    item.sdp_malkabuldursun,
                    item.sdp_Pasif_fl,
                    item.sdp_sat_cari_kod,
                    item.sdp_UrunSorumlusuKodu))
                .FirstOrDefaultAsync(cancellationToken));

        var productBarcodes = await timing.MeasureAsync(
            "product-barcodes",
            () => mikroDbContext.BARKOD_TANIMLARIs
                .AsNoTracking()
                .Where(row =>
                    row.bar_iptal != true &&
                    row.bar_stokkodu == stockCode &&
                    row.bar_kodu != null &&
                    row.bar_kodu != string.Empty)
                .Select(row => new BarcodeRow(
                    row.bar_kodu ?? string.Empty,
                    row.bar_stokkodu,
                    row.bar_birimpntr,
                    row.bar_master ?? false,
                    row.bar_icerigi))
                .ToListAsync(cancellationToken));

        var primaryBarcode = productBarcodes
            .Where(row => row.UnitPointer.GetValueOrDefault(1) == 1)
            .OrderByDescending(row => row.IsMaster)
            .ThenBy(row => row.Barcode, StringComparer.Ordinal)
            .FirstOrDefault()
            ?.Barcode
            ?? productBarcodes.FirstOrDefault()?.Barcode
            ?? stock.GlobalTradeItemNo;

        var caseBarcodeRow = productBarcodes
            .Where(row => UnitMultiplierNormalizer.IsPackageUnit(
                row.UnitPointer,
                GetUnitName(stock, row.UnitPointer),
                GetUnitMultiplier(stock, row.UnitPointer)))
            .OrderByDescending(row => row.IsMaster)
            .ThenByDescending(row => GetUnitMultiplier(stock, row.UnitPointer))
            .FirstOrDefault();
        var caseBarcode = caseBarcodeRow?.Barcode;
        var unitsPerCase = caseBarcodeRow is null ? null : GetUnitMultiplier(stock, caseBarcodeRow.UnitPointer);
        var matchedUnitName = GetUnitName(stock, matchedUnitPointer);
        var matchedUnitMultiplier = GetUnitMultiplier(stock, matchedUnitPointer);
        var isCaseBarcode = barcodeMatch is not null &&
                            UnitMultiplierNormalizer.IsPackageUnit(
                                matchedUnitPointer,
                                matchedUnitName,
                                matchedUnitMultiplier);
        var unitMultiplier = UnitMultiplierNormalizer.ResolvePackageMultiplier(
            stock.Unit1Multiplier,
            stock.Unit2Name,
            stock.Unit2Multiplier);
        var isPrimaryBarcode = barcodeMatch is not null &&
                               !isCaseBarcode &&
                               string.Equals(barcodeMatch.Barcode, primaryBarcode, StringComparison.Ordinal);
        var isAlternativeBarcode = barcodeMatch is not null &&
                                   !isCaseBarcode &&
                                   !isPrimaryBarcode &&
                                   !lookup.IsVariableWeightBarcode;
        var resolvedLookup = BarcodeLookupNormalizer.ResolveMatchedQuantity(
            lookup,
            matchedBarcode,
            stock.Unit1Name);
        var barcodeKind = ResolveBarcodeKind(
            resolvedLookup,
            resolutionSource,
            isPrimaryBarcode,
            isCaseBarcode,
            isAlternativeBarcode);

        var defaultSupplierCode = NormalizeOrNull(warehouseDetail?.SupplierCode)
                                  ?? NormalizeOrNull(stock.DefaultSupplierCode);
        var defaultSupplierName = defaultSupplierCode is null
            ? null
            : await timing.MeasureAsync(
                "default-supplier",
                () => mikroDbContext.CARI_HESAPLARs
                    .AsNoTracking()
                    .Where(customer => customer.cari_kod == defaultSupplierCode)
                    .Select(customer => customer.cari_unvan1)
                    .FirstOrDefaultAsync(cancellationToken));

        var procurementSources = await timing.MeasureAsync(
            "procurement-sources",
            () => SourceWarehouseOrderCatalogReader.ReadProcurementSourcesAsync(
                mikroDbContext.Database.GetDbConnection(),
                [stock.StockCode],
                request.WarehouseNo,
                cancellationToken));
        var procurementSource = procurementSources.TryGetValue(stock.StockCode, out var source)
            ? source
            : SourceWarehouseProcurementSnapshot.Empty;
        var procurementType = SourceWarehouseOrderCatalogReader.ResolveProcurementType(
            procurementSource.SourceWarehouses.Count > 0,
            procurementSource.HasPurchaseRequirement);

        CompanyReceivingWarehouseRouteDecision? companyReceivingRouteDecision = null;
        var companyReceivingValidationMode = companyReceivingRulesOptions.CurrentValue.ModelWarehouseValidationMode;
        var allowRoutedProductsWithZeroAcceptance =
            companyReceivingRulesOptions.CurrentValue.AllowRoutedProductsWithZeroAcceptance;
        if (CompanyReceivingWarehouseRouteRules.IsCompanyReceivingContext(request.OperationType, screenCode) &&
            !CompanyReceivingModelWarehouseValidationModes.IsDisabled(companyReceivingValidationMode))
        {
            var companyReceivingRoutes = await timing.MeasureAsync(
                "company-receiving-route",
                () => CompanyReceivingWarehouseRouteRules.ReadAsync(
                    mikroDbContext.Database.GetDbConnection(),
                    [stock.StockCode],
                    request.WarehouseNo,
                    cancellationToken));
            if (companyReceivingRoutes.TryGetValue(stock.StockCode, out var companyReceivingRoute))
            {
                companyReceivingRouteDecision = CompanyReceivingWarehouseRouteRules.Evaluate(
                    request.WarehouseNo,
                    companyReceivingRoute,
                    companyReceivingRulesOptions.CurrentValue.BranchAllowedModelCodes);
            }
        }

        var targetWarehouse = await timing.MeasureAsync(
            "target-warehouse",
            () => EvaluateTargetWarehouseAsync(
                targetWarehouseNo,
                stock.ModelCode,
                cancellationToken));
        AddTargetWarnings(targetWarehouse, warnings);

        bool? isAllowedForSourceWarehouse = null;
        if (BarcodeResolutionOperationRules.ShouldEnforceSourceWarehouse(operationType, sourceWarehouseNo))
        {
            isAllowedForSourceWarehouse = await timing.MeasureAsync(
                "source-warehouse",
                () => SourceWarehouseOrderCatalogReader.IsStockOrderableAsync(
                    mikroDbContext.Database.GetDbConnection(),
                    sourceWarehouseNo!.Value,
                    stock.StockCode,
                    cancellationToken,
                    request.WarehouseNo));
        }

        var shouldEnforceTargetWarehouse = BarcodeResolutionOperationRules.ShouldEnforceTargetWarehouse(operationType);
        var shouldCheckPurchaseRequirement = BarcodeResolutionOperationRules.ShouldCheckPurchaseRequirement(
            operationType,
            supplierCode);
        var shouldEnforcePurchaseRequirement = BarcodeResolutionOperationRules.ShouldEnforcePurchaseRequirement(
            operationType,
            supplierCode);
        var includePurchaseHistory = CompanyProductCompatibilitySql.ShouldIncludePurchaseHistory(
            operationType,
            supplierCode);
        var hasPurchaseRequirement = await timing.MeasureAsync(
            "purchase-requirement",
            () => EvaluatePurchaseRequirementAsync(
                stock.StockCode,
                request.WarehouseNo,
                supplierCode,
                shouldCheckPurchaseRequirement,
                includePurchaseHistory,
                cancellationToken));

        var purchaseRequirementReason = hasPurchaseRequirement switch
        {
            true when supplierCode is not null => "Secili tedarikci ile urun arasinda gecerli eslesme bulundu.",
            true => "Urun icin satinalma sarti bulundu.",
            false when supplierCode is not null => "Secili tedarikci ile urun arasinda gecerli eslesme bulunamadi.",
            false => "Urun icin satinalma sarti bulunamadi.",
            _ => null
        };

        var price = await timing.MeasureAsync(
            "sales-price",
            () => FindSalesPriceAsync(
                stock.StockCode,
                request.WarehouseNo,
                matchedUnitPointer,
                cancellationToken));
        var purchasePrice = supplierCode is null
            ? null
            : await timing.MeasureAsync(
                "purchase-price",
                () => FindLatestPurchasePriceAsync(
                    stock.StockCode,
                    supplierCode,
                    request.WarehouseNo,
                    cancellationToken));

        var salesBlockCode = warehouseDetail?.SalesBlockCode ?? stock.SalesBlockCode;
        var orderBlockCode = warehouseDetail?.OrderBlockCode ?? stock.OrderBlockCode;
        var goodsAcceptanceBlockCode = warehouseDetail?.GoodsAcceptanceBlockCode ?? stock.GoodsAcceptanceBlockCode;
        var isSalesBlocked = IsBlocked(salesBlockCode);
        var isOrderBlocked = IsBlocked(orderBlockCode);
        var isGoodsAcceptanceBlocked = IsBlocked(goodsAcceptanceBlockCode);
        var isPassive = warehouseDetail?.IsPassive ?? stock.IsPassive.GetValueOrDefault();
        var isBlocked = isPassive || isSalesBlocked || isOrderBlocked || isGoodsAcceptanceBlocked;
        var isDlsExcludedForOperation = ShouldExcludeDlsForOperation(
            operationType,
            request.OperationType,
            screenCode,
            request.IsRefund,
            stock.StockName);

        var screenUsability = EvaluateScreenUsability(
            screenCode,
            isSalesBlocked,
            isOrderBlocked,
            isGoodsAcceptanceBlocked,
            isPassive);
        OperationEvaluation operationDecision;
        if (WarehouseOrderEligibilityRules.IsWarehouseOrderContext(operationType))
        {
            var warehouseOrderDecision = WarehouseOrderEligibilityRules.Evaluate(
                request.WarehouseNo,
                sourceWarehouseNo,
                isPassive,
                isDlsExcludedForOperation,
                isOrderBlocked,
                isAllowedForSourceWarehouse != false);
            operationDecision = warehouseOrderDecision.IsEligible
                ? EvaluateOperationUsability(
                    operationType,
                    isSalesBlocked,
                    isOrderBlocked,
                    isGoodsAcceptanceBlocked,
                    isPassive,
                    isAllowedForSourceWarehouse,
                    sourceWarehouseNo,
                    shouldEnforceTargetWarehouse ? targetWarehouse.IsAllowed : null,
                    hasPurchaseRequirement,
                    shouldEnforcePurchaseRequirement,
                    isDlsExcludedForOperation)
                : new OperationEvaluation(false, warehouseOrderDecision.Reason!);
        }
        else
        {
            operationDecision = EvaluateOperationUsability(
                operationType,
                isSalesBlocked,
                isOrderBlocked,
                isGoodsAcceptanceBlocked,
                isPassive,
                isAllowedForSourceWarehouse,
                sourceWarehouseNo,
                shouldEnforceTargetWarehouse ? targetWarehouse.IsAllowed : null,
                hasPurchaseRequirement,
                shouldEnforcePurchaseRequirement,
                isDlsExcludedForOperation);
        }

        var requiresZeroAcceptance = false;
        if (companyReceivingRouteDecision is { IsAllowed: false })
        {
            if (CompanyReceivingModelWarehouseValidationModes.IsEnforced(companyReceivingValidationMode))
            {
                requiresZeroAcceptance =
                    allowRoutedProductsWithZeroAcceptance && operationDecision.IsUsable;
                operationDecision = requiresZeroAcceptance
                    ? new OperationEvaluation(
                        true,
                        CompanyReceivingWarehouseRouteRules.BuildZeroAcceptanceReason(companyReceivingRouteDecision))
                    : new OperationEvaluation(false, companyReceivingRouteDecision.Reason!);
            }
            else
            {
                warnings.Add($"Uyari: {companyReceivingRouteDecision.Reason}");
            }
        }

        if (!operationDecision.IsUsable)
        {
            errors.Add(operationDecision.Reason);
        }

        return CreateResponse(
            true,
            resolvedLookup,
            request.WarehouseNo,
            screenCode,
            operationType,
            targetWarehouseNo,
            supplierCode,
            resolutionSource,
            stock.StockCode,
            stock.StockName,
            matchedBarcode,
            primaryBarcode,
            caseBarcode,
            unitsPerCase,
            matchedUnitPointer,
            matchedUnitName,
            matchedUnitMultiplier,
            unitMultiplier,
            barcodeKind,
            isBlocked,
            isSalesBlocked,
            isOrderBlocked,
            isGoodsAcceptanceBlocked,
            isPassive,
            screenUsability.IsUsable,
            isPrimaryBarcode,
            isCaseBarcode,
            isCaseBarcode ? matchedUnitMultiplier : null,
            isAlternativeBarcode,
            screenUsability.Reason,
            defaultSupplierCode,
            NormalizeOrNull(defaultSupplierName),
            targetWarehouse.IsAllowed,
            targetWarehouse.Reason,
            NormalizeOrNull(stock.ModelCode),
            targetWarehouse.ModelCodes,
            hasPurchaseRequirement,
            purchaseRequirementReason,
            price?.Price,
            price?.PriceTypeCode,
            purchasePrice?.NetPrice,
            purchasePrice?.GrossPrice,
            purchasePrice is null ? null : "purchase-requirement",
            purchasePrice?.SupplierCode,
            procurementType,
            procurementSource.SourceWarehouses,
            operationDecision.IsUsable,
            operationDecision.Reason,
            warnings,
            errors,
            NormalizeOrNull(stock.Unit1Name),
            requiresZeroAcceptance
                ? CompanyReceivingWarehouseRouteRules.ZeroAcceptanceDecisionCode
                : companyReceivingRouteDecision?.Code);
    }

    private async Task<BarcodeRow?> FindBarcodeRowAsync(
        IReadOnlyCollection<string> barcodes,
        CancellationToken cancellationToken)
    {
        var rows = await mikroDbContext.BARKOD_TANIMLARIs
            .AsNoTracking()
            .Where(row => row.bar_iptal != true && row.bar_kodu != null && barcodes.Contains(row.bar_kodu))
            .Select(row => new BarcodeRow(
                row.bar_kodu ?? string.Empty,
                row.bar_stokkodu,
                row.bar_birimpntr,
                row.bar_master ?? false,
                row.bar_icerigi))
            .ToListAsync(cancellationToken);

        return barcodes
            .Select(candidate => rows.FirstOrDefault(row => string.Equals(row.Barcode, candidate, StringComparison.Ordinal)))
            .FirstOrDefault(row => row is not null);
    }

    private async Task<IReadOnlyCollection<BarcodeRow>> FindPartialBarcodeRowsAsync(
        BarcodeLookupInfo lookup,
        CancellationToken cancellationToken)
    {
        if (!BarcodeLookupNormalizer.IsPartialSuffixCandidate(lookup.LookupBarcode))
        {
            return Array.Empty<BarcodeRow>();
        }

        var suffix = lookup.LookupBarcode;

        return await mikroDbContext.BARKOD_TANIMLARIs
            .AsNoTracking()
            .Where(row =>
                row.bar_iptal != true &&
                row.bar_kodu != null &&
                row.bar_kodu != string.Empty &&
                row.bar_kodu.EndsWith(suffix))
            .OrderBy(row => row.bar_kodu!.Length == suffix.Length ? 0 : 1)
            .ThenBy(row => row.bar_kodu)
            .Take(25)
            .Select(row => new BarcodeRow(
                row.bar_kodu ?? string.Empty,
                row.bar_stokkodu,
                row.bar_birimpntr,
                row.bar_master ?? false,
                row.bar_icerigi))
            .ToListAsync(cancellationToken);
    }

    internal async Task<BarcodeStockReferenceMatch?> FindStockSeedAsync(
        IReadOnlyCollection<string> lookupCandidates,
        CancellationToken cancellationToken)
    {
        var stocks = mikroDbContext.STOKLARs.AsNoTracking();
        // Keep the indexed lookup separate. SQL collation can match a non-identical
        // code, so only an ordinal code match may skip the GTIN fallback.
        var codeRows = await stocks
            .Where(stock => lookupCandidates.Contains(stock.sto_kod))
            .Select(stock => new BarcodeStockReference(stock.sto_kod, null))
            .ToListAsync(cancellationToken);
        var code = BarcodeResolutionLookupRules.SelectStockCode(codeRows, lookupCandidates);
        if (code is not null)
            return code;

        var rows = await stocks
            .Where(stock => stock.sto_kuresel_urun_numarasi != null &&
                stock.sto_kuresel_urun_numarasi != "" &&
                lookupCandidates.Contains(stock.sto_kuresel_urun_numarasi))
            .Select(stock => new BarcodeStockReference(
                stock.sto_kod,
                stock.sto_kuresel_urun_numarasi))
            .ToListAsync(cancellationToken);

        return BarcodeResolutionLookupRules.SelectStockReference(rows, lookupCandidates);
    }

    private async Task<TargetWarehouseEvaluation> EvaluateTargetWarehouseAsync(
        int? targetWarehouseNo,
        string? productModelCode,
        CancellationToken cancellationToken)
    {
        if (!targetWarehouseNo.HasValue)
        {
            return TargetWarehouseEvaluation.NotRequested;
        }

        var modelCodeText = await mikroDbContext.DEPOLARs
            .AsNoTracking()
            .Where(warehouse => warehouse.dep_no == targetWarehouseNo.Value)
            .Select(warehouse => warehouse.dep_barkod_yazici_yolu)
            .FirstOrDefaultAsync(cancellationToken);

        if (modelCodeText is null)
        {
            return new TargetWarehouseEvaluation(
                false,
                "Hedef depo bulunamadi veya model kod listesi okunamadi.",
                Array.Empty<string>());
        }

        var modelCodes = ParseModelCodes(modelCodeText);
        if (modelCodes.Count == 0)
        {
            return new TargetWarehouseEvaluation(
                null,
                "Hedef depo icin model kod listesi tanimli degil; hedef depo uygunlugu kontrol edilemedi.",
                modelCodes);
        }

        var normalizedProductModelCode = NormalizeOrNull(productModelCode);
        if (normalizedProductModelCode is null)
        {
            return new TargetWarehouseEvaluation(
                false,
                "Urun model kodu bos oldugu icin hedef depo uygunlugu saglanamadi.",
                modelCodes);
        }

        var isAllowed = modelCodes.Contains(normalizedProductModelCode, StringComparer.OrdinalIgnoreCase);
        return new TargetWarehouseEvaluation(
            isAllowed,
            isAllowed
                ? "Urun hedef deponun izinli model kodlari icinde."
                : "Urun hedef deponun izinli model kodlari icinde degil.",
            modelCodes);
    }

    private async Task<bool?> EvaluatePurchaseRequirementAsync(
        string stockCode,
        int warehouseNo,
        string? supplierCode,
        bool forceAnySupplierCheck,
        bool includePurchaseHistory,
        CancellationToken cancellationToken)
    {
        if (supplierCode is null && !forceAnySupplierCheck)
        {
            return null;
        }

        var connection = mikroDbContext.Database.GetDbConnection();
        var closeConnection = connection.State == ConnectionState.Closed;

        if (closeConnection)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            using var command = connection.CreateCommand();
            var compatibilityPredicate = CompanyProductCompatibilitySql.BuildMatchPredicate(
                "stock",
                "@supplierCode",
                "@warehouseNo",
                includePurchaseHistory,
                useNoLock: true);
            command.CommandText = $"""
                SELECT CASE WHEN EXISTS
                (
                    SELECT 1
                    FROM dbo.STOKLAR AS stock WITH (NOLOCK)
                    WHERE stock.sto_kod = @stockCode
                      AND {compatibilityPredicate}
                )
                THEN 1 ELSE 0 END;
                """;
            command.CommandType = CommandType.Text;
            command.CommandTimeout = RawSqlTimeoutSeconds;

            AddParameter(command, "@stockCode", stockCode, DbType.String);
            AddParameter(command, "@warehouseNo", warehouseNo, DbType.Int32);
            AddParameter(command, "@supplierCode", supplierCode, DbType.String);

            var result = await command.ExecuteScalarAsync(cancellationToken);
            return result is not null && result is not DBNull && Convert.ToInt32(result) == 1;
        }
        finally
        {
            if (closeConnection)
            {
                await connection.CloseAsync();
            }
        }
    }

    private async Task<PriceSnapshot?> FindSalesPriceAsync(
        string stockCode,
        int warehouseNo,
        int unitPointer,
        CancellationToken cancellationToken) =>
        await mikroDbContext.STOK_SATIS_FIYAT_LISTELERIs
            .AsNoTracking()
            .Where(price =>
                price.sfiyat_stokkod == stockCode &&
                price.sfiyat_deposirano == warehouseNo &&
                price.sfiyat_fiyati != null &&
                (price.sfiyat_birim_pntr == unitPointer ||
                 price.sfiyat_birim_pntr == 1 ||
                 price.sfiyat_birim_pntr == null))
            .OrderBy(price => price.sfiyat_birim_pntr == unitPointer ? 0 : 1)
            .ThenBy(price => price.sfiyat_listesirano ?? int.MaxValue)
            .ThenByDescending(price => price.sfiyat_lastup_date ?? price.sfiyat_create_date)
            .Select(price => new PriceSnapshot(
                price.sfiyat_fiyati,
                price.sfiyat_listesirano))
            .FirstOrDefaultAsync(cancellationToken);

    private async Task<PurchasePriceSnapshot?> FindLatestPurchasePriceAsync(
        string stockCode,
        string? supplierCode,
        int warehouseNo,
        CancellationToken cancellationToken)
    {
        var connection = mikroDbContext.Database.GetDbConnection();
        var closeConnection = connection.State == ConnectionState.Closed;

        if (closeConnection)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT TOP (1)
                    LTRIM(RTRIM(sas_cari_kod)) AS SupplierCode,
                    ISNULL(sas_brut_fiyat, 0) AS GrossPrice,
                    ISNULL(sas_isk_yuzde1, 0) AS DiscountRate1,
                    ISNULL(sas_isk_yuzde2, 0) AS DiscountRate2,
                    ISNULL(sas_isk_yuzde3, 0) AS DiscountRate3,
                    ISNULL(sas_isk_yuzde4, 0) AS DiscountRate4,
                    ISNULL(sas_isk_yuzde5, 0) AS DiscountRate5,
                    ISNULL(sas_isk_yuzde6, 0) AS DiscountRate6
                FROM dbo.SATINALMA_SARTLARI WITH (NOLOCK)
                WHERE sas_stok_kod = @stockCode
                  AND (@supplierCode IS NULL OR sas_cari_kod = @supplierCode)
                  AND ISNULL(sas_iptal, 0) = 0
                  AND (sas_depo_no IS NULL OR sas_depo_no IN (0, @warehouseNo))
                  AND (sas_basla_tarih IS NULL OR sas_basla_tarih <= GETDATE())
                  AND
                  (
                      sas_bitis_tarih IS NULL
                      OR sas_bitis_tarih <= CONVERT(date, '19000101', 112)
                      OR sas_bitis_tarih >= CONVERT(date, GETDATE())
                  )
                ORDER BY
                    CASE WHEN sas_depo_no = @warehouseNo THEN 0 ELSE 1 END,
                    ISNULL(sas_basla_tarih, CONVERT(datetime, '19000101', 112)) DESC,
                    ISNULL(sas_belge_tarih, CONVERT(datetime, '19000101', 112)) DESC,
                    ISNULL(sas_create_date, CONVERT(datetime, '19000101', 112)) DESC,
                    sas_Guid DESC;
                """;
            command.CommandType = CommandType.Text;
            command.CommandTimeout = RawSqlTimeoutSeconds;

            AddParameter(command, "@stockCode", stockCode, DbType.String);
            AddParameter(command, "@supplierCode", supplierCode, DbType.String);
            AddParameter(command, "@warehouseNo", warehouseNo, DbType.Int32);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return null;
            }

            var grossPrice = ReadDouble(reader, "GrossPrice");
            return new PurchasePriceSnapshot(
                CalculateNetPurchasePrice(
                    grossPrice,
                    ReadDouble(reader, "DiscountRate1"),
                    ReadDouble(reader, "DiscountRate2"),
                    ReadDouble(reader, "DiscountRate3"),
                    ReadDouble(reader, "DiscountRate4"),
                    ReadDouble(reader, "DiscountRate5"),
                    ReadDouble(reader, "DiscountRate6")),
                grossPrice,
                NormalizeOrNull(ReadString(reader, "SupplierCode")));
        }
        finally
        {
            if (closeConnection)
            {
                await connection.CloseAsync();
            }
        }
    }

    private static BarcodeResolutionDto CreateMissingResponse(
        BarcodeLookupInfo lookup,
        int warehouseNo,
        string? screenCode,
        string? operationType,
        int? targetWarehouseNo,
        string? supplierCode,
        string? resolutionSource,
        string? stockCode,
        string? matchedBarcode,
        int? matchedUnitPointer,
        string reason,
        IReadOnlyCollection<string> warnings,
        IReadOnlyCollection<string> errors) =>
        CreateResponse(
            isFound: false,
            lookup: lookup,
            warehouseNo: warehouseNo,
            screenCode: screenCode,
            operationType: operationType,
            targetWarehouseNo: targetWarehouseNo,
            supplierCode: supplierCode,
            resolutionSource: resolutionSource,
            stockCode: stockCode,
            stockName: null,
            matchedBarcode: matchedBarcode,
            primaryBarcode: null,
            caseBarcode: null,
            unitsPerCase: null,
            matchedUnitPointer: matchedUnitPointer,
            matchedUnitName: null,
            matchedUnitMultiplier: null,
            unitMultiplier: null,
            barcodeKind: resolutionSource,
            isBlocked: false,
            isSalesBlocked: false,
            isOrderBlocked: false,
            isGoodsAcceptanceBlocked: false,
            isPassive: false,
            isUsableInScreen: false,
            isPrimaryBarcode: false,
            isCaseBarcode: false,
            matchedUnitsPerCase: null,
            isAlternativeBarcode: false,
            usabilityReason: reason,
            defaultSupplierCode: null,
            defaultSupplierName: null,
            isAllowedForTargetWarehouse: null,
            targetWarehouseReason: null,
            productModelCode: null,
            targetWarehouseModelCodes: null,
            hasPurchaseRequirement: null,
            purchaseRequirementReason: null,
            salesPrice: null,
            priceTypeCode: null,
            purchasePrice: null,
            purchaseGrossPrice: null,
            purchasePriceSource: null,
            purchaseSupplierCode: null,
            procurementType: "Unassigned",
            sourceWarehouses: null,
            isUsableInOperation: false,
            operationDecision: reason,
            warnings: warnings,
            errors: errors);

    private static BarcodeResolutionDto CreateResponse(
        bool isFound,
        BarcodeLookupInfo lookup,
        int warehouseNo,
        string? screenCode,
        string? operationType,
        int? targetWarehouseNo,
        string? supplierCode,
        string? resolutionSource,
        string? stockCode,
        string? stockName,
        string? matchedBarcode,
        string? primaryBarcode,
        string? caseBarcode,
        double? unitsPerCase,
        int? matchedUnitPointer,
        string? matchedUnitName,
        double? matchedUnitMultiplier,
        double? unitMultiplier,
        string? barcodeKind,
        bool isBlocked,
        bool isSalesBlocked,
        bool isOrderBlocked,
        bool isGoodsAcceptanceBlocked,
        bool isPassive,
        bool isUsableInScreen,
        bool isPrimaryBarcode,
        bool isCaseBarcode,
        double? matchedUnitsPerCase,
        bool isAlternativeBarcode,
        string? usabilityReason,
        string? defaultSupplierCode,
        string? defaultSupplierName,
        bool? isAllowedForTargetWarehouse,
        string? targetWarehouseReason,
        string? productModelCode,
        IReadOnlyCollection<string>? targetWarehouseModelCodes,
        bool? hasPurchaseRequirement,
        string? purchaseRequirementReason,
        double? salesPrice,
        int? priceTypeCode,
        double? purchasePrice,
        double? purchaseGrossPrice,
        string? purchasePriceSource,
        string? purchaseSupplierCode,
        string procurementType,
        IReadOnlyCollection<ProductSourceWarehouseDto>? sourceWarehouses,
        bool isUsableInOperation,
        string? operationDecision,
        IReadOnlyCollection<string> warnings,
        IReadOnlyCollection<string> errors,
        string? primaryUnitName = null,
        string? operationDecisionCode = null) =>
        new(
            isFound,
            lookup.OriginalBarcode,
            warehouseNo,
            screenCode,
            resolutionSource,
            stockCode,
            stockName,
            matchedBarcode,
            primaryBarcode,
            caseBarcode,
            unitsPerCase,
            matchedUnitPointer,
            matchedUnitName,
            matchedUnitMultiplier,
            isBlocked,
            isSalesBlocked,
            isOrderBlocked,
            isGoodsAcceptanceBlocked,
            isUsableInScreen,
            usabilityReason,
            defaultSupplierCode,
            defaultSupplierName,
            lookup.LookupBarcode,
            lookup.IsVariableWeightBarcode,
            lookup.EmbeddedQuantity,
            lookup.EmbeddedQuantityUnit,
            lookup.IsCheckDigitValid,
            barcodeKind,
            isPrimaryBarcode,
            isCaseBarcode,
            isAlternativeBarcode,
            matchedUnitsPerCase,
            operationType,
            targetWarehouseNo,
            isAllowedForTargetWarehouse,
            targetWarehouseReason,
            productModelCode,
            targetWarehouseModelCodes,
            supplierCode,
            hasPurchaseRequirement,
            purchaseRequirementReason,
            salesPrice,
            priceTypeCode,
            isPassive,
            isUsableInOperation,
            operationDecision,
            warnings,
            errors,
            ResolveUnitMultiplier(unitMultiplier, unitsPerCase, matchedUnitsPerCase, matchedUnitMultiplier),
            purchasePrice,
            purchaseGrossPrice,
            purchasePriceSource,
            purchaseSupplierCode,
            procurementType,
            sourceWarehouses,
            primaryUnitName,
            operationDecisionCode);

    private static OperationEvaluation EvaluateScreenUsability(
        string? screenCode,
        bool isSalesBlocked,
        bool isOrderBlocked,
        bool isGoodsAcceptanceBlocked,
        bool isPassive)
    {
        var normalizedScreenCode = NormalizeOperationType(screenCode);

        if (normalizedScreenCode is null)
        {
            return new OperationEvaluation(true, "Ekran baglami verilmedigi icin sadece blok bilgisi donduruldu.");
        }

        return EvaluateOperationUsability(
            normalizedScreenCode,
            isSalesBlocked,
            isOrderBlocked,
            isGoodsAcceptanceBlocked,
            isPassive,
            null,
            null,
            null,
            null,
            false,
            false);
    }

    private static OperationEvaluation EvaluateOperationUsability(
        string? operationType,
        bool isSalesBlocked,
        bool isOrderBlocked,
        bool isGoodsAcceptanceBlocked,
        bool isPassive,
        bool? isAllowedForSourceWarehouse,
        int? sourceWarehouseNo,
        bool? isAllowedForTargetWarehouse,
        bool? hasPurchaseRequirement,
        bool shouldEnforcePurchaseRequirement,
        bool isDlsExcludedForOperation)
    {
        if (isPassive)
        {
            return new OperationEvaluation(false, "Urun pasif oldugu icin islemde kullanilamaz.");
        }

        if (isAllowedForSourceWarehouse == false)
        {
            return new OperationEvaluation(
                false,
                $"Urun kaynak depo {sourceWarehouseNo} siparis katalogunda bulunmuyor.");
        }

        if (isAllowedForTargetWarehouse == false)
        {
            return new OperationEvaluation(false, "Urun hedef depo icin uygun degil.");
        }

        if (shouldEnforcePurchaseRequirement && hasPurchaseRequirement == false)
        {
            return new OperationEvaluation(false, "Urun icin gerekli satinalma sarti bulunamadi.");
        }

        if (isDlsExcludedForOperation)
        {
            return new OperationEvaluation(false, "DLS urunler firma mal kabul ve siparis islemlerinde kullanilamaz.");
        }

        return operationType switch
        {
            "receiving" => isGoodsAcceptanceBlocked
                ? new OperationEvaluation(false, "Urun mal kabul icin bloklu.")
                : new OperationEvaluation(true, "Urun mal kabul isleminde kullanilabilir."),

            "count" => new OperationEvaluation(true, "Urun sayim isleminde kullanilabilir."),

            "order" => isOrderBlocked
                ? new OperationEvaluation(false, "Urun siparis icin bloklu.")
                : new OperationEvaluation(true, "Urun siparis isleminde kullanilabilir."),

            "shipment" => new OperationEvaluation(
                true,
                isSalesBlocked
                    ? "Urun satis/sevk cikis bloklu olarak isaretli; depolar arasi sevk isleminde bilgi olarak donduruldu."
                    : "Urun sevk isleminde kullanilabilir."),

            "return" or "waste" => BarcodeResolutionOperationRules.ShouldEnforceSalesBlock(operationType) && isSalesBlocked
                ? new OperationEvaluation(false, "Urun stok cikis, sevk, iade veya fire icin bloklu.")
                : new OperationEvaluation(true, "Urun iade veya fire isleminde kullanilabilir."),

            null => new OperationEvaluation(true, "Islem tipi verilmedigi icin genel blok bilgisi donduruldu."),

            _ => new OperationEvaluation(true, "Bu islem tipi icin ozel kullanilabilirlik kurali tanimli degil.")
        };
    }

    private static string? NormalizeOperationType(string? value)
    {
        var normalized = NormalizeOrNull(value)?.ToLowerInvariant();
        return normalized switch
        {
            "depo-mal-kabul" or "depo-mal-kabulleri" or "firma-mal-kabul" or "firma-mal-kabulleri" or
            "mal-kabul" or "mal-kabulleri" or "receiving" or "goods-receiving" => "receiving",

            "sayim" or "sayim-sonuclari" or "sayim-sonucu" or "count" or "inventory-count" => "count",

            "verilen-depo-siparisleri" or "verilen-firma-siparisleri" or "siparis" or "siparisler" or
            "order" or "purchase-order" or "warehouse-order" => "order",

            "giden-firma-sevkleri" or "giden-depolar-arasi-sevkler" or "sevk" or "sevkler" or
            "shipment" or "dispatch" => "shipment",

            "firma-iadeleri" or "giden-depo-iadeleri" or "iade" or "iadeler" or "return" => "return",

            "zayiat" or "zayiat-fisleri" or "fire" or "waste" or "masraf" or "masraf-fisleri" => "waste",

            _ => normalized
        };
    }

    private static string ResolveBarcodeKind(
        BarcodeLookupInfo lookup,
        string? resolutionSource,
        bool isPrimaryBarcode,
        bool isCaseBarcode,
        bool isAlternativeBarcode)
    {
        if (lookup.IsVariableWeightBarcode)
        {
            return "variable-weight";
        }

        if (isCaseBarcode)
        {
            return "case";
        }

        if (isPrimaryBarcode)
        {
            return "product";
        }

        if (isAlternativeBarcode)
        {
            return "alternative";
        }

        return resolutionSource ?? "unknown";
    }

    private static void AddTargetWarnings(
        TargetWarehouseEvaluation targetWarehouse,
        ICollection<string> warnings)
    {
        if (targetWarehouse.IsAllowed is null && targetWarehouse.Reason is not null)
        {
            warnings.Add(targetWarehouse.Reason);
        }
    }

    private static IReadOnlyCollection<string> ParseModelCodes(string value) =>
        value
            .Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static bool StartsWithDls(string? value) =>
        NormalizeOrNull(value)?.StartsWith("DLS", StringComparison.OrdinalIgnoreCase) == true;

    internal static bool ShouldExcludeDlsForOperation(
        string? operationType,
        string? rawOperationType,
        string? screenCode,
        bool? isRefund,
        string? stockName)
    {
        if (!StartsWithDls(stockName) || isRefund == true)
        {
            return false;
        }

        if (IsWarehouseReceiving(rawOperationType, screenCode))
        {
            return false;
        }

        return operationType is "receiving" or "order";
    }

    private static bool IsWarehouseReceiving(string? rawOperationType, string? rawScreenCode) =>
        IsWarehouseReceivingCode(rawOperationType) || IsWarehouseReceivingCode(rawScreenCode);

    private static bool IsWarehouseReceivingCode(string? value) =>
        NormalizeOrNull(value)?.ToLowerInvariant() is "depo-mal-kabul" or "depo-mal-kabulleri";

    private static bool IsBlocked(byte? value) =>
        value.GetValueOrDefault() != 0;

    private static string? GetUnitName(StockSnapshot stock, int? unitPointer) =>
        Math.Max(unitPointer.GetValueOrDefault(1), 1) switch
        {
            1 => NormalizeOrNull(stock.Unit1Name),
            2 => NormalizeOrNull(stock.Unit2Name),
            3 => NormalizeOrNull(stock.Unit3Name),
            4 => NormalizeOrNull(stock.Unit4Name),
            _ => NormalizeOrNull(stock.Unit1Name)
        };

    private static double? GetUnitMultiplier(StockSnapshot stock, int? unitPointer) =>
        Math.Max(unitPointer.GetValueOrDefault(1), 1) switch
        {
            1 => NormalizeMultiplier(stock.Unit1Multiplier),
            2 => NormalizeMultiplier(stock.Unit2Multiplier),
            3 => NormalizeMultiplier(stock.Unit3Multiplier),
            4 => NormalizeMultiplier(stock.Unit4Multiplier),
            _ => NormalizeMultiplier(stock.Unit1Multiplier)
        };

    private static double? ResolveUnitMultiplier(
        double? unitMultiplier,
        double? unitsPerCase,
        double? matchedUnitsPerCase,
        double? matchedUnitMultiplier)
    {
        var value = unitMultiplier ?? matchedUnitsPerCase ?? unitsPerCase ?? matchedUnitMultiplier;
        return NormalizeMultiplier(value);
    }

    private static double? NormalizeMultiplier(double? value)
    {
        if (!value.HasValue)
        {
            return null;
        }

        var normalized = Math.Abs(value.Value);
        return normalized <= 0d ? 1d : normalized;
    }

    private static string? NormalizeOrNull(string? value)
    {
        var normalized = value?.Trim();
        return string.IsNullOrWhiteSpace(normalized) ? null : normalized;
    }

    private static double CalculateNetPurchasePrice(
        double grossPrice,
        params double[] discountRates)
    {
        var netPrice = grossPrice;
        foreach (var discountRate in discountRates)
        {
            if (discountRate <= 0d)
            {
                continue;
            }

            netPrice -= netPrice * discountRate / 100d;
        }

        return Math.Round(netPrice, 4, MidpointRounding.AwayFromZero);
    }

    private static void AddParameter(DbCommand command, string name, object? value, DbType dbType)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = dbType;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    private static double ReadDouble(DbDataReader reader, string name) =>
        reader[name] is DBNull ? 0d : Convert.ToDouble(reader[name]);

    private static string ReadString(DbDataReader reader, string name) =>
        reader[name] is DBNull ? string.Empty : Convert.ToString(reader[name]) ?? string.Empty;

    private sealed record BarcodeRow(
        string Barcode,
        string? StockCode,
        byte? UnitPointer,
        bool IsMaster,
        byte? ContentCode);

    private sealed record StockSnapshot(
        string StockCode,
        string? StockName,
        string? GlobalTradeItemNo,
        string? DefaultSupplierCode,
        string? ModelCode,
        string? Unit1Name,
        double? Unit1Multiplier,
        string? Unit2Name,
        double? Unit2Multiplier,
        string? Unit3Name,
        double? Unit3Multiplier,
        string? Unit4Name,
        double? Unit4Multiplier,
        byte? SalesBlockCode,
        byte? OrderBlockCode,
        byte? GoodsAcceptanceBlockCode,
        bool? IsPassive);

    private sealed record WarehouseDetailSnapshot(
        byte? SalesBlockCode,
        byte? OrderBlockCode,
        byte? GoodsAcceptanceBlockCode,
        bool? IsPassive,
        string? SupplierCode,
        string? ProductManagerCode);

    private sealed record TargetWarehouseEvaluation(
        bool? IsAllowed,
        string? Reason,
        IReadOnlyCollection<string>? ModelCodes)
    {
        public static TargetWarehouseEvaluation NotRequested { get; } = new(null, null, null);
    }

    private sealed record PriceSnapshot(
        double? Price,
        int? PriceTypeCode);

    private sealed record PurchasePriceSnapshot(
        double NetPrice,
        double GrossPrice,
        string? SupplierCode);

    private sealed record OperationEvaluation(
        bool IsUsable,
        string Reason);
}

file static class BarcodeLookupInfoExtensions
{
    public static bool IsBarcodeCheckDigitInvalid(this BarcodeLookupInfo lookup) =>
        lookup.IsCheckDigitValid == false;
}

internal static class BarcodeResolutionOperationRules
{
    internal static bool ShouldEnforceSourceWarehouse(string? operationType, int? sourceWarehouseNo) =>
        sourceWarehouseNo.HasValue && string.Equals(operationType, "order", StringComparison.Ordinal);

    internal static bool ShouldEnforceTargetWarehouse(string? operationType) =>
        !string.Equals(operationType, "shipment", StringComparison.Ordinal);

    internal static bool ShouldCheckPurchaseRequirement(string? operationType, string? supplierCode) =>
        supplierCode is not null || operationType is "receiving" or "order";

    internal static bool ShouldEnforcePurchaseRequirement(string? operationType, string? supplierCode) =>
        operationType is "receiving" or "order" ||
        (operationType == "return" && supplierCode is not null);

    internal static bool ShouldEnforceSalesBlock(string? operationType) =>
        operationType is "return" or "waste";
}

internal sealed record BarcodeStockReference(
    string StockCode,
    string? GlobalTradeItemNo);

internal sealed record BarcodeStockReferenceMatch(
    string StockCode,
    string Source,
    string? MatchedReference);

internal static class BarcodeResolutionLookupRules
{
    internal static BarcodeStockReferenceMatch? SelectStockCode(
        IReadOnlyCollection<BarcodeStockReference> stockReferences,
        IReadOnlyCollection<string> lookupCandidates)
    {
        foreach (var candidate in lookupCandidates)
        {
            var stockCodeMatch = stockReferences.FirstOrDefault(reference =>
                string.Equals(reference.StockCode, candidate, StringComparison.Ordinal));
            if (stockCodeMatch is not null)
            {
                return new BarcodeStockReferenceMatch(
                    stockCodeMatch.StockCode,
                    "stock-code",
                    stockCodeMatch.StockCode);
            }
        }

        return null;
    }

    internal static BarcodeStockReferenceMatch? SelectStockReference(
        IReadOnlyCollection<BarcodeStockReference> stockReferences,
        IReadOnlyCollection<string> lookupCandidates)
    {
        var code = SelectStockCode(stockReferences, lookupCandidates);
        if (code is not null) return code;

        foreach (var candidate in lookupCandidates)
        {
            var gtinMatch = stockReferences.FirstOrDefault(reference =>
                string.Equals(reference.GlobalTradeItemNo, candidate, StringComparison.Ordinal));
            if (gtinMatch is not null)
            {
                return new BarcodeStockReferenceMatch(
                    gtinMatch.StockCode,
                    "gtin",
                    gtinMatch.GlobalTradeItemNo);
            }
        }

        return null;
    }
}

internal sealed class BarcodeResolutionTimingTracker
{
    private readonly Stopwatch _totalStopwatch = Stopwatch.StartNew();
    private readonly List<(string Phase, long DurationMs)> _phases = [];

    public string? CurrentPhase { get; private set; }

    public long TotalElapsedMs => _totalStopwatch.ElapsedMilliseconds;

    public async Task<T> MeasureAsync<T>(string phaseName, Func<Task<T>> action)
    {
        CurrentPhase = phaseName;
        var phaseStopwatch = Stopwatch.StartNew();
        try
        {
            return await action();
        }
        finally
        {
            phaseStopwatch.Stop();
            _phases.Add((phaseName, phaseStopwatch.ElapsedMilliseconds));
            CurrentPhase = null;
        }
    }

    public (string Phase, long DurationMs) GetSlowestPhase()
    {
        if (_phases.Count == 0)
        {
            return (CurrentPhase ?? "none", TotalElapsedMs);
        }

        var slowest = _phases[0];
        for (var i = 1; i < _phases.Count; i++)
        {
            if (_phases[i].DurationMs > slowest.DurationMs)
            {
                slowest = _phases[i];
            }
        }

        return slowest;
    }

    public string FormatBreakdown() =>
        _phases.Count == 0
            ? (CurrentPhase is null ? "none" : $"{CurrentPhase}:in-progress")
            : string.Join(", ", _phases.Select(item => $"{item.Phase}={item.DurationMs}ms"));
}
