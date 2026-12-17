using System.Data;
using System.Data.Common;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.SearchProducts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FurpaMerkezApi.Infrastructure.Modules.Common;

internal static class CompanyReceivingWarehouseRouteRules
{
    internal const string RejectedDecisionCode = "COMPANY_RECEIVING_SOURCE_WAREHOUSE_REQUIRED";
    internal const string ZeroAcceptanceDecisionCode = "COMPANY_RECEIVING_ZERO_ACCEPTANCE_REQUIRED";

    internal static bool IsCompanyReceivingContext(string? operationType, string? screenCode = null) =>
        IsCompanyReceivingCode(operationType) || IsCompanyReceivingCode(screenCode);

    internal static CompanyReceivingWarehouseRouteDecision Evaluate(
        int receivingWarehouseNo,
        CompanyReceivingWarehouseRouteSnapshot route,
        IReadOnlyCollection<string>? branchAllowedModelCodes)
    {
        var allowedBranchModels = (branchAllowedModelCodes ?? Array.Empty<string>())
            .Select(NormalizeOrNull)
            .Where(item => item is not null)
            .Cast<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var modelCode = NormalizeOrNull(route.ModelCode) ?? string.Empty;

        if (route.ReceivingWarehouseIsSource &&
            (route.SourceWarehouses.Count == 0 ||
             route.SourceWarehouses.Any(item => item.WarehouseNo == receivingWarehouseNo)))
        {
            return new CompanyReceivingWarehouseRouteDecision(true, null, null);
        }

        if (!route.ReceivingWarehouseIsSource && allowedBranchModels.Contains(modelCode))
        {
            return new CompanyReceivingWarehouseRouteDecision(true, null, null);
        }

        var sourceLabel = route.SourceWarehouses.Count > 0
            ? string.Join(", ", route.SourceWarehouses.Select(FormatWarehouse))
            : "merkez/depo kabul akisi";
        var allowedModelLabel = allowedBranchModels.Count > 0
            ? string.Join(", ", allowedBranchModels.OrderBy(item => item))
            : "izinli model tanimli degil";
        var reason = route.ReceivingWarehouseIsSource
            ? $"{route.StockCode} - {route.StockName} Model {route.ModelCode} kapsaminda {sourceLabel} urunudur. " +
              $"Depo {receivingWarehouseNo} icin firma mal kabul yapilamaz; dogru kaynak depoya kabul edin."
            : $"{route.StockCode} - {route.StockName} Model {route.ModelCode} urunu Depo {receivingWarehouseNo} subesinde firma mal kabul edilemez. " +
              $"Subelerde yalniz {allowedModelLabel} model urunler kabul edilebilir; " +
              $"urunu {sourceLabel} uzerinden kabul edip subeye depo sevkiyle gonderin.";
        return new CompanyReceivingWarehouseRouteDecision(
            false,
            RejectedDecisionCode,
            reason);
    }

