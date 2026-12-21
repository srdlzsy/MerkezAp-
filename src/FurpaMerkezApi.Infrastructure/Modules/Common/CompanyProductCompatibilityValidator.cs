using System.Data;
using FurpaMerkezApi.Application.Common.Errors;
using Microsoft.EntityFrameworkCore;

namespace FurpaMerkezApi.Infrastructure.Modules.Common;

internal static class CompanyProductCompatibilityValidator
{
    internal static async Task ValidateAsync(
        DbContext dbContext,
        int warehouseNo,
        string customerCode,
        IEnumerable<string> stockCodes,
        string operationName,
        CancellationToken cancellationToken,
        bool rejectUnavailableProducts = false,
        bool includePurchaseHistory = false,
        CompanyProductOperation operation = CompanyProductOperation.None)
    {
        var normalizedCustomerCode = customerCode.Trim();
        var normalizedStockCodes = stockCodes
            .Select(stockCode => stockCode?.Trim())
            .Where(stockCode => !string.IsNullOrWhiteSpace(stockCode))
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (normalizedCustomerCode.Length == 0 || normalizedStockCodes.Length == 0)
        {
            return;
        }

        var connection = dbContext.Database.GetDbConnection();
        var closeConnection = connection.State == ConnectionState.Closed;
        if (closeConnection)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            if (includePurchaseHistory)
            {
                await EnsureCustomerIsActiveAsync(
                    connection,
                    normalizedCustomerCode,
                    operationName,
                    cancellationToken);
            }

            using var command = connection.CreateCommand();
            var stockParameters = normalizedStockCodes
                .Select((_, index) => $"@stockCode{index}")
                .ToArray();
            var compatibilityPredicate = CompanyProductCompatibilitySql.BuildMatchPredicate(
                "stock",
                "@customerCode",
                "@warehouseNo",
                includePurchaseHistory,
                useNoLock: false);
            var operationBlockedPredicate = BuildOperationBlockedPredicate(operation);
            var unavailablePredicate = $"""
                (
                    (@rejectUnavailableProducts = 1 AND
                        (COALESCE(warehouseAvailability.sdp_Pasif_fl, stock.sto_pasif_fl, 0) = 1
                         OR LTRIM(ISNULL(stock.sto_isim, N'')) LIKE N'DLS%'))
                    OR {operationBlockedPredicate}
                )
                """;
            command.CommandText = $"""
                WITH RequestedStock AS
                (
                    SELECT StockCode
                    FROM (VALUES {string.Join(", ", stockParameters.Select(parameter => $"({parameter})"))}) AS requested(StockCode)
                )
                SELECT
                    requested.StockCode,
                    CONVERT(date, GETDATE()) AS ValidationDate,
                    CONVERT(bit, CASE
                        WHEN stock.sto_kod IS NOT NULL
                         AND {unavailablePredicate}
                        THEN 1
                        ELSE 0
                    END) AS IsUnavailable
                FROM RequestedStock AS requested
                LEFT JOIN dbo.STOKLAR AS stock
                    ON stock.sto_kod = requested.StockCode
                OUTER APPLY
                (
                    SELECT TOP (1)
                        detail.sdp_Pasif_fl,
                        detail.sdp_sipdursun,
                        detail.sdp_malkabuldursun
                    FROM dbo.STOK_DEPO_DETAYLARI AS detail
                    WHERE detail.sdp_depo_kod = stock.sto_kod
                      AND detail.sdp_depo_no = @warehouseNo
                ) AS warehouseAvailability
                WHERE stock.sto_kod IS NULL
                   OR {unavailablePredicate}
                   OR NOT {compatibilityPredicate};
                """;
            command.CommandType = CommandType.Text;
            command.CommandTimeout = 300;

            AddParameter(command, "@warehouseNo", warehouseNo, DbType.Int32);
            AddParameter(command, "@customerCode", normalizedCustomerCode, DbType.String);
            AddParameter(command, "@rejectUnavailableProducts", rejectUnavailableProducts, DbType.Boolean);
            for (var index = 0; index < normalizedStockCodes.Length; index++)
            {
                AddParameter(command, stockParameters[index], normalizedStockCodes[index], DbType.String);
            }

            var incompatibleStockCodes = new List<string>();
            var unavailableStockCodes = new List<string>();
            DateTime? validationDate = null;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var stockCode = reader.GetString(0).Trim();
                if (reader.GetBoolean(2))
                {
                    unavailableStockCodes.Add(stockCode);
                }
                else
                {
                    incompatibleStockCodes.Add(stockCode);
                }

                validationDate ??= reader.GetDateTime(1).Date;
            }

            if (unavailableStockCodes.Count > 0)
            {
                throw new CompanyProductAvailabilityException(
                    operationName,
                    warehouseNo,
                    unavailableStockCodes,
                    includesOperationBlocks: operation != CompanyProductOperation.None);
            }

            if (incompatibleStockCodes.Count > 0)
            {
                throw new CompanyProductCompatibilityException(
                    operationName,
                    warehouseNo,
                    normalizedCustomerCode,
                    validationDate ?? DateTime.Today,
                    incompatibleStockCodes);
            }
        }
        finally
        {
            if (closeConnection)
            {
                await connection.CloseAsync();
            }
        }
    }

    internal static string BuildOperationBlockedPredicate(CompanyProductOperation operation) => operation switch
    {
        CompanyProductOperation.Receiving =>
            "COALESCE(warehouseAvailability.sdp_malkabuldursun, stock.sto_malkabul_dursun, 0) <> 0",
        CompanyProductOperation.Order =>
            "COALESCE(warehouseAvailability.sdp_sipdursun, stock.sto_siparis_dursun, 0) <> 0",
        _ => "1 = 0"
    };

    private static async Task EnsureCustomerIsActiveAsync(
        System.Data.Common.DbConnection connection,
        string customerCode,
        string operationName,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT TOP (1)
                ISNULL(customer.cari_iptal, 0) AS IsCancelled,
                ISNULL(customer.cari_cari_kilitli_flg, 0) AS IsLocked,
                ISNULL(customer.cari_firma_acik_kapal, 0) AS IsClosed
            FROM dbo.CARI_HESAPLAR AS customer
            WHERE customer.cari_kod = @customerCode;
            """;
        command.CommandType = CommandType.Text;
        command.CommandTimeout = 300;
        AddParameter(command, "@customerCode", customerCode, DbType.String);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new ArgumentException(
                $"{operationName.Trim()} durduruldu. Cari {customerCode} Mikro'da bulunamadi.");
        }

        if (reader.GetBoolean(0) || reader.GetBoolean(1) || reader.GetBoolean(2))
        {
            throw new ArgumentException(
                $"{operationName.Trim()} durduruldu. Cari {customerCode} iptal, kilitli veya kapali durumda.");
        }
    }

    private static void AddParameter(
        IDbCommand command,
        string name,
        object value,
        DbType dbType)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = dbType;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}

internal enum CompanyProductOperation { None, Receiving, Order }
