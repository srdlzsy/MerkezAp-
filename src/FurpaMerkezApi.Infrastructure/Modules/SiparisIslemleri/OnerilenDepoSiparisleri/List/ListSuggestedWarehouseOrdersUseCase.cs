using System.Data;
using System.Data.Common;
using System.Diagnostics;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.Common;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.OnerilenDepoSiparisleri.List;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.OnerilenDepoSiparisleri.List;

public sealed class ListSuggestedWarehouseOrdersUseCase(
    MikroDbContext mikroDbContext,
    IOptionsMonitor<SuggestedWarehouseOrderOptions> options,
    ILogger<ListSuggestedWarehouseOrdersUseCase> logger)
    : IListSuggestedWarehouseOrdersUseCase
{
    public async Task<IReadOnlyCollection<SuggestedWarehouseOrderListItemDto>> ExecuteAsync(
        SuggestedWarehouseOrderListRequest request,
        CancellationToken cancellationToken) =>
        (await ExecuteAnalysisAsync(request, cancellationToken)).Items;

    public async Task<SuggestedWarehouseOrderAnalysisDto> ExecuteAnalysisAsync(
        SuggestedWarehouseOrderListRequest request,
        CancellationToken cancellationToken)
    {
        Validate(request);
        var deductOpenIncomingOrders = ShouldDeductOpenIncomingOrders(request.SourceWarehouseNo);

        const string sql = """
            DROP TABLE IF EXISTS #Consumption;
            DROP TABLE IF EXISTS #StockBase;

            DECLARE @SourceModelCodes nvarchar(100);

            SELECT @SourceModelCodes = dep_barkod_yazici_yolu
            FROM dbo.DEPOLAR WITH (NOLOCK)
            WHERE dep_no = @sourceWarehouseNo;

            SET @SourceModelCodes = REPLACE(REPLACE(ISNULL(@SourceModelCodes, N''), N';', N','), N'|', N',');

            IF NULLIF(LTRIM(RTRIM(@SourceModelCodes)), N'') IS NULL
            BEGIN
                THROW 50001, 'Secilen kaynak depo icin model kodlari tanimli degil.', 1;
            END;

            SELECT DISTINCT
                stock.sto_kod,
                stock.sto_isim,
                stock.sto_model_kodu,
                stock.sto_birim2_katsayi,
                stock.sto_min_stok_belirleme_gun,
                stock.sto_sip_stok_belirleme_gun,
                stock.sto_max_stok_belirleme_gun
            INTO #StockBase
            FROM dbo.STOKLAR AS stock WITH (NOLOCK)
            INNER JOIN STRING_SPLIT(@SourceModelCodes, N',') AS model
                ON LTRIM(RTRIM(model.value)) = stock.sto_model_kodu
            WHERE LTRIM(RTRIM(model.value)) <> ''
              AND ISNULL(stock.sto_iptal, 0) = 0
              AND ISNULL(stock.sto_siparis_dursun, 0) = 0
              AND stock.sto_isim NOT LIKE 'DLS%'
              AND stock.sto_isim NOT LIKE 'SRF%'
              AND stock.sto_kod NOT IN ('011141','013199','000154','000754','000051','089020','000219')
              AND EXISTS (
                  SELECT 1
                  FROM dbo.STOK_DEPO_DETAYLARI AS targetDetail WITH (NOLOCK)
                  WHERE targetDetail.sdp_depo_no = @targetWarehouseNo
                    AND targetDetail.sdp_depo_kod = stock.sto_kod
                    AND ISNULL(targetDetail.sdp_sipdursun, 0) = 0
              )
              AND EXISTS (
                  SELECT 1
                  FROM dbo.STOK_DEPO_DETAYLARI AS sourceDetail WITH (NOLOCK)
                  WHERE sourceDetail.sdp_depo_no = @sourceWarehouseNo
                    AND sourceDetail.sdp_depo_kod = stock.sto_kod
                    AND ISNULL(sourceDetail.sdp_sipdursun, 0) = 0
              );

            CREATE UNIQUE CLUSTERED INDEX IX_StockBase_StockCode ON #StockBase (sto_kod);

            SELECT
                movement.sth_stok_kod AS StockCode,
                SUM(ISNULL(movement.sth_miktar, 0)) AS SalesQuantity
            INTO #Consumption
            FROM dbo.STOK_HAREKETLERI AS movement WITH (NOLOCK)
            INNER JOIN #StockBase AS stock
                ON stock.sto_kod = movement.sth_stok_kod
            WHERE movement.sth_tarih >= DATEADD(DAY, -@lookbackDays, CONVERT(date, GETDATE()))
              AND movement.sth_tarih < DATEADD(DAY, 1, CONVERT(date, GETDATE()))
              AND movement.sth_cikis_depo_no = @targetWarehouseNo
              AND ISNULL(movement.sth_iptal, 0) = 0
              AND movement.sth_tip = 1
              AND movement.sth_cins = 1
              AND movement.sth_normal_iade = 0
              AND movement.sth_evraktip IN (4, 1)
            GROUP BY movement.sth_stok_kod;

            CREATE UNIQUE CLUSTERED INDEX IX_Consumption_StockCode ON #Consumption (StockCode);

            ;WITH OpenIncoming AS (
                SELECT
                    warehouseOrder.ssip_stok_kod AS StockCode,
                    SUM(ISNULL(warehouseOrder.ssip_miktar, 0) - ISNULL(warehouseOrder.ssip_teslim_miktar, 0)) AS OpenOrderQuantity
                FROM dbo.DEPOLAR_ARASI_SIPARISLER AS warehouseOrder WITH (NOLOCK)
                INNER JOIN #Consumption AS consumption
                    ON consumption.StockCode = warehouseOrder.ssip_stok_kod
                WHERE @deductOpenIncomingOrders = 1
                  AND warehouseOrder.ssip_girdepo = @targetWarehouseNo
                  AND warehouseOrder.ssip_cikdepo = @sourceWarehouseNo
                  AND ISNULL(warehouseOrder.ssip_iptal, 0) = 0
                  AND ISNULL(warehouseOrder.ssip_kapat_fl, 0) = 0
                  AND ISNULL(warehouseOrder.ssip_miktar, 0) > ISNULL(warehouseOrder.ssip_teslim_miktar, 0)
                GROUP BY warehouseOrder.ssip_stok_kod
            ),
            SummaryStockBalance AS (
                SELECT
                    summary.sho_StokKodu AS StockCode,
                    SUM(CASE
                        WHEN summary.sho_Depo = @targetWarehouseNo
                            THEN ISNULL(summary.sho_GirisNormal, 0)
                               + ISNULL(summary.sho_GirisIade, 0)
                               - ISNULL(summary.sho_CikisNormal, 0)
                               - ISNULL(summary.sho_CikisIade, 0)
                        ELSE 0
                    END) AS TargetOnHand,
                    SUM(CASE
                        WHEN summary.sho_Depo = @sourceWarehouseNo
                            THEN ISNULL(summary.sho_GirisNormal, 0)
                               + ISNULL(summary.sho_GirisIade, 0)
                               - ISNULL(summary.sho_CikisNormal, 0)
                               - ISNULL(summary.sho_CikisIade, 0)
                        ELSE 0
                    END) AS SourceOnHand
                FROM dbo.STOK_HAREKETLERI_OZET AS summary WITH (NOLOCK)
                INNER JOIN #Consumption AS consumption
                    ON consumption.StockCode = summary.sho_StokKodu
                WHERE summary.sho_Depo IN (@targetWarehouseNo, @sourceWarehouseNo)
                  AND summary.sho_HareketCins NOT IN (9, 15)
                GROUP BY summary.sho_StokKodu
            ),
            FutureStockBalance AS (
                SELECT
                    movement.sth_stok_kod AS StockCode,
                    SUM(CASE
                        WHEN movement.sth_tip = 0 AND movement.sth_giris_depo_no = @targetWarehouseNo
                            THEN ISNULL(movement.sth_miktar, 0)
                        WHEN movement.sth_tip = 1 AND movement.sth_cikis_depo_no = @targetWarehouseNo
                            THEN -1 * ISNULL(movement.sth_miktar, 0)
                        WHEN movement.sth_tip = 2 AND movement.sth_giris_depo_no = @targetWarehouseNo
                            THEN ISNULL(movement.sth_miktar, 0)
                        WHEN movement.sth_tip = 2 AND movement.sth_cikis_depo_no = @targetWarehouseNo
                            THEN -1 * ISNULL(movement.sth_miktar, 0)
                        ELSE 0
                    END) AS TargetOnHand,
                    SUM(CASE
                        WHEN movement.sth_tip = 0 AND movement.sth_giris_depo_no = @sourceWarehouseNo
                            THEN ISNULL(movement.sth_miktar, 0)
                        WHEN movement.sth_tip = 1 AND movement.sth_cikis_depo_no = @sourceWarehouseNo
                            THEN -1 * ISNULL(movement.sth_miktar, 0)
                        WHEN movement.sth_tip = 2 AND movement.sth_giris_depo_no = @sourceWarehouseNo
                            THEN ISNULL(movement.sth_miktar, 0)
                        WHEN movement.sth_tip = 2 AND movement.sth_cikis_depo_no = @sourceWarehouseNo
                            THEN -1 * ISNULL(movement.sth_miktar, 0)
                        ELSE 0
                    END) AS SourceOnHand
                FROM dbo.STOK_HAREKETLERI AS movement WITH (NOLOCK)
                INNER JOIN #Consumption AS consumption
                    ON consumption.StockCode = movement.sth_stok_kod
                WHERE movement.sth_tarih > GETDATE()
                  AND ISNULL(movement.sth_iptal, 0) = 0
                  AND movement.sth_cins NOT IN (9, 15)
                  AND (
                      movement.sth_giris_depo_no IN (@targetWarehouseNo, @sourceWarehouseNo)
                      OR movement.sth_cikis_depo_no IN (@targetWarehouseNo, @sourceWarehouseNo)
                  )
                GROUP BY movement.sth_stok_kod
            ),
            StockBalance AS (
                SELECT
                    summary.StockCode,
                    ROUND(summary.TargetOnHand - ISNULL(future.TargetOnHand, 0), 8) AS TargetOnHand,
                    ROUND(summary.SourceOnHand - ISNULL(future.SourceOnHand, 0), 8) AS SourceOnHand
                FROM SummaryStockBalance AS summary
                LEFT JOIN FutureStockBalance AS future
                    ON future.StockCode = summary.StockCode
            ),
            Calculated AS (
                SELECT
                    stock.sto_kod,
                    stock.sto_isim,
                    stock.sto_model_kodu,
                    barcode.bar_kodu,
                    ISNULL(stockBalance.TargetOnHand, 0) AS TargetOnHand,
                    ISNULL(stockBalance.SourceOnHand, 0) AS SourceOnHand,
                    ISNULL(consumption.SalesQuantity, 0) AS SalesQuantity,
                    ISNULL(openIncoming.OpenOrderQuantity, 0) AS OpenOrderQuantity,
                    stock.sto_birim2_katsayi,
                    stock.sto_min_stok_belirleme_gun,
                    ISNULL(NULLIF(stock.sto_sip_stok_belirleme_gun, 0), @fallbackRecommendedDay) AS RecommendedDay,
                    stock.sto_max_stok_belirleme_gun
                FROM #StockBase AS stock
                INNER JOIN #Consumption AS consumption
                    ON consumption.StockCode = stock.sto_kod
                LEFT JOIN OpenIncoming AS openIncoming
                    ON openIncoming.StockCode = stock.sto_kod
                LEFT JOIN StockBalance AS stockBalance
                    ON stockBalance.StockCode = stock.sto_kod
                OUTER APPLY (
                    SELECT TOP 1 barcode.bar_kodu
                    FROM dbo.BARKOD_TANIMLARI AS barcode WITH (NOLOCK)
                    WHERE barcode.bar_stokkodu = stock.sto_kod
                      AND barcode.bar_birimpntr = 1
                    ORDER BY ISNULL(barcode.bar_master, 0) DESC, barcode.bar_create_date DESC
                ) AS barcode
            )
            SELECT
                calc.sto_kod AS StockCode,
                calc.sto_isim AS StockName,
                calc.sto_model_kodu AS ModelCode,
                ISNULL(calc.bar_kodu, '') AS Barcode,
                calc.TargetOnHand,
                calc.SourceOnHand,
                calc.SalesQuantity,
                calc.OpenOrderQuantity AS OpenIncomingOrderQuantity,
                calc.sto_birim2_katsayi AS PackageFactor,
                calc.sto_min_stok_belirleme_gun AS MinDay,
                calc.RecommendedDay,
                calc.sto_max_stok_belirleme_gun AS MaxDay,
                recommended.RecommendedStockQuantity,
                threshold.RecommendedNeedQuantity AS NeedQuantity,
                recommended.SuggestedOrderQuantity,
                CASE
                    WHEN ISNULL(calc.bar_kodu, '') = '' THEN 'BARCODE_MISSING'
                    WHEN threshold.RecommendedNeedQuantity <= 0
                         AND calc.OpenOrderQuantity > 0
                         AND calc.TargetOnHand < targetQuantity.RecommendedStockQuantity
                        THEN 'OPEN_ORDER_COVERS_NEED'
                    WHEN threshold.RecommendedNeedQuantity <= 0 THEN 'TARGET_STOCK_SUFFICIENT'
                    WHEN threshold.MaximumAllowedQuantity IS NOT NULL AND threshold.MaximumAllowedQuantity <= 0
                        THEN 'MAXIMUM_STOCK_REACHED'
                    WHEN calc.SourceOnHand <= 0 THEN 'SOURCE_STOCK_UNAVAILABLE'
                    WHEN recommended.SuggestedOrderQuantity <= 0 THEN 'PACKAGE_OR_LIMIT'
                    ELSE ''
                END AS ExclusionReason
            FROM Calculated AS calc
            CROSS APPLY (
                SELECT
                    CEILING((calc.SalesQuantity / NULLIF(@lookbackDays, 0)) *
                        ISNULL(NULLIF(calc.sto_min_stok_belirleme_gun, 0), calc.RecommendedDay)) AS MinimumStockQuantity,
                    CEILING((calc.SalesQuantity / NULLIF(@lookbackDays, 0)) * calc.RecommendedDay) AS RecommendedStockQuantity,
                    CASE
                        WHEN ISNULL(calc.sto_max_stok_belirleme_gun, 0) > 0
                            THEN CEILING((calc.SalesQuantity / NULLIF(@lookbackDays, 0)) * calc.sto_max_stok_belirleme_gun)
                        ELSE NULL
                    END AS MaximumStockQuantity,
                    CASE
                        WHEN ABS(ISNULL(calc.sto_birim2_katsayi, 0)) > 1 THEN ABS(calc.sto_birim2_katsayi)
                        ELSE 0
                    END AS PackageQuantity
            ) AS targetQuantity
            CROSS APPLY (
                SELECT
                    targetQuantity.RecommendedStockQuantity - calc.TargetOnHand - calc.OpenOrderQuantity AS RecommendedNeedQuantity,
                    CASE
                        WHEN targetQuantity.MaximumStockQuantity IS NULL THEN NULL
                        ELSE targetQuantity.MaximumStockQuantity - calc.TargetOnHand - calc.OpenOrderQuantity
                    END AS MaximumAllowedQuantity
            ) AS threshold
            CROSS APPLY (
                SELECT
                    CASE
                        WHEN threshold.RecommendedNeedQuantity <= 0 THEN 0
                        WHEN targetQuantity.PackageQuantity > 0
                            THEN CASE
                                WHEN calc.TargetOnHand <= 0 THEN targetQuantity.PackageQuantity
                                ELSE CASE
                                    WHEN ROUND(threshold.RecommendedNeedQuantity / targetQuantity.PackageQuantity, 0) < 1 THEN targetQuantity.PackageQuantity
                                    ELSE ROUND(threshold.RecommendedNeedQuantity / targetQuantity.PackageQuantity, 0) * targetQuantity.PackageQuantity
                                END
                            END
                        WHEN calc.TargetOnHand <= 0 THEN 1
                        WHEN ROUND(threshold.RecommendedNeedQuantity, 0) < 1 THEN 1
                        ELSE ROUND(threshold.RecommendedNeedQuantity, 0)
                    END AS RoundedOrderQuantity
            ) AS roundedOrder
            CROSS APPLY (
                SELECT
                    CASE
                        WHEN roundedOrder.RoundedOrderQuantity <= 0 THEN 0
                        WHEN threshold.MaximumAllowedQuantity IS NOT NULL AND threshold.MaximumAllowedQuantity <= 0 THEN 0
                        WHEN threshold.MaximumAllowedQuantity IS NOT NULL AND roundedOrder.RoundedOrderQuantity > threshold.MaximumAllowedQuantity
                            THEN
                                CASE
                                    WHEN targetQuantity.PackageQuantity > 0
                                        THEN FLOOR(threshold.MaximumAllowedQuantity / targetQuantity.PackageQuantity) * targetQuantity.PackageQuantity
                                    ELSE threshold.MaximumAllowedQuantity
                                END
                        ELSE roundedOrder.RoundedOrderQuantity
                    END AS MaxLimitedOrderQuantity
            ) AS maxLimited
            CROSS APPLY (
                SELECT
                    CASE
                        WHEN maxLimited.MaxLimitedOrderQuantity <= 0 THEN 0
                        WHEN calc.SourceOnHand <= 0 THEN 0
                        WHEN maxLimited.MaxLimitedOrderQuantity > calc.SourceOnHand
                            THEN
                                CASE
                                    WHEN targetQuantity.PackageQuantity > 0
                                        THEN FLOOR(calc.SourceOnHand / targetQuantity.PackageQuantity) * targetQuantity.PackageQuantity
                                    ELSE calc.SourceOnHand
                                END
                        ELSE maxLimited.MaxLimitedOrderQuantity
                    END AS SuggestedOrderQuantity,
                    targetQuantity.RecommendedStockQuantity
            ) AS recommended
            ORDER BY ExclusionReason, SuggestedOrderQuantity DESC, calc.sto_isim
            OPTION (RECOMPILE);
            """;

        var queryStopwatch = Stopwatch.StartNew();
        var candidates = await ExecuteReaderAsync(
            sql,
            command =>
            {
                AddParameter(command, "@targetWarehouseNo", request.TargetWarehouseNo, DbType.Int32);
                AddParameter(command, "@sourceWarehouseNo", request.SourceWarehouseNo, DbType.Int32);
                AddParameter(command, "@lookbackDays", request.LookbackDays, DbType.Int32);
                AddParameter(command, "@fallbackRecommendedDay", request.FallbackRecommendedDay, DbType.Int32);
                AddParameter(command, "@deductOpenIncomingOrders", deductOpenIncomingOrders, DbType.Boolean);
            },
            ReadCandidate,
            cancellationToken);

        var queryElapsedMs = queryStopwatch.ElapsedMilliseconds;
        if (queryElapsedMs >= 5_000)
        {
            logger.LogWarning(
                "Suggested warehouse order analysis query completed in {ElapsedMs} ms. TargetWarehouseNo={TargetWarehouseNo}, SourceWarehouseNo={SourceWarehouseNo}, LookbackDays={LookbackDays}, CandidateCount={CandidateCount}",
                queryElapsedMs,
                request.TargetWarehouseNo,
                request.SourceWarehouseNo,
                request.LookbackDays,
                candidates.Count);
        }
        else if (queryElapsedMs >= 1_000)
        {
            logger.LogInformation(
                "Suggested warehouse order analysis query completed in {ElapsedMs} ms. TargetWarehouseNo={TargetWarehouseNo}, SourceWarehouseNo={SourceWarehouseNo}, LookbackDays={LookbackDays}, CandidateCount={CandidateCount}",
                queryElapsedMs,
                request.TargetWarehouseNo,
                request.SourceWarehouseNo,
                request.LookbackDays,
                candidates.Count);
        }

        var items = candidates
            .Where(candidate => string.IsNullOrEmpty(candidate.ExclusionReason))
            .Select(candidate => candidate.Item)
            .ToArray();
        var exclusions = candidates
            .Where(candidate => !string.IsNullOrEmpty(candidate.ExclusionReason))
            .GroupBy(candidate => candidate.ExclusionReason, StringComparer.Ordinal)
            .Select(group => new SuggestedWarehouseOrderExclusionSummaryDto(
                group.Key,
                ResolveExclusionLabel(group.Key),
                group.Count()))
            .OrderByDescending(item => item.Count)
            .ThenBy(item => item.Label, StringComparer.Ordinal)
            .ToArray();

        return new SuggestedWarehouseOrderAnalysisDto(candidates.Count, items.Length, items, exclusions);
    }

    private bool ShouldDeductOpenIncomingOrders(int sourceWarehouseNo)
    {
        var deductionOptions = options.CurrentValue.OpenIncomingOrderDeduction;

        return deductionOptions.Enabled &&
               deductionOptions.TrustedSourceWarehouseNos.Contains(sourceWarehouseNo);
    }

    private async Task<IReadOnlyCollection<T>> ExecuteReaderAsync<T>(
        string sql,
        Action<DbCommand> configure,
        Func<DbDataReader, T> map,
        CancellationToken cancellationToken)
    {
        var items = new List<T>();
        var connection = mikroDbContext.Database.GetDbConnection();
        var closeConnection = connection.State == ConnectionState.Closed;

        if (closeConnection)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandType = CommandType.Text;
            command.CommandTimeout = 300;
            configure(command);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);

            while (await reader.ReadAsync(cancellationToken))
            {
                items.Add(map(reader));
            }
        }
        catch (SqlException exception) when (IsBusinessRuleSqlException(exception))
        {
            throw new ArgumentException(exception.Message, exception);
        }
        finally
        {
            if (closeConnection)
            {
                await connection.CloseAsync();
            }
        }

        return items;
    }

    private static SuggestedWarehouseOrderCandidate ReadCandidate(DbDataReader reader) =>
        new(
            new SuggestedWarehouseOrderListItemDto(
            ReadString(reader, "StockCode"),
            ReadString(reader, "StockName"),
            ReadString(reader, "ModelCode"),
            ReadString(reader, "Barcode"),
            ReadDouble(reader, "TargetOnHand"),
            ReadDouble(reader, "SourceOnHand"),
            ReadDouble(reader, "SalesQuantity"),
            ReadDouble(reader, "OpenIncomingOrderQuantity"),
            NormalizeUnitMultiplier(ReadDouble(reader, "PackageFactor")),
            ReadDouble(reader, "MinDay"),
            ReadDouble(reader, "RecommendedDay"),
            ReadDouble(reader, "MaxDay"),
            ReadDouble(reader, "RecommendedStockQuantity"),
            ReadDouble(reader, "NeedQuantity"),
            ReadDouble(reader, "SuggestedOrderQuantity")),
            ReadString(reader, "ExclusionReason"));

    private static string ResolveExclusionLabel(string code) => code switch
    {
        "BARCODE_MISSING" => "Ana barkod tanimsiz",
        "OPEN_ORDER_COVERS_NEED" => "Acik siparis ihtiyaci karsiliyor",
        "TARGET_STOCK_SUFFICIENT" => "Hedef depo stogu yeterli",
        "MAXIMUM_STOCK_REACHED" => "Azami stok sinirina ulasilmis",
        "SOURCE_STOCK_UNAVAILABLE" => "Kaynak depoda stok yok",
        "PACKAGE_OR_LIMIT" => "Koli veya stok siniri nedeniyle miktar yok",
        _ => "Diger"
    };

    private static void Validate(SuggestedWarehouseOrderListRequest request)
    {
        if (request.TargetWarehouseNo <= 0)
        {
            throw new ArgumentException("Target warehouse no must be greater than zero.", nameof(request.TargetWarehouseNo));
        }

        if (request.SourceWarehouseNo <= 0)
        {
            throw new ArgumentException("Source warehouse no must be greater than zero.", nameof(request.SourceWarehouseNo));
        }

        if (request.LookbackDays <= 0)
        {
            throw new ArgumentException("Lookback days must be greater than zero.", nameof(request.LookbackDays));
        }

        if (request.FallbackRecommendedDay <= 0)
        {
            throw new ArgumentException("Fallback recommended day must be greater than zero.", nameof(request.FallbackRecommendedDay));
        }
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

    private static double NormalizeUnitMultiplier(double value)
    {
        var normalized = Math.Abs(value);
        return normalized > 0d ? normalized : 0d;
    }

    private static string ReadString(DbDataReader reader, string name) =>
        reader[name] is DBNull ? string.Empty : Convert.ToString(reader[name]) ?? string.Empty;

    private static bool IsBusinessRuleSqlException(SqlException exception) =>
        exception.Number is 50001 or 50002;

    private sealed record SuggestedWarehouseOrderCandidate(
        SuggestedWarehouseOrderListItemDto Item,
        string ExclusionReason);
}