    internal static async Task<IReadOnlyDictionary<string, CompanyReceivingWarehouseRouteSnapshot>> ReadAsync(
        DbConnection connection,
        IReadOnlyCollection<string> stockCodes,
        int receivingWarehouseNo,
        CancellationToken cancellationToken)
    {
        var normalizedStockCodes = stockCodes
            .Select(NormalizeOrNull)
            .Where(item => item is not null)
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (normalizedStockCodes.Length == 0)
        {
            return new Dictionary<string, CompanyReceivingWarehouseRouteSnapshot>(StringComparer.OrdinalIgnoreCase);
        }

        var closeConnection = connection.State == ConnectionState.Closed;
        if (closeConnection)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            using var command = connection.CreateCommand();
            var parameters = normalizedStockCodes
                .Select((stockCode, index) =>
                {
                    var name = $"@routeStockCode{index}";
                    AddParameter(command, name, stockCode, DbType.String);
                    return name;
                })
                .ToArray();
            command.CommandText = $"""
                WITH RequestedStock AS
                (
                    SELECT StockCode
                    FROM (VALUES {string.Join(", ", parameters.Select(item => $"({item})"))}) AS requested(StockCode)
                )
                SELECT
                    LTRIM(RTRIM(requested.StockCode)) AS StockCode,
                    LTRIM(RTRIM(ISNULL(stock.sto_isim, N''))) AS StockName,
                    LTRIM(RTRIM(ISNULL(stock.sto_model_kodu, N''))) AS ModelCode,
                    CONVERT(bit, CASE WHEN EXISTS
                    (
                        SELECT 1
                        FROM dbo.DEPOLAR AS receivingWarehouse
                        CROSS APPLY STRING_SPLIT(
                            REPLACE(REPLACE(ISNULL(receivingWarehouse.dep_barkod_yazici_yolu, N''), N';', N','), N'|', N','),
                            N',') AS receivingModel
                        WHERE receivingWarehouse.dep_no = @receivingWarehouseNo
                          AND ISNULL(receivingWarehouse.dep_iptal, 0) = 0
                          AND LTRIM(RTRIM(receivingModel.value)) <> N''
                    ) THEN 1 ELSE 0 END) AS ReceivingWarehouseIsSource,
                    sourceWarehouse.dep_no AS SourceWarehouseNo,
                    LTRIM(RTRIM(ISNULL(sourceWarehouse.dep_adi, N''))) AS SourceWarehouseName
                FROM RequestedStock AS requested
                LEFT JOIN dbo.STOKLAR AS stock
                    ON stock.sto_kod = requested.StockCode
                OUTER APPLY
                (
                    SELECT warehouse.dep_no, warehouse.dep_adi
                    FROM dbo.DEPOLAR AS warehouse
                    CROSS APPLY STRING_SPLIT(
                        REPLACE(REPLACE(ISNULL(warehouse.dep_barkod_yazici_yolu, N''), N';', N','), N'|', N','),
                        N',') AS sourceModel
                    WHERE ISNULL(warehouse.dep_iptal, 0) = 0
                      AND LTRIM(RTRIM(sourceModel.value)) <> N''
                      AND LTRIM(RTRIM(sourceModel.value)) = LTRIM(RTRIM(ISNULL(stock.sto_model_kodu, N'')))
                ) AS sourceWarehouse
                ORDER BY requested.StockCode, sourceWarehouse.dep_no;
                """;
            command.CommandType = CommandType.Text;
            command.CommandTimeout = 300;
            AddParameter(command, "@receivingWarehouseNo", receivingWarehouseNo, DbType.Int32);

            var accumulators = new Dictionary<string, RouteAccumulator>(StringComparer.OrdinalIgnoreCase);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var stockCode = ReadString(reader, "StockCode");
                if (stockCode.Length == 0)
                {
                    continue;
                }

                if (!accumulators.TryGetValue(stockCode, out var accumulator))
                {
                    accumulator = new RouteAccumulator(
                        stockCode,
                        ReadString(reader, "StockName"),
                        ReadString(reader, "ModelCode"),
                        reader["ReceivingWarehouseIsSource"] is not DBNull &&
                        Convert.ToBoolean(reader["ReceivingWarehouseIsSource"]));
                    accumulators[stockCode] = accumulator;
                }

                if (reader["SourceWarehouseNo"] is not DBNull)
                {
                    accumulator.AddWarehouse(new ProductSourceWarehouseDto(
                        Convert.ToInt32(reader["SourceWarehouseNo"]),
                        ReadString(reader, "SourceWarehouseName")));
                }
            }

