using System.Data;
using System.Data.Common;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.Common;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.SearchProducts;
using FurpaMerkezApi.Infrastructure.Modules.Common;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.AramaIslemleri.SearchProducts;

public sealed class SearchProductsUseCase(
    MikroDbContext mikroDbContext,
    IMemoryCache cache,
    IOptionsMonitor<CompanyReceivingRulesOptions> companyReceivingRulesOptions,
    MikroWaitDiagnostics? diagnostics = null) : ISearchProductsUseCase
{
    private const int DefaultTake = 150;
    private const int MaxTake = 150;
    private const int MaxPartialBarcodeCandidates = 50;
    private static readonly TimeSpan SourceWarehouseCatalogCacheDuration = TimeSpan.FromMinutes(5);

    public async Task<IReadOnlyCollection<ProductLookupItemDto>> ExecuteAsync(
        ProductSearchRequest request,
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

        var requestedBarcode = NormalizeOrNull(request.Barcode);
        var barcodeLookup = requestedBarcode is null
            ? null
            : BarcodeLookupNormalizer.Normalize(requestedBarcode);
        var stockCode = NormalizeOrNull(request.StockCode);
        var stockName = NormalizeOrNull(request.StockName);
        var supplierCode = NormalizeOrNull(request.SupplierCode);
        var includePurchaseHistory = CompanyProductCompatibilitySql.ShouldIncludePurchaseHistory(
            request.OperationType,
            supplierCode);
        var isWarehouseOrderSearch = WarehouseOrderEligibilityRules.IsWarehouseOrderContext(
            request.OperationType);
        var isCompanyReceivingSearch = CompanyReceivingWarehouseRouteRules.IsCompanyReceivingContext(
            request.OperationType);

        if (barcodeLookup is null && stockCode is null && stockName is null && supplierCode is null)
        {
            throw new ArgumentException("At least one product search filter is required.");
        }

        if (stockName is { Length: < 2 })
        {
            throw new ArgumentException("Stock name search text must be at least 2 characters.", nameof(request.StockName));
        }

        var take = NormalizeTake(request.Take);
        var lookupTake = request.IncludeDelisted
            ? take
            : Math.Min(MaxTake, Math.Max(take, take * 3));
        using var observation = diagnostics?.WatchRead(mikroDbContext, "Ürün arama / Fiyat Gör", request.WarehouseNo);
        var connection = mikroDbContext.Database.GetDbConnection();
        var closeConnection = connection.State == ConnectionState.Closed;

        if (closeConnection)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            var sourceWarehouseStockCodes = request.SourceWarehouseNo.HasValue
                ? await GetSourceWarehouseStockCodesAsync(
                    connection,
                    request.SourceWarehouseNo.Value,
                    request.WarehouseNo,
                    cancellationToken)
                : null;

            if (!isWarehouseOrderSearch && sourceWarehouseStockCodes is { Count: 0 })
            {
                return Array.Empty<ProductLookupItemDto>();
            }

            var queryScope = new SearchScope(isWarehouseOrderSearch,
                isWarehouseOrderSearch ? null : sourceWarehouseStockCodes);

            IReadOnlyCollection<ProductLookupItemDto> products;

            if (barcodeLookup is not null)
            {
                products = await ReadProductsByBarcodeCandidatesAsync(
                    connection,
                    request.WarehouseNo,
                    barcodeLookup,
                    stockCode,
                    stockName,
                    supplierCode,
                    includePurchaseHistory,
                    lookupTake,
                    queryScope,
                    allowPartialSuffix: true,
                    cancellationToken);
            }
            else if (stockCode is null && IsDigitsOnly(stockName))
            {
                products = await ReadProductsByUnifiedNumericInputAsync(
                    connection,
                    request.WarehouseNo,
                    stockName!,
                    supplierCode,
                    includePurchaseHistory,
                    lookupTake,
                    queryScope,
                    cancellationToken);
            }
            else
            {
                products = await ReadProductsAsync(
                    connection,
                    request.WarehouseNo,
                    null,
                    stockCode,
                    stockName,
                    supplierCode,
                    includePurchaseHistory,
                    lookupTake,
                    null,
                    queryScope,
                    cancellationToken);
            }

            if (products.Count == 0 &&
                barcodeLookup is null &&
                IsDigitsOnly(stockCode))
            {
                var fallbackBarcodeLookup = BarcodeLookupNormalizer.Normalize(stockCode!);
                products = await ReadProductsByBarcodeCandidatesAsync(
                    connection,
                    request.WarehouseNo,
                    fallbackBarcodeLookup,
                    null,
                    null,
                    supplierCode,
                    includePurchaseHistory,
                    lookupTake,
                    queryScope,
                    allowPartialSuffix: true,
                    cancellationToken);
            }

            products = await ApplyDelistStateAsync(
                connection,
                products,
                request.WarehouseNo,
                isWarehouseOrderSearch || request.IncludeDelisted,
                take,
                cancellationToken);

            products = await EnrichWithPurchasePricesAsync(
                connection,
                products,
                supplierCode,
                request.WarehouseNo,
                cancellationToken);

            products = await EnrichWithProcurementSourcesAsync(
                connection,
                products,
                request.WarehouseNo,
                cancellationToken);

            if (isCompanyReceivingSearch &&
                !CompanyReceivingModelWarehouseValidationModes.IsDisabled(
                    companyReceivingRulesOptions.CurrentValue.ModelWarehouseValidationMode))
            {
                products = await ApplyCompanyReceivingRouteEligibilityAsync(
                    connection,
                    products,
                    request.WarehouseNo,
                    CompanyReceivingModelWarehouseValidationModes.IsEnforced(
                        companyReceivingRulesOptions.CurrentValue.ModelWarehouseValidationMode),
                    companyReceivingRulesOptions.CurrentValue.BranchAllowedModelCodes,
                    companyReceivingRulesOptions.CurrentValue.AllowRoutedProductsWithZeroAcceptance,
                    cancellationToken);
            }

            return isWarehouseOrderSearch
                ? ApplyWarehouseOrderEligibility(
                    products,
                    request.WarehouseNo,
                    request.SourceWarehouseNo,
                    sourceWarehouseStockCodes)
                : products;
        }
        finally
        {
            if (closeConnection)
            {
                await connection.CloseAsync();
            }
        }
    }

    private static async Task<IReadOnlyCollection<ProductLookupItemDto>> ApplyCompanyReceivingRouteEligibilityAsync(
        DbConnection connection,
        IReadOnlyCollection<ProductLookupItemDto> products,
        int receivingWarehouseNo,
        bool enforce,
        IReadOnlyCollection<string> branchAllowedModelCodes,
        bool allowRoutedProductsWithZeroAcceptance,
        CancellationToken cancellationToken)
    {
        var routes = await CompanyReceivingWarehouseRouteRules.ReadAsync(
            connection,
            products.Select(item => item.StockCode).ToArray(),
            receivingWarehouseNo,
            cancellationToken);

        return products
            .Select(product =>
            {
                if (!routes.TryGetValue(product.StockCode.Trim(), out var route))
                {
                    return product;
                }

                var decision = CompanyReceivingWarehouseRouteRules.Evaluate(
                    receivingWarehouseNo,
                    route,
                    branchAllowedModelCodes);
                if (decision.IsAllowed)
                {
                    return product;
                }

                var useZeroAcceptanceFlow =
                    enforce && allowRoutedProductsWithZeroAcceptance && product.IsUsableInOperation;
                if (!product.IsUsableInOperation)
                {
                    return product;
                }

                return product with
                {
                    IsUsableInOperation = !enforce || useZeroAcceptanceFlow,
                    OperationDecisionCode = useZeroAcceptanceFlow
                        ? CompanyReceivingWarehouseRouteRules.ZeroAcceptanceDecisionCode
                        : decision.Code,
                    OperationDecision = enforce
                        ? useZeroAcceptanceFlow
                            ? CompanyReceivingWarehouseRouteRules.BuildZeroAcceptanceReason(decision)
                            : decision.Reason
                        : $"Uyari: {decision.Reason}"
                };
            })
            .ToArray();
    }

    private static IReadOnlyCollection<ProductLookupItemDto> ApplyWarehouseOrderEligibility(
        IReadOnlyCollection<ProductLookupItemDto> products,
        int targetWarehouseNo,
        int? sourceWarehouseNo,
        IReadOnlySet<string>? sourceWarehouseStockCodes) =>
        products
            .Select(product =>
            {
                var isAllowedForSourceWarehouse =
                    sourceWarehouseStockCodes is null ||
                    sourceWarehouseStockCodes.Contains(product.StockCode.Trim());
                var decision = WarehouseOrderEligibilityRules.Evaluate(
                    targetWarehouseNo,
                    sourceWarehouseNo,
                    product.IsPassive,
                    product.IsDelisted,
                    product.IsOrderBlocked,
                    isAllowedForSourceWarehouse);

                return product with
                {
                    IsUsableInOperation = decision.IsEligible,
                    OperationDecisionCode = decision.Code,
                    OperationDecision = decision.Reason
                };
            })
            .ToArray();

    private readonly record struct SearchScope(bool WarehouseOrder, IReadOnlySet<string>? SourceStockCodes);

    private static async Task<IReadOnlyCollection<ProductLookupItemDto>> ReadProductsByUnifiedNumericInputAsync(
        DbConnection connection,
        int warehouseNo,
        string input,
        string? supplierCode,
        bool includePurchaseHistory,
        int take,
        SearchScope scope,
        CancellationToken cancellationToken)
    {
        var stockCodeProducts = await ReadProductsAsync(
            connection,
            warehouseNo,
            null,
            input,
            null,
            supplierCode,
            includePurchaseHistory,
            take,
            null,
            scope,
            cancellationToken);

        // Numeric input is ambiguous, but stock code has always had precedence.
        // Avoid a second full procedure execution once that preferred lookup succeeded.
        if (stockCodeProducts.Count > 0)
        {
            return stockCodeProducts;
        }

        var barcodeLookup = BarcodeLookupNormalizer.Normalize(input);
        var exactBarcodeProducts = await ReadProductsByBarcodeCandidatesAsync(
            connection,
            warehouseNo,
            barcodeLookup,
            null,
            null,
            supplierCode,
            includePurchaseHistory,
            take,
            scope,
            allowPartialSuffix: false,
            cancellationToken);
        if (exactBarcodeProducts.Count > 0)
        {
            return exactBarcodeProducts;
        }

        return await ReadProductsByPartialBarcodeSuffixAsync(
            connection,
            warehouseNo,
            barcodeLookup,
            null,
            null,
            supplierCode,
            includePurchaseHistory,
            take,
            scope,
            cancellationToken);
    }

    private static async Task<IReadOnlyCollection<ProductLookupItemDto>> ReadProductsByBarcodeCandidatesAsync(
        DbConnection connection,
        int warehouseNo,
        BarcodeLookupInfo barcodeLookup,
        string? stockCode,
        string? stockName,
        string? supplierCode,
        bool includePurchaseHistory,
        int take,
        SearchScope scope,
        bool allowPartialSuffix,
        CancellationToken cancellationToken)
    {
        foreach (var barcode in BarcodeLookupNormalizer.GetLookupCandidates(barcodeLookup))
        {
            var products = await ReadProductsAsync(
                connection,
                warehouseNo,
                barcode,
                stockCode,
                stockName,
                supplierCode,
                includePurchaseHistory,
                take,
                barcodeLookup,
                scope,
                cancellationToken);

            if (products.Count > 0)
            {
                return products;
            }
        }

        if (!allowPartialSuffix)
        {
            return Array.Empty<ProductLookupItemDto>();
        }

        var exactReferences = BarcodeLookupNormalizer.GetLookupCandidates(barcodeLookup);
        foreach (var exactStockReference in exactReferences)
        {
            var exactStockProducts = await ReadProductsAsync(
                connection,
                warehouseNo,
                null,
                exactStockReference,
                stockName,
                supplierCode,
                includePurchaseHistory,
                take,
                barcodeLookup,
                scope,
                cancellationToken);

            if (exactStockProducts.Count > 0)
            {
                return exactStockProducts;
            }
        }

        if (await HasExactBarcodeOrStockReferenceAsync(connection, exactReferences, cancellationToken))
        {
            return Array.Empty<ProductLookupItemDto>();
        }

        return await ReadProductsByPartialBarcodeSuffixAsync(
            connection,
            warehouseNo,
            barcodeLookup,
            stockCode,
            stockName,
            supplierCode,
            includePurchaseHistory,
            take,
            scope,
            cancellationToken);
    }

    private static async Task<bool> HasExactBarcodeOrStockReferenceAsync(
        DbConnection connection,
        IReadOnlyCollection<string> references,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        var referenceParameters = references
            .Select((reference, index) =>
            {
                var parameterName = $"@exactReference{index}";
                AddParameter(command, parameterName, reference);
                return parameterName;
            })
            .ToArray();

        command.CommandText = $"""
            WITH LookupReference AS
            (
                SELECT Reference
                FROM (VALUES {string.Join(", ", referenceParameters.Select(parameter => $"({parameter})"))})
                    AS lookup(Reference)
            )
            SELECT CASE WHEN
                EXISTS
                (
                    SELECT 1
                    FROM dbo.BARKOD_TANIMLARI AS barcode WITH (NOLOCK)
                    INNER JOIN LookupReference AS lookup
                        ON lookup.Reference = LTRIM(RTRIM(barcode.bar_kodu))
                    WHERE ISNULL(barcode.bar_iptal, 0) <> 1
                )
                OR EXISTS
                (
                    SELECT 1
                    FROM dbo.STOKLAR AS stock WITH (NOLOCK)
                    INNER JOIN LookupReference AS lookup
                        ON lookup.Reference = LTRIM(RTRIM(stock.sto_kod))
                        OR lookup.Reference = LTRIM(RTRIM(ISNULL(stock.sto_kuresel_urun_numarasi, N'')))
                )
            THEN 1 ELSE 0 END;
            """;
        command.CommandType = CommandType.Text;
        command.CommandTimeout = 300;

        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is not null && result is not DBNull && Convert.ToInt32(result) == 1;
    }

    private static async Task<IReadOnlyCollection<ProductLookupItemDto>> ReadProductsByPartialBarcodeSuffixAsync(
        DbConnection connection,
        int warehouseNo,
        BarcodeLookupInfo barcodeLookup,
        string? stockCode,
        string? stockName,
        string? supplierCode,
        bool includePurchaseHistory,
        int take,
        SearchScope scope,
        CancellationToken cancellationToken)
    {
        if (!BarcodeLookupNormalizer.IsPartialSuffixCandidate(barcodeLookup.LookupBarcode))
        {
            return Array.Empty<ProductLookupItemDto>();
        }

        var exactCandidates = BarcodeLookupNormalizer
            .GetLookupCandidates(barcodeLookup)
            .ToHashSet(StringComparer.Ordinal);
        var suffixCandidates = await ReadPartialBarcodeSuffixCandidatesAsync(
            connection,
            barcodeLookup.LookupBarcode,
            Math.Min(Math.Max(take, DefaultTake), MaxPartialBarcodeCandidates),
            cancellationToken);
        var products = new List<ProductLookupItemDto>(take);
        var seenStockCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var barcode in suffixCandidates.Where(candidate => !exactCandidates.Contains(candidate)))
        {
            var candidateProducts = await ReadProductsAsync(
                connection,
                warehouseNo,
                barcode,
                stockCode,
                stockName,
                supplierCode,
                includePurchaseHistory,
                take,
                barcodeLookup,
                scope,
                cancellationToken);

            foreach (var product in candidateProducts)
            {
                if (!string.IsNullOrWhiteSpace(product.StockCode) &&
                    !seenStockCodes.Add(product.StockCode))
                {
                    continue;
                }

                products.Add(product);

                if (products.Count >= take)
                {
                    return products;
                }
            }
        }

        return products;
    }

    // A supplier predicate spans stock, branch and purchase terms. Bind a stock code
    // only when all matching barcode rows agree, including different unit pointers.
    internal static async Task<(bool Found, string? StockCode)> ResolveBarcodeStockAsync(
        DbConnection connection, string barcode, CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT DISTINCT TOP (2) bar_stokkodu
            FROM dbo.BARKOD_TANIMLARI
            WHERE bar_kodu = @barcode AND bar_stokkodu IS NOT NULL;
            """;
        AddParameter(command, "@barcode", barcode);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return (false, null);
        var code = reader.GetString(0);
        return (true, await reader.ReadAsync(cancellationToken) ? null : code);
    }

    private static async Task<IReadOnlyCollection<ProductLookupItemDto>> ReadProductsAsync(
        DbConnection connection,
        int warehouseNo,
        string? barcode,
        string? stockCode,
        string? stockName,
        string? supplierCode,
        bool includePurchaseHistory,
        int take,
        BarcodeLookupInfo? barcodeLookup,
        SearchScope scope,
        CancellationToken cancellationToken)
    {
        var products = new List<ProductLookupItemDto>(take);

        if (stockCode is null && !string.IsNullOrWhiteSpace(barcode) && !string.IsNullOrWhiteSpace(supplierCode))
        {
            var candidate = await ResolveBarcodeStockAsync(connection, barcode, cancellationToken);
            if (!candidate.Found) return products;
            stockCode = candidate.StockCode;
        }

        using var command = connection.CreateCommand();
        command.CommandText = BuildProductSearchSql(
            barcode,
            stockCode,
            stockName,
            supplierCode,
            includePurchaseHistory, scope.WarehouseOrder, limitInSql: scope.SourceStockCodes is null);
        // A source warehouse filter runs in the reader and may discard earlier rows.
        if (scope.SourceStockCodes is null)
            AddParameter(command, "@take", take);
        command.CommandType = CommandType.Text;
        command.CommandTimeout = 300;

        AddParameter(command, "@warehouseNo", warehouseNo);

        if (barcode is not null)
        {
            AddParameter(command, "@barcode", barcode);
        }

        if (stockCode is not null)
        {
            AddParameter(command, "@stockCode", stockCode);
        }

        if (stockName is not null)
        {
            AddParameter(command, "@stockName", stockName);
        }

        if (supplierCode is not null)
        {
            AddParameter(command, "@supplierCode", supplierCode);
        }

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        while (products.Count < take && await reader.ReadAsync(cancellationToken))
        {
            var resultStockCode = ReadString(reader, "StokKod");
            if (scope.SourceStockCodes is not null &&
                !scope.SourceStockCodes.Contains(resultStockCode))
            {
                continue;
            }

            var salesBlockCode = ReadNullableInt(reader, "SatisDursun");
            var orderBlockCode = ReadNullableInt(reader, "SipDursun");
            var goodsAcceptanceBlockCode = ReadNullableInt(reader, "MalKabulDursun");
            var primaryUnitMultiplier = ReadDouble(reader, "BirimKatsayisi");
            var secondaryUnitMultiplier = NormalizeUnitMultiplier(ReadDouble(reader, "BirimKatsayisi2"));
            var resolvedBarcodeLookup = barcodeLookup is null
                ? null
                : BarcodeLookupNormalizer.ResolveMatchedQuantity(
                    barcodeLookup,
                    barcode,
                    ReadString(reader, "AnaBirimAd"));

            products.Add(new ProductLookupItemDto(
                ReadInt(reader, "DepoNo"),
                ReadString(reader, "BarKodu"),
                resultStockCode,
                ReadString(reader, "StokIsim"),
                ReadDouble(reader, "Fiyati"),
                ReadInt(reader, "FiyatTipKodu"),
                ReadString(reader, "BirimAd"),
                secondaryUnitMultiplier > 0d ? secondaryUnitMultiplier : NormalizeUnitMultiplier(primaryUnitMultiplier, 1d),
                ReadString(reader, "BirimAd2"),
                secondaryUnitMultiplier,
                salesBlockCode,
                orderBlockCode,
                goodsAcceptanceBlockCode,
                IsBlocked(salesBlockCode),
                IsBlocked(orderBlockCode),
                IsBlocked(goodsAcceptanceBlockCode),
                ReadString(reader, "UrunSorumlusu"),
                resolvedBarcodeLookup?.OriginalBarcode,
                resolvedBarcodeLookup?.LookupBarcode,
                resolvedBarcodeLookup?.IsVariableWeightBarcode ?? false,
                resolvedBarcodeLookup?.EmbeddedQuantity,
                resolvedBarcodeLookup?.EmbeddedQuantityUnit,
                resolvedBarcodeLookup?.IsCheckDigitValid));
        }

        return products;
    }

    internal static string BuildProductSearchSql(
        string? barcode,
        string? stockCode,
        string? stockName,
        string? supplierCode,
        bool includePurchaseHistory = false,
        bool warehouseOrder = false,
        bool limitInSql = false)
    {
        // Same four units and nonblank-name rule as Mikro's vertical unit view.
        const string unitName = """
            CASE price.sfiyat_birim_pntr
                WHEN 1 THEN stock.sto_birim1_ad WHEN 2 THEN stock.sto_birim2_ad
                WHEN 3 THEN stock.sto_birim3_ad WHEN 4 THEN stock.sto_birim4_ad END
            """;
        var barcodeJoin = warehouseOrder && string.IsNullOrWhiteSpace(barcode)
            ? """
              CROSS APPLY (
                  SELECT TOP (1) b.bar_kodu
                  FROM dbo.BARKOD_TANIMLARI AS b WITH (NOLOCK)
                  WHERE b.bar_stokkodu = stock.sto_kod
                    AND b.bar_birimpntr = price.sfiyat_birim_pntr
                    AND ISNULL(b.bar_iptal, 0) = 0 AND b.bar_kodu <> ''
                  ORDER BY ISNULL(b.bar_master, 0) DESC, b.bar_kodu
              ) AS barcode
              """
            : """
              INNER JOIN dbo.BARKOD_TANIMLARI AS barcode WITH (NOLOCK)
                  ON barcode.bar_stokkodu = stock.sto_kod
                 AND barcode.bar_birimpntr = price.sfiyat_birim_pntr
              """;
        var sql = new System.Text.StringBuilder(
            $"""
            SELECT DISTINCT{(limitInSql ? " TOP (@take)" : "")}
                warehouse.sdp_depo_no AS DepoNo,
                barcode.bar_kodu AS BarKodu,
                price.sfiyat_stokkod AS StokKod,
                stock.sto_isim AS StokIsim,
                price.sfiyat_fiyati AS Fiyati,
                price.sfiyat_birim_pntr AS FiyatTipKodu,
                {unitName} AS BirimAd,
                CASE price.sfiyat_birim_pntr
                    WHEN 1 THEN stock.sto_birim1_katsayi WHEN 2 THEN stock.sto_birim2_katsayi
                    WHEN 3 THEN stock.sto_birim3_katsayi WHEN 4 THEN stock.sto_birim4_katsayi END AS BirimKatsayisi,
                stock.sto_birim1_ad AS AnaBirimAd,
                stock.sto_birim2_ad AS BirimAd2,
                stock.sto_birim2_katsayi * -1 AS BirimKatsayisi2,
                warehouse.sdp_satisdursun AS SatisDursun,
                warehouse.sdp_sipdursun AS SipDursun,
                warehouse.sdp_malkabuldursun AS MalKabulDursun,
                stock.sto_urun_sorkod AS UrunSorumlusu
            FROM dbo.STOKLAR AS stock WITH (NOLOCK)
            INNER JOIN dbo.STOK_SATIS_FIYAT_LISTELERI AS price WITH (NOLOCK)
                ON price.sfiyat_stokkod = stock.sto_kod
            INNER JOIN dbo.STOK_DEPO_DETAYLARI AS warehouse WITH (NOLOCK)
                ON warehouse.sdp_depo_no = @warehouseNo
               AND warehouse.sdp_depo_kod = price.sfiyat_stokkod
            {barcodeJoin}
            WHERE price.sfiyat_odemeplan = 0
              AND LTRIM(RTRIM({unitName})) <> N''
              AND price.sfiyat_listesirano = 1
              AND price.sfiyat_deposirano = @warehouseNo
            """);

        if (!string.IsNullOrWhiteSpace(barcode))
        {
            sql.AppendLine("  AND barcode.bar_kodu = @barcode");
            if (warehouseOrder)
                sql.AppendLine("  AND ISNULL(barcode.bar_iptal, 0) = 0");
        }

        if (!string.IsNullOrWhiteSpace(stockCode))
        {
            sql.AppendLine("  AND price.sfiyat_stokkod = @stockCode");
        }

        if (!string.IsNullOrWhiteSpace(stockName))
        {
            sql.AppendLine("  AND stock.sto_isim LIKE N'%' + @stockName + N'%'");
        }

        if (!string.IsNullOrWhiteSpace(supplierCode))
        {
            sql.AppendLine("  AND " + CompanyProductCompatibilitySql.BuildMatchPredicate(
                "stock",
                "@supplierCode",
                "@warehouseNo",
                includePurchaseHistory,
                useNoLock: true));
        }

        sql.AppendLine().AppendLine("ORDER BY price.sfiyat_stokkod, barcode.bar_kodu;");
        return sql.ToString();
    }

    private async Task<IReadOnlySet<string>> GetSourceWarehouseStockCodesAsync(
        DbConnection connection,
        int sourceWarehouseNo,
        int targetWarehouseNo,
        CancellationToken cancellationToken)
    {
        var cacheKey = $"product-search:source-warehouse-catalog:{sourceWarehouseNo}:target:{targetWarehouseNo}";
        if (cache.TryGetValue(cacheKey, out IReadOnlySet<string>? stockCodes) && stockCodes is not null)
        {
            return stockCodes;
        }

        stockCodes = await SourceWarehouseOrderCatalogReader.ReadStockCodesAsync(
            connection,
            sourceWarehouseNo,
            stockCode: null,
            cancellationToken,
            targetWarehouseNo);
        cache.Set(cacheKey, stockCodes, SourceWarehouseCatalogCacheDuration);
        return stockCodes;
    }

    private static async Task<IReadOnlyCollection<ProductLookupItemDto>> ApplyDelistStateAsync(
        DbConnection connection,
        IReadOnlyCollection<ProductLookupItemDto> products,
        int warehouseNo,
        bool includeDelisted,
        int take,
        CancellationToken cancellationToken)
    {
        if (products.Count == 0)
        {
            return products;
        }

        var stockCodes = products
            .Select(product => NormalizeOrNull(product.StockCode))
            .Where(stockCode => stockCode is not null)
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxTake)
            .ToArray();

        if (stockCodes.Length == 0)
        {
            return products.Take(take).ToArray();
        }

        var delistStates = await ReadDelistStatesAsync(
            connection,
            stockCodes,
            warehouseNo,
            cancellationToken);

        return products
            .Select(product =>
            {
                var stockCode = NormalizeOrNull(product.StockCode);
                var delistState = stockCode is not null && delistStates.TryGetValue(stockCode, out var state)
                    ? state
                    : DelistState.Active;

                return product with
                {
                    IsPassive = delistState.IsPassive,
                    IsDelisted = delistState.IsDelisted,
                    DelistReason = delistState.Reason
                };
            })
            .Where(product => includeDelisted || !product.IsDelisted)
            .Take(take)
            .ToArray();
    }

    private static async Task<Dictionary<string, DelistState>> ReadDelistStatesAsync(
        DbConnection connection,
        IReadOnlyCollection<string> stockCodes,
        int warehouseNo,
        CancellationToken cancellationToken)
    {
        var delistStates = new Dictionary<string, DelistState>(StringComparer.OrdinalIgnoreCase);
        using var command = connection.CreateCommand();
        var stockCodeParameterNames = stockCodes
            .Select((stockCode, index) =>
            {
                var parameterName = $"@delistStockCode{index}";
                AddParameter(command, parameterName, stockCode);
                return parameterName;
            })
            .ToArray();

        command.CommandText = $"""
            SELECT
                LTRIM(RTRIM(stock.sto_kod)) AS StockCode,
                ISNULL(warehouseDetail.sdp_Pasif_fl, ISNULL(stock.sto_pasif_fl, 0)) AS IsPassive,
                LTRIM(RTRIM(ISNULL(stock.sto_model_kodu, ''))) AS ModelCode,
                LTRIM(RTRIM(ISNULL(stock.sto_isim, ''))) AS StockName
            FROM dbo.STOKLAR AS stock WITH (NOLOCK)
            LEFT JOIN dbo.STOK_DEPO_DETAYLARI AS warehouseDetail WITH (NOLOCK)
                ON warehouseDetail.sdp_depo_kod = stock.sto_kod
               AND warehouseDetail.sdp_depo_no = @warehouseNo
            WHERE stock.sto_kod IN ({string.Join(", ", stockCodeParameterNames)});
            """;
        command.CommandType = CommandType.Text;
        command.CommandTimeout = 300;

        AddParameter(command, "@warehouseNo", warehouseNo);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var stockCode = ReadString(reader, "StockCode");
            if (string.IsNullOrWhiteSpace(stockCode))
            {
                continue;
            }

            var isPassive = ReadBool(reader, "IsPassive");
            var isDls = StartsWithDls(ReadString(reader, "StockName"));

            delistStates[stockCode] = new DelistState(
                isPassive,
                isDls,
                BuildDelistReason(isPassive, isDls));
        }

        return delistStates;
    }

    private static async Task<IReadOnlyCollection<ProductLookupItemDto>> EnrichWithPurchasePricesAsync(
        DbConnection connection,
        IReadOnlyCollection<ProductLookupItemDto> products,
        string? supplierCode,
        int warehouseNo,
        CancellationToken cancellationToken)
    {
        if (products.Count == 0 || supplierCode is null)
        {
            return products;
        }

        var stockCodes = products
            .Select(product => NormalizeOrNull(product.StockCode))
            .Where(stockCode => stockCode is not null)
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxTake)
            .ToArray();

        if (stockCodes.Length == 0)
        {
            return products;
        }

        var purchasePrices = await ReadLatestPurchasePricesAsync(
            connection,
            stockCodes,
            supplierCode,
            warehouseNo,
            cancellationToken);

        if (purchasePrices.Count == 0)
        {
            return products;
        }

        return products
            .Select(product =>
            {
                var stockCode = NormalizeOrNull(product.StockCode);
                return stockCode is not null && purchasePrices.TryGetValue(stockCode, out var purchasePrice)
                    ? product with
                    {
                        PurchasePrice = purchasePrice.NetPrice,
                        PurchaseGrossPrice = purchasePrice.GrossPrice,
                        PurchasePriceSource = "purchase-requirement",
                        PurchaseSupplierCode = purchasePrice.SupplierCode
                    }
                    : product;
            })
            .ToArray();
    }

    private static async Task<Dictionary<string, PurchasePriceSnapshot>> ReadLatestPurchasePricesAsync(
        DbConnection connection,
        IReadOnlyCollection<string> stockCodes,
        string? supplierCode,
        int warehouseNo,
        CancellationToken cancellationToken)
    {
        var purchasePrices = new Dictionary<string, PurchasePriceSnapshot>(StringComparer.OrdinalIgnoreCase);
        using var command = connection.CreateCommand();
        var stockCodeParameterNames = stockCodes
            .Select((stockCode, index) =>
            {
                var parameterName = $"@stockCode{index}";
                AddParameter(command, parameterName, stockCode);
                return parameterName;
            })
            .ToArray();

        command.CommandText = $"""
            WITH LatestPurchaseTerms AS
            (
                SELECT
                    LTRIM(RTRIM(sas_stok_kod)) AS StockCode,
                    LTRIM(RTRIM(sas_cari_kod)) AS SupplierCode,
                    ISNULL(sas_brut_fiyat, 0) AS GrossPrice,
                    ISNULL(sas_isk_yuzde1, 0) AS DiscountRate1,
                    ISNULL(sas_isk_yuzde2, 0) AS DiscountRate2,
                    ISNULL(sas_isk_yuzde3, 0) AS DiscountRate3,
                    ISNULL(sas_isk_yuzde4, 0) AS DiscountRate4,
                    ISNULL(sas_isk_yuzde5, 0) AS DiscountRate5,
                    ISNULL(sas_isk_yuzde6, 0) AS DiscountRate6,
                    ROW_NUMBER() OVER
                    (
                        PARTITION BY LTRIM(RTRIM(sas_stok_kod))
                        ORDER BY
                            CASE WHEN sas_depo_no = @warehouseNo THEN 0 ELSE 1 END,
                            ISNULL(sas_basla_tarih, CONVERT(datetime, '19000101', 112)) DESC,
                            ISNULL(sas_belge_tarih, CONVERT(datetime, '19000101', 112)) DESC,
                            ISNULL(sas_create_date, CONVERT(datetime, '19000101', 112)) DESC,
                            sas_Guid DESC
                    ) AS RowNo
                FROM dbo.SATINALMA_SARTLARI WITH (NOLOCK)
                WHERE sas_stok_kod IS NOT NULL
                  AND LTRIM(RTRIM(sas_stok_kod)) IN ({string.Join(", ", stockCodeParameterNames)})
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
            )
            SELECT
                StockCode,
                SupplierCode,
                GrossPrice,
                DiscountRate1,
                DiscountRate2,
                DiscountRate3,
                DiscountRate4,
                DiscountRate5,
                DiscountRate6
            FROM LatestPurchaseTerms
            WHERE RowNo = 1;
            """;
        command.CommandType = CommandType.Text;
        command.CommandTimeout = 300;

        AddParameter(command, "@supplierCode", supplierCode);
        AddParameter(command, "@warehouseNo", warehouseNo);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var stockCode = ReadString(reader, "StockCode");
            if (string.IsNullOrWhiteSpace(stockCode))
            {
                continue;
            }

            var grossPrice = ReadDouble(reader, "GrossPrice");
            purchasePrices[stockCode] = new PurchasePriceSnapshot(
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

        return purchasePrices;
    }

    private static async Task<IReadOnlyCollection<ProductLookupItemDto>> EnrichWithProcurementSourcesAsync(
        DbConnection connection,
        IReadOnlyCollection<ProductLookupItemDto> products,
        int warehouseNo,
        CancellationToken cancellationToken)
    {
        if (products.Count == 0)
        {
            return products;
        }

        var stockCodes = products
            .Select(product => NormalizeOrNull(product.StockCode))
            .Where(stockCode => stockCode is not null)
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxTake)
            .ToArray();

        if (stockCodes.Length == 0)
        {
            return products;
        }

        var procurementSources = await SourceWarehouseOrderCatalogReader.ReadProcurementSourcesAsync(
            connection,
            stockCodes,
            warehouseNo,
            cancellationToken);

        return products
            .Select(product =>
            {
                var stockCode = NormalizeOrNull(product.StockCode);
                var source = stockCode is not null && procurementSources.TryGetValue(stockCode, out var value)
                    ? value
                    : SourceWarehouseProcurementSnapshot.Empty;

                return product with
                {
                    ModelCode = source.ModelCode,
                    ProcurementType = SourceWarehouseOrderCatalogReader.ResolveProcurementType(
                        source.SourceWarehouses.Count > 0,
                        source.HasPurchaseRequirement),
                    SourceWarehouses = source.SourceWarehouses,
                    HasPurchaseRequirement = source.HasPurchaseRequirement
                };
            })
            .ToArray();
    }

    private static double CalculateNetPurchasePrice(
        double grossPrice,
        double discountRate1,
        double discountRate2,
        double discountRate3,
        double discountRate4,
        double discountRate5,
        double discountRate6)
    {
        var netPrice = grossPrice;
        foreach (var discountRate in new[]
                 {
                     discountRate1,
                     discountRate2,
                     discountRate3,
                     discountRate4,
                     discountRate5,
                     discountRate6
                 })
        {
            if (discountRate <= 0d)
            {
                continue;
            }

            netPrice -= netPrice * discountRate / 100d;
        }

        return Math.Round(netPrice, 4, MidpointRounding.AwayFromZero);
    }

    private static async Task<IReadOnlyCollection<string>> ReadPartialBarcodeSuffixCandidatesAsync(
        DbConnection connection,
        string suffix,
        int take,
        CancellationToken cancellationToken)
    {
        var barcodes = new List<string>(take);

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT TOP (@take)
                LTRIM(RTRIM(bar_kodu)) AS Barcode
            FROM dbo.BARKOD_TANIMLARI WITH (NOLOCK)
            WHERE COALESCE(bar_iptal, 0) <> 1
              AND bar_kodu IS NOT NULL
              AND LTRIM(RTRIM(bar_kodu)) <> ''
              AND LTRIM(RTRIM(bar_kodu)) LIKE '%' + @suffix
            ORDER BY
                CASE WHEN LEN(LTRIM(RTRIM(bar_kodu))) = @suffixLength THEN 0 ELSE 1 END,
                LTRIM(RTRIM(bar_kodu));
            """;
        command.CommandType = CommandType.Text;
        command.CommandTimeout = 300;

        AddParameter(command, "@suffix", suffix);
        AddParameter(command, "@suffixLength", suffix.Length);
        AddParameter(command, "@take", take);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        while (await reader.ReadAsync(cancellationToken))
        {
            var barcode = ReadString(reader, "Barcode");
            if (!string.IsNullOrWhiteSpace(barcode))
            {
                barcodes.Add(barcode);
            }
        }

        return barcodes;
    }

    private static int NormalizeTake(int take) =>
        take <= 0 ? DefaultTake : Math.Min(take, MaxTake);

    private static string? NormalizeOrNull(string? value)
    {
        var normalized = value?.Trim();
        return string.IsNullOrWhiteSpace(normalized) ? null : normalized;
    }

    private static bool IsDigitsOnly(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.All(char.IsDigit);

    private static bool IsBlocked(int? code) =>
        code.GetValueOrDefault() != 0;

    private static bool StartsWithDls(string? value) =>
        NormalizeOrNull(value)?.StartsWith("DLS", StringComparison.OrdinalIgnoreCase) == true;

    private static string? BuildDelistReason(bool isPassive, bool isDls) =>
        (isPassive, isDls) switch
        {
            (true, true) => "Pasif; DLS",
            (true, false) => "Pasif",
            (false, true) => "DLS",
            _ => null
        };

    private static void AddParameter(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    private static int ReadInt(DbDataReader reader, string name) =>
        Convert.ToInt32(reader[name]);

    private static int? ReadNullableInt(DbDataReader reader, string name) =>
        reader[name] is DBNull ? null : Convert.ToInt32(reader[name]);

    private static double ReadDouble(DbDataReader reader, string name) =>
        reader[name] is DBNull ? 0d : Convert.ToDouble(reader[name]);

    private static bool ReadBool(DbDataReader reader, string name) =>
        reader[name] is not DBNull && Convert.ToBoolean(reader[name]);

    private static double NormalizeUnitMultiplier(double value, double fallback = 0d)
    {
        var normalized = Math.Abs(value);
        return normalized > 0d ? normalized : fallback;
    }

    private static string ReadString(DbDataReader reader, string name) =>
        reader[name] is DBNull ? string.Empty : Convert.ToString(reader[name]) ?? string.Empty;

    private sealed record PurchasePriceSnapshot(
        double NetPrice,
        double GrossPrice,
        string? SupplierCode);

    private sealed record DelistState(
        bool IsPassive,
        bool IsDls,
        string? Reason)
    {
        public static readonly DelistState Active = new(false, false, null);

        public bool IsDelisted => IsPassive || IsDls;
    }
}