            return accumulators.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.ToSnapshot(),
                StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            if (closeConnection)
            {
                await connection.CloseAsync();
            }
        }
    }

    internal static async Task ValidateAsync(
        DbContext dbContext,
        int receivingWarehouseNo,
        IReadOnlyCollection<CompanyReceivingWarehouseRouteLine> lines,
        string? validationMode,
        IReadOnlyCollection<string> branchAllowedModelCodes,
        bool allowRoutedProductsWithZeroAcceptance,
        bool autoCreateReturnForPartialAcceptance,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (CompanyReceivingModelWarehouseValidationModes.IsDisabled(validationMode))
        {
            return;
        }

        var routes = await ReadAsync(
            dbContext.Database.GetDbConnection(),
            lines.Select(line => line.StockCode).ToArray(),
            receivingWarehouseNo,
            cancellationToken);
        var acceptedQuantityByStockCode = lines
            .GroupBy(line => line.StockCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.Sum(line => line.AcceptedQuantity),
                StringComparer.OrdinalIgnoreCase);
        var violations = routes.Values
            .Select(route =>
            {
                var decision = Evaluate(receivingWarehouseNo, route, branchAllowedModelCodes);
                var acceptedQuantity = acceptedQuantityByStockCode.GetValueOrDefault(route.StockCode);
                var zeroAcceptanceReturnAllowed = CanUseZeroAcceptanceReturn(
                    acceptedQuantity,
                    allowRoutedProductsWithZeroAcceptance,
                    autoCreateReturnForPartialAcceptance);
                return (Route: route, Decision: decision, ZeroAcceptanceReturnAllowed: zeroAcceptanceReturnAllowed);
            })
            .Where(item => !item.Decision.IsAllowed && !item.ZeroAcceptanceReturnAllowed)
            .Select(item => new CompanyReceivingWarehouseRouteViolation(
                item.Route.StockCode,
                item.Route.StockName,
                item.Route.ModelCode,
                item.Route.SourceWarehouses.Count > 0
                    ? string.Join(", ", item.Route.SourceWarehouses.Select(FormatWarehouse))
                    : "merkez/depo kabul akisi"))
            .ToArray();

        if (violations.Length == 0)
        {
            return;
        }

        if (!CompanyReceivingModelWarehouseValidationModes.IsEnforced(validationMode))
        {
            logger.LogWarning(
                "Company receiving model warehouse route mismatch allowed in Warn mode. WarehouseNo={WarehouseNo}, StockCodes={StockCodes}",
                receivingWarehouseNo,
                string.Join(",", violations.Select(item => item.StockCode)));
            return;
        }

        throw new CompanyReceivingWarehouseRouteException(receivingWarehouseNo, violations);
    }

    internal static bool CanUseZeroAcceptanceReturn(
        double acceptedQuantity,
        bool allowRoutedProductsWithZeroAcceptance,
        bool autoCreateReturnForPartialAcceptance) =>
        allowRoutedProductsWithZeroAcceptance &&
        autoCreateReturnForPartialAcceptance &&
        Math.Abs(acceptedQuantity) <= CompanyReceivingWarehouseRouteLine.QuantityTolerance;

    internal static string BuildZeroAcceptanceReason(CompanyReceivingWarehouseRouteDecision decision) =>
        $"Depo urunu yalniz tam iade kaydi icin eklenebilir. {decision.Reason} " +
        "Irsaliyede gelen miktari girin; fiili kabulu 0 birakin. " +
        "Sistem tam miktar icin firma iadesi olusturur ve iade e-irsaliyesi manuel gonderilir.";

    private static bool IsCompanyReceivingCode(string? value) =>
        NormalizeOrNull(value)?.ToLowerInvariant() is
            "firma-mal-kabul" or "firma-mal-kabulleri" or "company-receiving" or "company-receivings";

    private static string FormatWarehouse(ProductSourceWarehouseDto warehouse) =>
        string.IsNullOrWhiteSpace(warehouse.WarehouseName)
            ? $"Depo {warehouse.WarehouseNo}"
            : $"Depo {warehouse.WarehouseNo} {warehouse.WarehouseName.Trim()}";

    private static string? NormalizeOrNull(string? value)
    {
        var normalized = value?.Trim();
        return string.IsNullOrWhiteSpace(normalized) ? null : normalized;
    }

    private static string ReadString(DbDataReader reader, string name) =>
        reader[name] is DBNull ? string.Empty : Convert.ToString(reader[name])?.Trim() ?? string.Empty;

    private static void AddParameter(DbCommand command, string name, object value, DbType dbType)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = dbType;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private sealed class RouteAccumulator(
        string stockCode,
        string stockName,
        string modelCode,
        bool receivingWarehouseIsSource)
    {
        private readonly Dictionary<int, ProductSourceWarehouseDto> sourceWarehouses = new();

        public void AddWarehouse(ProductSourceWarehouseDto warehouse) =>
            sourceWarehouses.TryAdd(warehouse.WarehouseNo, warehouse);

        public CompanyReceivingWarehouseRouteSnapshot ToSnapshot() => new(
            stockCode,
            stockName,
            modelCode,
            receivingWarehouseIsSource,
            sourceWarehouses.Values.OrderBy(item => item.WarehouseNo).ToArray());
    }
}

internal sealed record CompanyReceivingWarehouseRouteSnapshot(
    string StockCode,
    string StockName,
    string ModelCode,
    bool ReceivingWarehouseIsSource,
    IReadOnlyCollection<ProductSourceWarehouseDto> SourceWarehouses);

internal sealed record CompanyReceivingWarehouseRouteDecision(
    bool IsAllowed,
    string? Code,
    string? Reason);

internal sealed record CompanyReceivingWarehouseRouteLine(string StockCode, double AcceptedQuantity)
{
    internal const double QuantityTolerance = 0.000001d;
}
