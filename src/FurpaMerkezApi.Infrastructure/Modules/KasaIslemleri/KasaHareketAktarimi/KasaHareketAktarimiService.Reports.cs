using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaHareketAktarimi;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KasaHareketAktarimi;

public sealed partial class KasaHareketAktarimiService
{
    private const string ShopigoUnavailableWarning =
        "Shopigo veritabanina erisilemedigi icin yalnizca Eski Kasa verileri gosterildi.";

    private const string ShopigoSaleGuidPrefix = "54091600-0000-4000-8000-";

    private static Guid BuildShopigoSaleGuid(int saleId) =>
        saleId > 0
            ? new Guid($"{ShopigoSaleGuidPrefix}{saleId:D12}")
            : Guid.Empty;

    private static bool TryExtractShopigoSaleId(string? value, out int saleId)
    {
        saleId = 0;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var normalized = value.Trim();
        if (!normalized.StartsWith(ShopigoSaleGuidPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var suffix = normalized[ShopigoSaleGuidPrefix.Length..];
        return int.TryParse(suffix, NumberStyles.Integer, CultureInfo.InvariantCulture, out saleId) && saleId > 0;
    }

    private static string NormalizePosSourceFilter(string? source)
    {
        return source?.Trim().ToLowerInvariant() switch
        {
            "legacy" or "eski" => "legacy",
            "shopigo" or "yeni" => "shopigo",
            "trendyol" or "online" => "trendyol",
            _ => "all"
        };
    }

    private static (string Code, string Name) ResolveCombinedSource(bool hasLegacy, bool hasShopigo) =>
        (hasLegacy, hasShopigo) switch
        {
            (true, true) => ("mixed", "Eski + Yeni"),
            (true, false) => ("legacy", "Eski Kasa"),
            (false, true) => ("shopigo", "Yeni Kasa"),
            _ => ("none", "-")
        };

    private static int ParseTrailingReceiptNumber(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return 0;
        }

        if (int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var direct))
        {
            return direct;
        }

        var match = Regex.Match(raw, @"(\d+)\s*$");
        return match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0;
    }

    private int GetShopigoTimeoutSeconds() =>
        Math.Clamp(
            configuration.GetValue<int?>("DatabaseCommandTimeouts:ShopigoCiroSeconds")
            ?? DefaultShopigoReportCommandTimeoutSeconds,
            30,
            600);

    private string? GetShopigoConnectionString()
    {
        var cs = configuration.GetConnectionString("ShopigoCiroConnection");
        return string.IsNullOrWhiteSpace(cs) ? null : cs;
    }

    private static bool HasLegacySalesComparisonActivity(
        int branchNo,
        IReadOnlyDictionary<int, SalesComparisonMikroSqlRow> mikroByBranch,
        IReadOnlyDictionary<int, SalesComparisonFurpaSqlRow> furpaByBranch,
        IReadOnlyDictionary<int, decimal> legacyZReportByBranch)
    {
        if (furpaByBranch.ContainsKey(branchNo))
        {
            return true;
        }

        if (legacyZReportByBranch.TryGetValue(branchNo, out var zAmount) && zAmount != 0m)
        {
            return true;
        }

        if (mikroByBranch.TryGetValue(branchNo, out var mikro))
        {
            return mikro.RetailStockAmount != 0m
                   || mikro.InvoiceStockAmount != 0m
                   || mikro.ExpenseSlipStockAmount != 0m
                   || mikro.CurrentAccountAmount != 0m;
        }

        return false;
    }

    /// <summary>
    /// Satis Karsilastirma (Eski POS odakli) icin Mikro Z raporlarini okurken Yeni Kasa (Shopigo) kasalarinin Z'lerini haric tutar.
    /// </summary>
    private async Task<Dictionary<int, decimal>> GetLegacyZReportTotalsByBranchAsync(
        DateTime businessDate,
        int? branchNo,
        CancellationToken cancellationToken)
    {
        var (legacyRegisters, shopigoRegisters, _, _) = await GetActiveRegisterSetsAsync(
            businessDate,
            branchNo,
            cancellationToken);

        const string zSql = """
            SELECT
                TRY_CONVERT(int, movement.cha_kod) AS BranchNo,
                TRY_CONVERT(int, PARSENAME(REPLACE(movement.cha_aciklama, ' ', '.'), 2)) AS CashRegisterNo,
                SUM(ISNULL(movement.cha_meblag, 0)) AS ZReportAmount
            FROM dbo.CARI_HESAP_HAREKETLERI AS movement WITH (READUNCOMMITTED)
            WHERE movement.cha_tarihi = @date
              AND movement.cha_tip = 1
              AND movement.cha_cinsi = 5
              AND movement.cha_evrakno_seri = 'X'
              AND NULLIF(LTRIM(RTRIM(ISNULL(movement.cha_special1, ''))), '') IS NULL
              AND TRY_CONVERT(int, movement.cha_kod) BETWEEN 101 AND 999
              AND (@branchNo IS NULL OR TRY_CONVERT(int, movement.cha_kod) = @branchNo)
            GROUP BY
                TRY_CONVERT(int, movement.cha_kod),
                TRY_CONVERT(int, PARSENAME(REPLACE(movement.cha_aciklama, ' ', '.'), 2))
            OPTION (RECOMPILE);
            """;

        var zRows = await ExecuteReaderAsync(
            mikroDbContext.Database.GetDbConnection(),
            zSql,
            command =>
            {
                AddParameter(command, "@date", businessDate);
                AddParameter(command, "@branchNo", branchNo);
            },
            reader => (
                BranchNo: ReadInt(reader, "BranchNo"),
                CashRegisterNo: ReadInt(reader, "CashRegisterNo"),
                ZReportAmount: ReadDecimal(reader, "ZReportAmount")),
            cancellationToken);

        var result = new Dictionary<int, decimal>();
        foreach (var row in zRows)
        {
            if (row.BranchNo <= 0)
            {
                continue;
            }

            if (row.CashRegisterNo > 0
                && shopigoRegisters.Contains((row.BranchNo, row.CashRegisterNo))
                && !legacyRegisters.Contains((row.BranchNo, row.CashRegisterNo)))
            {
                continue;
            }

            result[row.BranchNo] = Round(result.GetValueOrDefault(row.BranchNo) + row.ZReportAmount);
        }

        return result;
    }

    private async Task<(HashSet<(int BranchNo, int CashRegisterNo)> LegacyRegisters,
        HashSet<(int BranchNo, int CashRegisterNo)> ShopigoRegisters,
        bool ShopigoIncluded,
        string? ShopigoWarning)> GetActiveRegisterSetsAsync(
        DateTime businessDate,
        int? branchNo,
        CancellationToken cancellationToken)
    {
        var nextDate = businessDate.AddDays(1);
        var legacyRegisters = new HashSet<(int, int)>();
        var shopigoRegisters = new HashSet<(int, int)>();

        const string legacySql = """
            SELECT DISTINCT
                TRY_CONVERT(int, Sube) AS BranchNo,
                TRY_CONVERT(int, KasaNo) AS CashRegisterNo
            FROM dbo.PosFaturas WITH (NOLOCK)
            WHERE Tarih >= @date
              AND Tarih < @nextDate
              AND (@branchNo IS NULL OR TRY_CONVERT(int, Sube) = @branchNo);
            """;

        var legacyList = await ExecuteReaderAsync(
            furpaDbContext.Database.GetDbConnection(),
            legacySql,
            command =>
            {
                AddParameter(command, "@date", businessDate);
                AddParameter(command, "@nextDate", nextDate);
                AddParameter(command, "@branchNo", branchNo);
            },
            reader => (ReadInt(reader, "BranchNo"), ReadInt(reader, "CashRegisterNo")),
            cancellationToken);

        foreach (var item in legacyList)
        {
            if (item.Item1 > 0 && item.Item2 >= 0)
            {
                legacyRegisters.Add(item);
            }
        }

        var shopigoCs = GetShopigoConnectionString();
        if (shopigoCs is null)
        {
            return (legacyRegisters, shopigoRegisters, false, ShopigoUnavailableWarning);
        }

        var datePrefix = businessDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) + "%";
        const string shopigoSql = """
            SELECT DISTINCT
                TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(subeno)), N''), market_id)) AS BranchNo,
                TRY_CONVERT(int, kasano) AS CashRegisterNo
            FROM dbo.received_sales WITH (NOLOCK)
            WHERE deleted_at IS NULL
              AND status = N'4'
              AND received_at >= @date
              AND received_at < @nextDate
              AND (@branchNo IS NULL OR TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(subeno)), N''), market_id)) = @branchNo)
            UNION
            SELECT DISTINCT
                TRY_CONVERT(int, sube_no) AS BranchNo,
                TRY_CONVERT(int, kasa_no) AS CashRegisterNo
            FROM dbo.Z_Rapor WITH (NOLOCK)
            WHERE rapor_alınma_tarihi LIKE @datePrefix
              AND (@branchNo IS NULL OR TRY_CONVERT(int, sube_no) = @branchNo);
            """;

        try
        {
            await using var conn = new SqlConnection(shopigoCs);
            await conn.OpenAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = shopigoSql;
            cmd.CommandTimeout = GetShopigoTimeoutSeconds();
            cmd.Parameters.Add("@date", SqlDbType.DateTime2).Value = businessDate;
            cmd.Parameters.Add("@nextDate", SqlDbType.DateTime2).Value = nextDate;
            cmd.Parameters.Add("@datePrefix", SqlDbType.NVarChar, 20).Value = datePrefix;
            cmd.Parameters.Add("@branchNo", SqlDbType.Int).Value = (object?)branchNo ?? DBNull.Value;

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var b = ReadInt(reader, "BranchNo");
                var k = ReadInt(reader, "CashRegisterNo");
                if (b > 0 && k >= 0)
                {
                    shopigoRegisters.Add((b, k));
                }
            }

            return (legacyRegisters, shopigoRegisters, true, null);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger?.LogWarning(ex, "Shopigo aktif kasalari okunamadi. Date={Date}, BranchNo={BranchNo}", businessDate, branchNo);
            return (legacyRegisters, shopigoRegisters, false, ShopigoUnavailableWarning);
        }
    }

    private async Task<Dictionary<string, string>> GetShopigoEmployeeNamesAsync(
        IEnumerable<string> codes,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var normalized = codes
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var shopigoCs = GetShopigoConnectionString();
        if (normalized.Length == 0 || shopigoCs is null)
        {
            return result;
        }

        try
        {
            await using var conn = new SqlConnection(shopigoCs);
            await conn.OpenAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            var codeParameters = normalized
                .Select((_, index) => $"@code{index}")
                .ToArray();
            cmd.CommandText = $"""
                SELECT
                    LTRIM(RTRIM(ISNULL(code, N''))) AS Code,
                    LTRIM(RTRIM(ISNULL(name, N'') + N' ' + ISNULL(surname, N''))) AS FullName
                FROM dbo.employees WITH (NOLOCK)
                WHERE LTRIM(RTRIM(ISNULL(code, N''))) IN ({string.Join(", ", codeParameters)});
                """;
            cmd.CommandTimeout = 30;
            for (var index = 0; index < normalized.Length; index++)
            {
                cmd.Parameters.Add(codeParameters[index], SqlDbType.NVarChar, 100).Value = normalized[index];
            }

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var code = ReadString(reader, "Code");
                var name = ReadString(reader, "FullName");
                if (!string.IsNullOrWhiteSpace(code) && !string.IsNullOrWhiteSpace(name))
                {
                    result.TryAdd(code, name);
                }
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger?.LogWarning(ex, "Shopigo employees tablosu okunamadi.");
        }

        return result;
    }

    // =========================================================================
    // 1. EK RAPOR: KASA Z DETAY (Mikro + Eski Kasa + Yeni Kasa Shopigo + Trendyol)
    // =========================================================================
    public async Task<KasaHareketKasaZDetayReportDto> GetKasaZDetayReportAsync(
        KasaHareketKasaZDetayRequest request,
        CancellationToken cancellationToken)
    {
        ValidateDate(request.Date, nameof(request.Date));
        if (request.BranchNo is <= 0)
        {
            throw new ArgumentException("Şube numarası sıfırdan büyük olmalıdır.", nameof(request.BranchNo));
        }

        var businessDate = request.Date.Date;
        var nextDate = businessDate.AddDays(1);
        var sourceFilter = NormalizePosSourceFilter(request.Source);

        var branchNames = await mikroDbContext.DEPOLARs
            .AsNoTracking()
            .Where(d => d.dep_no.HasValue && d.dep_no.Value > 100)
            .ToDictionaryAsync(d => d.dep_no!.Value, d => d.dep_adi ?? string.Empty, cancellationToken);

        var (legacyRegisters, shopigoRegisters, shopigoIncluded, shopigoWarning) = await GetActiveRegisterSetsAsync(
            businessDate,
            request.BranchNo,
            cancellationToken);

        // 1) Mikro Z Raporu satirlari
        const string mikroSql = """
            SELECT
                TRY_CONVERT(int, cha_kod) AS BranchNo,
                ISNULL(PARSENAME(REPLACE(cha_aciklama, ' ', '.'), 2), '') AS KasaNo,
                ISNULL(cha_meblag, 0) AS ZTutari,
                ISNULL(cha_evrakno_seri, '') AS DocumentSeries,
                ISNULL(cha_evrakno_sira, 0) AS DocumentSequence,
                ISNULL(cha_aciklama, '') AS Description
            FROM dbo.CARI_HESAP_HAREKETLERI WITH (READUNCOMMITTED)
            WHERE cha_evrak_tip = 60
              AND cha_tip = 1
              AND cha_cinsi = 5
              AND cha_belge_tarih = @date
              AND cha_kod = cha_srmrkkodu
              AND TRY_CONVERT(int, cha_kod) > 100
              AND (@branchNo IS NULL OR TRY_CONVERT(int, cha_srmrkkodu) = @branchNo)
            ORDER BY TRY_CONVERT(int, cha_kod), TRY_CONVERT(int, PARSENAME(REPLACE(cha_aciklama, ' ', '.'), 2)), cha_evrakno_sira
            """;

        var mikroZRows = await ExecuteReaderAsync(
            mikroDbContext.Database.GetDbConnection(),
            mikroSql,
            command =>
            {
                AddParameter(command, "@date", businessDate);
                AddParameter(command, "@branchNo", request.BranchNo);
            },
            reader => (
                BranchNo: ReadInt(reader, "BranchNo"),
                KasaNo: ReadString(reader, "KasaNo"),
                ZTutari: Round(ReadDecimal(reader, "ZTutari")),
                DocumentSeries: ReadString(reader, "DocumentSeries"),
                DocumentSequence: ReadInt(reader, "DocumentSequence"),
                Description: ReadString(reader, "Description")),
            cancellationToken);

        // 2) Shopigo cihaz Z_Rapor + Trendyol kasa toplamlari
        var shopigoDeviceZByKey = new Dictionary<(int BranchNo, int CashRegisterNo), (decimal Total, string ZNo)>();
        var trendyolByKey = new Dictionary<(int BranchNo, int CashRegisterNo), decimal>();

        var shopigoCs = GetShopigoConnectionString();
        if (shopigoCs is not null)
        {
            var datePrefix = businessDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) + "%";
            const string shopigoZSql = """
                WITH Ranked AS (
                    SELECT
                        TRY_CONVERT(int, sube_no) AS BranchNo,
                        TRY_CONVERT(int, kasa_no) AS CashRegisterNo,
                        ISNULL(z_no, N'') AS ZNo,
                        CAST(ISNULL(genel_toplam, 0) AS DECIMAL(19, 2)) AS GenelToplam,
                        ROW_NUMBER() OVER (
                            PARTITION BY TRY_CONVERT(int, sube_no), TRY_CONVERT(int, kasa_no), ISNULL(z_no, N'')
                            ORDER BY id DESC
                        ) AS rn
                    FROM dbo.Z_Rapor WITH (NOLOCK)
                    WHERE rapor_alınma_tarihi LIKE @datePrefix
                      AND (@branchNo IS NULL OR TRY_CONVERT(int, sube_no) = @branchNo)
                )
                SELECT
                    BranchNo,
                    CashRegisterNo,
                    MAX(ZNo) AS ZNo,
                    SUM(GenelToplam) AS GenelToplam
                FROM Ranked
                WHERE rn = 1 AND BranchNo > 100
                GROUP BY BranchNo, CashRegisterNo;
                """;

            const string shopigoTrendyolSql = """
                SELECT
                    TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) AS BranchNo,
                    TRY_CONVERT(int, s.kasano) AS CashRegisterNo,
                    CAST(SUM(CAST(ISNULL(s.total_price, 0) AS DECIMAL(19, 4))) AS DECIMAL(19, 2)) AS TrendyolAmount
                FROM dbo.received_sales AS s WITH (NOLOCK)
                WHERE s.deleted_at IS NULL
                  AND s.status = N'4'
                  AND s.received_at >= @date
                  AND s.received_at < @nextDate
                  AND (@branchNo IS NULL OR TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) = @branchNo)
                  AND (
                        LTRIM(RTRIM(ISNULL(s.customer, N''))) = N'111111'
                     OR LTRIM(RTRIM(ISNULL(s.carikod, N''))) IN (N'111111', N'8590921777')
                     OR EXISTS (
                            SELECT 1
                            FROM dbo.payments AS p WITH (NOLOCK)
                            WHERE p.sale_uuid = s.uuid
                              AND p.deleted_at IS NULL
                              AND ISNULL(p.refunded, 0) = 0
                              AND LTRIM(RTRIM(ISNULL(p.payment_method, N''))) = N'14'
                        )
                  )
                GROUP BY
                    TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)),
                    TRY_CONVERT(int, s.kasano);
                """;

            try
            {
                await using var conn = new SqlConnection(shopigoCs);
                await conn.OpenAsync(cancellationToken);

                await using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = shopigoZSql;
                    cmd.CommandTimeout = GetShopigoTimeoutSeconds();
                    cmd.Parameters.Add("@datePrefix", SqlDbType.NVarChar, 20).Value = datePrefix;
                    cmd.Parameters.Add("@branchNo", SqlDbType.Int).Value = (object?)request.BranchNo ?? DBNull.Value;

                    await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        var b = ReadInt(reader, "BranchNo");
                        var k = ReadInt(reader, "CashRegisterNo");
                        if (b > 0)
                        {
                            shopigoDeviceZByKey[(b, k)] = (Round(ReadDecimal(reader, "GenelToplam")), ReadString(reader, "ZNo"));
                        }
                    }
                }

                await using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = shopigoTrendyolSql;
                    cmd.CommandTimeout = GetShopigoTimeoutSeconds();
                    cmd.Parameters.Add("@date", SqlDbType.DateTime2).Value = businessDate;
                    cmd.Parameters.Add("@nextDate", SqlDbType.DateTime2).Value = nextDate;
                    cmd.Parameters.Add("@branchNo", SqlDbType.Int).Value = (object?)request.BranchNo ?? DBNull.Value;

                    await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        var b = ReadInt(reader, "BranchNo");
                        var k = ReadInt(reader, "CashRegisterNo");
                        if (b > 0)
                        {
                            trendyolByKey[(b, k)] = Round(trendyolByKey.GetValueOrDefault((b, k)) + ReadDecimal(reader, "TrendyolAmount"));
                        }
                    }
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                shopigoIncluded = false;
                shopigoWarning = ShopigoUnavailableWarning;
                logger?.LogWarning(ex, "Shopigo Z_Rapor / Trendyol toplamlari okunamadi.");
            }
        }

        // Eski POS Trendyol toplamlari
        const string legacyTrendyolSql = """
            SELECT
                TRY_CONVERT(int, Sube) AS BranchNo,
                TRY_CONVERT(int, KasaNo) AS CashRegisterNo,
                SUM(ISNULL(Toplam, 0) + ISNULL(ToplamKdv, 0)) AS TrendyolAmount
            FROM dbo.PosFaturas WITH (NOLOCK)
            WHERE Tarih >= @date
              AND Tarih < @nextDate
              AND MusteriCariKodu IN (N'8590921777', N'111111')
              AND (@branchNo IS NULL OR TRY_CONVERT(int, Sube) = @branchNo)
            GROUP BY TRY_CONVERT(int, Sube), TRY_CONVERT(int, KasaNo);
            """;

        var legacyTrendyolRows = await ExecuteReaderAsync(
            furpaDbContext.Database.GetDbConnection(),
            legacyTrendyolSql,
            command =>
            {
                AddParameter(command, "@date", businessDate);
                AddParameter(command, "@nextDate", nextDate);
                AddParameter(command, "@branchNo", request.BranchNo);
            },
            reader => (
                BranchNo: ReadInt(reader, "BranchNo"),
                CashRegisterNo: ReadInt(reader, "CashRegisterNo"),
                Amount: Round(ReadDecimal(reader, "TrendyolAmount"))),
            cancellationToken);

        foreach (var item in legacyTrendyolRows)
        {
            if (item.BranchNo > 0)
            {
                trendyolByKey[(item.BranchNo, item.CashRegisterNo)] =
                    Round(trendyolByKey.GetValueOrDefault((item.BranchNo, item.CashRegisterNo)) + item.Amount);
            }
        }

        var rows = new List<KasaHareketKasaZDetayRowDto>();
        var seenInMikro = new HashSet<(int BranchNo, int CashRegisterNo)>();
        var usedTrendyolKeys = new HashSet<(int BranchNo, int CashRegisterNo)>();

        foreach (var item in mikroZRows)
        {
            var parsedKasa = int.TryParse(item.KasaNo, NumberStyles.Integer, CultureInfo.InvariantCulture, out var kNo) ? kNo : -1;
            var key = (item.BranchNo, parsedKasa);
            if (parsedKasa >= 0)
            {
                seenInMikro.Add(key);
            }

            var isLegacy = parsedKasa >= 0 && legacyRegisters.Contains(key);
            var isShopigo = parsedKasa >= 0 && (shopigoRegisters.Contains(key) || shopigoDeviceZByKey.ContainsKey(key));
            var (posSource, posSourceName) = (isLegacy, isShopigo) switch
            {
                (true, true) => ("mixed", "Eski + Yeni"),
                (false, true) => ("shopigo", "Yeni Kasa"),
                _ => ("legacy", "Eski Kasa")
            };

            decimal? deviceZ = shopigoDeviceZByKey.TryGetValue(key, out var dz) ? dz.Total : null;
            var trendyolAmt = parsedKasa >= 0 && usedTrendyolKeys.Add(key)
                ? trendyolByKey.GetValueOrDefault(key)
                : 0m;

            rows.Add(new KasaHareketKasaZDetayRowDto(
                item.BranchNo,
                item.KasaNo,
                item.ZTutari,
                item.DocumentSeries,
                item.DocumentSequence,
                item.Description,
                branchNames.GetValueOrDefault(item.BranchNo, string.Empty),
                posSource,
                posSourceName,
                deviceZ,
                trendyolAmt));
        }

        // Mikro'ya henuz icmali islenmemis ama Shopigo cihazindan Z raporu gelmis kasalari da ekle
        foreach (var kvp in shopigoDeviceZByKey.OrderBy(k => k.Key.BranchNo).ThenBy(k => k.Key.CashRegisterNo))
        {
            if (seenInMikro.Contains(kvp.Key))
            {
                continue;
            }

            var trendyolAmt = usedTrendyolKeys.Add(kvp.Key)
                ? trendyolByKey.GetValueOrDefault(kvp.Key)
                : 0m;

            rows.Add(new KasaHareketKasaZDetayRowDto(
                kvp.Key.BranchNo,
                kvp.Key.CashRegisterNo.ToString(CultureInfo.InvariantCulture),
                kvp.Value.Total,
                "Z-SHP",
                ParseTrailingReceiptNumber(kvp.Value.ZNo),
                $"Shopigo Cihaz Z (Mikro İcmal Bekliyor) • Z:{kvp.Value.ZNo}",
                branchNames.GetValueOrDefault(kvp.Key.BranchNo, string.Empty),
                "shopigo",
                "Yeni Kasa",
                kvp.Value.Total,
                trendyolAmt));
        }

        var filtered = rows
            .Where(r => sourceFilter switch
            {
                "legacy" => r.PosSource is "legacy" or "mixed",
                "shopigo" => r.PosSource is "shopigo" or "mixed",
                "trendyol" => r.TrendyolAmount > 0m,
                _ => true
            })
            .OrderBy(r => r.BranchNo)
            .ThenBy(r => int.TryParse(r.KasaNo, out var k) ? k : int.MaxValue)
            .ThenBy(r => r.DocumentSequence)
            .ToArray();

        var legacyTotal = Round(filtered.Where(r => r.PosSource == "legacy").Sum(r => r.ZTutari));
        var shopigoTotal = Round(filtered.Where(r => r.PosSource == "shopigo").Sum(r => r.ZTutari));
        var trendyolTotal = Round(filtered.Sum(r => r.TrendyolAmount));
        var branchLabel = request.BranchNo.HasValue
            ? branchNames.GetValueOrDefault(request.BranchNo.Value, string.Empty)
            : "Tüm Şubeler";

        return new KasaHareketKasaZDetayReportDto(
            businessDate,
            request.BranchNo,
            branchLabel,
            Round(filtered.Sum(r => r.ZTutari)),
            filtered,
            legacyTotal,
            shopigoTotal,
            trendyolTotal,
            shopigoIncluded,
            shopigoWarning);
    }

    // =========================================================================
    // 2. EK RAPOR: BIRLIK KART (Eski Kasa + Yeni Kasa Shopigo)
    // =========================================================================
    public async Task<KasaHareketBirlikKartReportDto> GetBirlikKartReportAsync(
        KasaHareketBirlikKartRequest request,
        CancellationToken cancellationToken)
    {
        ValidateDate(request.Date, nameof(request.Date));
        var businessDate = request.Date.Date;
        var nextDate = businessDate.AddDays(1);
        var sourceFilter = NormalizePosSourceFilter(request.Source);

        var branchNames = await mikroDbContext.DEPOLARs
            .AsNoTracking()
            .Where(d => d.dep_no.HasValue && d.dep_no.Value > 100)
            .ToDictionaryAsync(d => d.dep_no!.Value, d => d.dep_adi ?? string.Empty, cancellationToken);

        var rows = new List<KasaHareketBirlikKartRowDto>();

        if (sourceFilter is "all" or "legacy")
        {
            var legacyReport = await GetLegacyBirlikKartReportAsync(request, cancellationToken);
            rows.AddRange(legacyReport.Rows.Select(r => r with
            {
                PosSource = "legacy",
                PosSourceName = "Eski Kasa"
            }));
        }

        var shopigoIncluded = false;
        string? shopigoWarning = null;
        var shopigoCs = GetShopigoConnectionString();
        if ((sourceFilter is "all" or "shopigo") && shopigoCs is not null)
        {
            const string shopigoSql = """
                SELECT
                    TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) AS BranchNo,
                    TRY_CONVERT(int, s.kasano) AS CashRegisterNo,
                    ISNULL(s.cihaz_seri_no, N'') AS KasaMaliBellekKodu,
                    LTRIM(RTRIM(ISNULL(p.cek_no, N''))) AS CekNumarasi,
                    MAX(ISNULL(s.receipt_number, N'')) AS ReceiptNo,
                    CAST(SUM(CAST(ISNULL(p.amount, 0) AS DECIMAL(19, 4))) AS DECIMAL(19, 2)) AS Toplam
                FROM dbo.payments AS p WITH (NOLOCK)
                INNER JOIN dbo.received_sales AS s WITH (NOLOCK)
                    ON s.uuid = p.sale_uuid
                WHERE p.deleted_at IS NULL
                  AND ISNULL(p.refunded, 0) = 0
                  AND s.deleted_at IS NULL
                  AND s.status = N'4'
                  AND s.received_at >= @date
                  AND s.received_at < @nextDate
                  AND NULLIF(LTRIM(RTRIM(ISNULL(p.cek_no, N''))), N'') IS NOT NULL
                  AND (@branchNo IS NULL OR TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) = @branchNo)
                GROUP BY
                    TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)),
                    TRY_CONVERT(int, s.kasano),
                    ISNULL(s.cihaz_seri_no, N''),
                    LTRIM(RTRIM(ISNULL(p.cek_no, N'')))
                ORDER BY BranchNo, Toplam DESC
                OPTION (RECOMPILE);
                """;

            try
            {
                await using var conn = new SqlConnection(shopigoCs);
                await conn.OpenAsync(cancellationToken);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = shopigoSql;
                cmd.CommandTimeout = GetShopigoTimeoutSeconds();
                cmd.Parameters.Add("@date", SqlDbType.DateTime2).Value = businessDate;
                cmd.Parameters.Add("@nextDate", SqlDbType.DateTime2).Value = nextDate;
                cmd.Parameters.Add("@branchNo", SqlDbType.Int).Value = (object?)request.BranchNo ?? DBNull.Value;

                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    var branchNo = ReadInt(reader, "BranchNo");
                    rows.Add(new KasaHareketBirlikKartRowDto(
                        branchNo,
                        branchNames.GetValueOrDefault(branchNo, string.Empty),
                        ReadString(reader, "KasaMaliBellekKodu"),
                        ReadInt(reader, "CashRegisterNo"),
                        Round(ReadDecimal(reader, "Toplam")),
                        ReadString(reader, "CekNumarasi"),
                        "shopigo",
                        "Yeni Kasa",
                        ReadString(reader, "ReceiptNo")));
                }

                shopigoIncluded = true;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                shopigoWarning = ShopigoUnavailableWarning;
                logger?.LogWarning(ex, "Shopigo Birlik Kart raporu okunamadi.");
            }
        }

        var ordered = rows
            .OrderBy(r => r.BranchNo)
            .ThenByDescending(r => r.Tutar)
            .ThenBy(r => r.CashRegisterNo)
            .ToArray();

        var legacyRows = ordered.Where(r => r.PosSource == "legacy").ToArray();
        var shopigoRows = ordered.Where(r => r.PosSource == "shopigo").ToArray();

        return new KasaHareketBirlikKartReportDto(
            businessDate,
            request.BranchNo,
            Round(ordered.Sum(r => r.Tutar)),
            ordered.Length,
            ordered,
            Round(legacyRows.Sum(r => r.Tutar)),
            legacyRows.Length,
            Round(shopigoRows.Sum(r => r.Tutar)),
            shopigoRows.Length,
            shopigoIncluded,
            shopigoWarning);
    }

    // =========================================================================
    // 3. EK RAPOR: FIS / BELGE IPTALLERI + DETAY (Eski Kasa + Yeni Kasa Shopigo)
    // =========================================================================
    public async Task<KasaHareketFisIptalReportDto> GetFisIptalReportAsync(
        KasaHareketFisIptalRequest request,
        CancellationToken cancellationToken)
    {
        ValidateDate(request.StartDate, nameof(request.StartDate));
        ValidateDate(request.EndDate, nameof(request.EndDate));
        if (request.StartDate.Date > request.EndDate.Date)
        {
            throw new ArgumentException("Başlangıç tarihi bitiş tarihinden büyük olamaz.");
        }

        var startDate = request.StartDate.Date;
        var endDate = request.EndDate.Date;
        var endExclusive = endDate.AddDays(1);
        var sourceFilter = NormalizePosSourceFilter(request.Source);

        var branchDict = await mikroDbContext.DEPOLARs
            .AsNoTracking()
            .Where(d => d.dep_no.HasValue && d.dep_no.Value > 100)
            .ToDictionaryAsync(
                d => d.dep_no!.Value,
                d => (Name: d.dep_adi ?? string.Empty, Region: d.dep_bolge_kodu ?? string.Empty),
                cancellationToken);

        var rows = new List<KasaHareketFisIptalRowDto>();

        if (sourceFilter is "all" or "legacy")
        {
            var legacy = await GetLegacyFisIptalReportAsync(request, cancellationToken);
            rows.AddRange(legacy.Rows.Select(r => r with
            {
                PosSource = "legacy",
                PosSourceName = "Eski Kasa",
                DocumentId = r.FaturaGuid.ToString()
            }));
        }

        var shopigoIncluded = false;
        string? shopigoWarning = null;
        var shopigoCs = GetShopigoConnectionString();
        if ((sourceFilter is "all" or "shopigo") && shopigoCs is not null)
        {
            const string shopigoSql = """
                WITH ItemTotals AS (
                    SELECT
                        i.sale_uuid,
                        SUM(CAST(ISNULL(i.total_price, 0) AS DECIMAL(19, 4))) AS ItemsTotal
                    FROM dbo.sale_items AS i WITH (NOLOCK)
                    INNER JOIN dbo.received_sales AS s WITH (NOLOCK)
                        ON s.uuid = i.sale_uuid
                    WHERE i.deleted_at IS NULL
                      AND s.deleted_at IS NULL
                      AND s.status = N'3'
                      AND s.received_at >= @startDate
                      AND s.received_at < @endExclusive
                      AND (@branchNo IS NULL OR TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) = @branchNo)
                    GROUP BY i.sale_uuid
                )
                SELECT
                    s.id AS SaleId,
                    s.uuid AS DocumentId,
                    TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) AS BranchNo,
                    CAST(s.received_at AS DATE) AS Tarih,
                    CONVERT(varchar(5), s.received_at, 108) AS Saat,
                    ISNULL(s.receipt_number, N'') AS ReceiptNumber,
                    TRY_CONVERT(int, s.kasano) AS KasaNo,
                    LTRIM(RTRIM(ISNULL(s.initiated_by, N''))) AS CashierCodeRaw,
                    CAST(
                        CASE
                            WHEN ISNULL(s.total_price, 0) > 0 THEN s.total_price
                            ELSE ISNULL(it.ItemsTotal, 0)
                        END AS DECIMAL(19, 2)
                    ) AS Tutar
                FROM dbo.received_sales AS s WITH (NOLOCK)
                LEFT JOIN ItemTotals AS it ON it.sale_uuid = s.uuid
                WHERE s.deleted_at IS NULL
                  AND s.status = N'3'
                  AND s.received_at >= @startDate
                  AND s.received_at < @endExclusive
                  AND (@branchNo IS NULL OR TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) = @branchNo)
                ORDER BY s.received_at DESC
                OPTION (RECOMPILE);
                """;

            try
            {
                var rawShopigo = new List<(int SaleId, string DocId, int BranchNo, DateTime Tarih, string Saat, string ReceiptNumber, int KasaNo, string CashierCodeRaw, decimal Tutar)>();
                await using var conn = new SqlConnection(shopigoCs);
                await conn.OpenAsync(cancellationToken);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = shopigoSql;
                cmd.CommandTimeout = GetShopigoTimeoutSeconds();
                cmd.Parameters.Add("@startDate", SqlDbType.DateTime2).Value = startDate;
                cmd.Parameters.Add("@endExclusive", SqlDbType.DateTime2).Value = endExclusive;
                cmd.Parameters.Add("@branchNo", SqlDbType.Int).Value = (object?)request.BranchNo ?? DBNull.Value;

                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    rawShopigo.Add((
                        ReadInt(reader, "SaleId"),
                        ReadString(reader, "DocumentId"),
                        ReadInt(reader, "BranchNo"),
                        ReadDateTime(reader, "Tarih"),
                        ReadString(reader, "Saat"),
                        ReadString(reader, "ReceiptNumber"),
                        ReadInt(reader, "KasaNo"),
                        ReadString(reader, "CashierCodeRaw"),
                        Round(ReadDecimal(reader, "Tutar"))));
                }

                var cashierCodes = rawShopigo.Select(x => x.CashierCodeRaw).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToArray();
                var furpaCashiers = await GetCashierNamesAsync(cashierCodes, cancellationToken);
                var shopigoEmployees = await GetShopigoEmployeeNamesAsync(cashierCodes, cancellationToken);

                foreach (var item in rawShopigo)
                {
                    var meta = branchDict.GetValueOrDefault(item.BranchNo);
                    var cashierCodeInt = int.TryParse(item.CashierCodeRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var cc) ? cc : 0;
                    var cashierName = furpaCashiers.GetValueOrDefault(item.CashierCodeRaw)
                        ?? shopigoEmployees.GetValueOrDefault(item.CashierCodeRaw)
                        ?? string.Empty;
                    var resolvedGuid = Guid.TryParse(item.DocId, out var g) && g != Guid.Empty
                        ? g
                        : BuildShopigoSaleGuid(item.SaleId);

                    rows.Add(new KasaHareketFisIptalRowDto(
                        meta.Region ?? string.Empty,
                        item.BranchNo,
                        meta.Name ?? string.Empty,
                        item.Tarih,
                        item.Saat,
                        0,
                        ParseTrailingReceiptNumber(item.ReceiptNumber),
                        item.KasaNo,
                        item.Tutar,
                        cashierName,
                        cashierCodeInt,
                        resolvedGuid,
                        "shopigo",
                        "Yeni Kasa",
                        item.DocId));
                }

                shopigoIncluded = true;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                shopigoWarning = ShopigoUnavailableWarning;
                logger?.LogWarning(ex, "Shopigo Fis Iptal raporu okunamadi.");
            }
        }

        var ordered = rows
            .OrderByDescending(r => r.Tarih)
            .ThenBy(r => r.BranchNo)
            .ThenByDescending(r => r.Saat)
            .ToArray();

        var legacyRows = ordered.Where(r => r.PosSource == "legacy").ToArray();
        var shopigoRows = ordered.Where(r => r.PosSource == "shopigo").ToArray();

        return new KasaHareketFisIptalReportDto(
            startDate,
            endDate,
            request.BranchNo,
            Round(ordered.Sum(r => r.Tutar)),
            ordered.Length,
            ordered,
            Round(legacyRows.Sum(r => r.Tutar)),
            legacyRows.Length,
            Round(shopigoRows.Sum(r => r.Tutar)),
            shopigoRows.Length,
            shopigoIncluded,
            shopigoWarning);
    }

    public Task<KasaHareketFisIptalDetailDto> GetFisIptalDetailAsync(
        Guid faturaGuid,
        CancellationToken cancellationToken) =>
        GetFisIptalDetailAsync(faturaGuid.ToString(), "all", cancellationToken);

    public async Task<KasaHareketFisIptalDetailDto> GetFisIptalDetailAsync(
        string documentId,
        string? source,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(documentId))
        {
            throw new ArgumentException("Geçerli bir belge kimliği belirtilmelidir.", nameof(documentId));
        }

        var trimmedId = documentId.Trim();
        var normalizedSource = NormalizePosSourceFilter(source);
        var isShopigoEncodedGuid = TryExtractShopigoSaleId(trimmedId, out _);
        var isGuid = Guid.TryParse(trimmedId, out var faturaGuid) && faturaGuid != Guid.Empty;

        if (normalizedSource == "shopigo" || isShopigoEncodedGuid || !isGuid)
        {
            return await GetShopigoFisIptalDetailAsync(trimmedId, cancellationToken);
        }

        try
        {
            var legacy = await GetLegacyFisIptalDetailAsync(faturaGuid, cancellationToken);
            return legacy with
            {
                PosSource = "legacy",
                PosSourceName = "Eski Kasa",
                DocumentId = faturaGuid.ToString()
            };
        }
        catch (KeyNotFoundException) when (normalizedSource == "all")
        {
            return await GetShopigoFisIptalDetailAsync(trimmedId, cancellationToken);
        }
    }

    private async Task<KasaHareketFisIptalDetailDto> GetShopigoFisIptalDetailAsync(
        string saleIdentifier,
        CancellationToken cancellationToken)
    {
        var shopigoCs = GetShopigoConnectionString()
            ?? throw new InvalidOperationException("ShopigoCiroConnection yapılandırılmamış.");

        var hasEncodedId = TryExtractShopigoSaleId(saleIdentifier, out var encodedSaleId);

        var headerSql = hasEncodedId
            ? """
              SELECT TOP 1
                  s.id AS SaleId,
                  s.uuid,
                  CAST(s.received_at AS DATE) AS Tarih,
                  CONVERT(varchar(5), s.received_at, 108) AS Saat,
                  TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) AS BranchNo,
                  TRY_CONVERT(int, s.kasano) AS KasaNo,
                  LTRIM(RTRIM(ISNULL(s.initiated_by, N''))) AS CashierCode,
                  CAST(ISNULL(s.total_price, 0) AS DECIMAL(19, 2)) AS ToplamTutar
              FROM dbo.received_sales AS s WITH (NOLOCK)
              WHERE s.id = @saleId;
              """
            : """
              SELECT TOP 1
                  s.id AS SaleId,
                  s.uuid,
                  CAST(s.received_at AS DATE) AS Tarih,
                  CONVERT(varchar(5), s.received_at, 108) AS Saat,
                  TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) AS BranchNo,
                  TRY_CONVERT(int, s.kasano) AS KasaNo,
                  LTRIM(RTRIM(ISNULL(s.initiated_by, N''))) AS CashierCode,
                  CAST(ISNULL(s.total_price, 0) AS DECIMAL(19, 2)) AS ToplamTutar
              FROM dbo.received_sales AS s WITH (NOLOCK)
              WHERE s.uuid = @uuid;
              """;

        const string lineSql = """
            SELECT
                ISNULL(NULLIF(LTRIM(RTRIM(i.bar_kodu)), N''), ISNULL(i.inventory_code, N'')) AS Barcode,
                ISNULL(i.inventory_name, N'') AS ProductName,
                CAST(ISNULL(i.quantity, 0) AS DECIMAL(19, 3)) AS Quantity,
                CAST(ISNULL(i.unit_price, 0) AS DECIMAL(19, 2)) AS UnitPrice,
                CAST(ISNULL(i.total_price, 0) AS DECIMAL(19, 2)) AS LineTotal
            FROM dbo.sale_items AS i WITH (NOLOCK)
            WHERE i.sale_uuid = @uuid
              AND i.deleted_at IS NULL
            ORDER BY i.id;
            """;

        int saleId = 0;
        string saleUuid = saleIdentifier;
        DateTime tarih = DateTime.MinValue;
        string saat = string.Empty;
        int branchNo = 0;
        int kasaNo = 0;
        string cashierCode = string.Empty;
        decimal toplamTutar = 0m;
        var lines = new List<KasaHareketFisIptalLineDto>();

        await using var conn = new SqlConnection(shopigoCs);
        await conn.OpenAsync(cancellationToken);

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = headerSql;
            cmd.CommandTimeout = 60;
            if (hasEncodedId)
            {
                cmd.Parameters.Add("@saleId", SqlDbType.Int).Value = encodedSaleId;
            }
            else
            {
                cmd.Parameters.Add("@uuid", SqlDbType.NVarChar, 128).Value = saleIdentifier;
            }

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                throw new KeyNotFoundException($"Shopigo iptal fişi bulunamadı: {saleIdentifier}");
            }

            saleId = ReadInt(reader, "SaleId");
            saleUuid = ReadString(reader, "uuid");
            tarih = ReadDateTime(reader, "Tarih");
            saat = ReadString(reader, "Saat");
            branchNo = ReadInt(reader, "BranchNo");
            kasaNo = ReadInt(reader, "KasaNo");
            cashierCode = ReadString(reader, "CashierCode");
            toplamTutar = Round(ReadDecimal(reader, "ToplamTutar"));
        }

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = lineSql;
            cmd.CommandTimeout = 60;
            cmd.Parameters.Add("@uuid", SqlDbType.NVarChar, 128).Value = saleUuid;

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                lines.Add(new KasaHareketFisIptalLineDto(
                    ReadString(reader, "Barcode"),
                    ReadString(reader, "ProductName"),
                    ReadDecimal(reader, "Quantity"),
                    Round(ReadDecimal(reader, "UnitPrice")),
                    Round(ReadDecimal(reader, "LineTotal"))));
            }
        }

        if (toplamTutar <= 0m && lines.Count > 0)
        {
            toplamTutar = Round(lines.Sum(l => l.LineTotal));
        }

        var depo = await mikroDbContext.DEPOLARs.AsNoTracking().FirstOrDefaultAsync(d => d.dep_no == branchNo, cancellationToken);
        var furpaCashiers = await GetCashierNamesAsync([cashierCode], cancellationToken);
        var shopigoEmployees = await GetShopigoEmployeeNamesAsync([cashierCode], cancellationToken);
        var cashierName = furpaCashiers.GetValueOrDefault(cashierCode)
            ?? shopigoEmployees.GetValueOrDefault(cashierCode)
            ?? cashierCode;

        var resolvedGuid = Guid.TryParse(saleUuid, out var parsed) && parsed != Guid.Empty
            ? parsed
            : BuildShopigoSaleGuid(saleId);

        return new KasaHareketFisIptalDetailDto(
            resolvedGuid,
            tarih,
            saat,
            branchNo,
            depo?.dep_adi ?? string.Empty,
            kasaNo,
            cashierName,
            toplamTutar,
            lines,
            "shopigo",
            "Yeni Kasa",
            saleUuid);
    }

    // =========================================================================
    // 4. EK RAPOR: GIDER PUSULASI + DETAY (Eski Kasa + Yeni Kasa Shopigo)
    // =========================================================================
    public async Task<KasaHareketGiderPusulasiReportDto> GetGiderPusulasiReportAsync(
        KasaHareketGiderPusulasiRequest request,
        CancellationToken cancellationToken)
    {
        ValidateDate(request.StartDate, nameof(request.StartDate));
        ValidateDate(request.EndDate, nameof(request.EndDate));
        if (request.StartDate.Date > request.EndDate.Date)
        {
            throw new ArgumentException("Başlangıç tarihi bitiş tarihinden büyük olamaz.");
        }

        var startDate = request.StartDate.Date;
        var endDate = request.EndDate.Date;
        var endExclusive = endDate.AddDays(1);
        var sourceFilter = NormalizePosSourceFilter(request.Source);

        var branchNames = await mikroDbContext.DEPOLARs
            .AsNoTracking()
            .Where(d => d.dep_no.HasValue && d.dep_no.Value > 100)
            .ToDictionaryAsync(d => d.dep_no!.Value, d => d.dep_adi ?? string.Empty, cancellationToken);

        var rows = new List<KasaHareketGiderPusulasiRowDto>();

        if (sourceFilter is "all" or "legacy")
        {
            var legacy = await GetLegacyGiderPusulasiReportAsync(request, cancellationToken);
            rows.AddRange(legacy.Rows.Select(r => r with
            {
                PosSource = "legacy",
                PosSourceName = "Eski Kasa",
                DocumentId = r.FaturaGuid.ToString(),
                ReceiptNumber = r.FisNo.ToString(CultureInfo.InvariantCulture)
            }));
        }

        var shopigoIncluded = false;
        string? shopigoWarning = null;
        var shopigoCs = GetShopigoConnectionString();
        if ((sourceFilter is "all" or "shopigo") && shopigoCs is not null)
        {
            const string shopigoSql = """
                SELECT
                    r.uuid AS DocumentId,
                    COALESCE(TRY_CONVERT(int, NULLIF(LTRIM(RTRIM(r.market_id)), N'')), TRY_CONVERT(int, NULLIF(LTRIM(RTRIM(orig.subeno)), N'')), TRY_CONVERT(int, orig.market_id)) AS BranchNo,
                    CAST(r.received_at AS DATE) AS Tarih,
                    CONVERT(varchar(5), r.received_at, 108) AS Saat,
                    ISNULL(r.receipt_number, N'') AS ReceiptNumber,
                    COALESCE(TRY_CONVERT(int, NULLIF(LTRIM(RTRIM(r.workstation_uuid)), N'')), TRY_CONVERT(int, orig.kasano), 0) AS KasaNo,
                    LTRIM(RTRIM(ISNULL(r.initiated_by, N''))) AS CashierCodeRaw,
                    CAST(ISNULL(r.total_refund_amount, 0) AS DECIMAL(19, 2)) AS Tutar
                FROM dbo.sale_refunds AS r WITH (NOLOCK)
                LEFT JOIN dbo.received_sales AS orig WITH (NOLOCK)
                    ON orig.uuid = r.sale_uuid
                WHERE r.deleted_at IS NULL
                  AND r.received_at >= @startDate
                  AND r.received_at < @endExclusive
                  AND (@branchNo IS NULL OR COALESCE(TRY_CONVERT(int, NULLIF(LTRIM(RTRIM(r.market_id)), N'')), TRY_CONVERT(int, NULLIF(LTRIM(RTRIM(orig.subeno)), N'')), TRY_CONVERT(int, orig.market_id)) = @branchNo)
                ORDER BY r.received_at DESC
                OPTION (RECOMPILE);
                """;

            try
            {
                var rawShopigo = new List<(string DocId, int BranchNo, DateTime Tarih, string Saat, string ReceiptNumber, int KasaNo, string CashierCodeRaw, decimal Tutar)>();
                await using var conn = new SqlConnection(shopigoCs);
                await conn.OpenAsync(cancellationToken);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = shopigoSql;
                cmd.CommandTimeout = GetShopigoTimeoutSeconds();
                cmd.Parameters.Add("@startDate", SqlDbType.DateTime2).Value = startDate;
                cmd.Parameters.Add("@endExclusive", SqlDbType.DateTime2).Value = endExclusive;
                cmd.Parameters.Add("@branchNo", SqlDbType.Int).Value = (object?)request.BranchNo ?? DBNull.Value;

                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    rawShopigo.Add((
                        ReadString(reader, "DocumentId"),
                        ReadInt(reader, "BranchNo"),
                        ReadDateTime(reader, "Tarih"),
                        ReadString(reader, "Saat"),
                        ReadString(reader, "ReceiptNumber"),
                        ReadInt(reader, "KasaNo"),
                        ReadString(reader, "CashierCodeRaw"),
                        Round(ReadDecimal(reader, "Tutar"))));
                }

                var cashierCodes = rawShopigo.Select(x => x.CashierCodeRaw).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToArray();
                var furpaCashiers = await GetCashierNamesAsync(cashierCodes, cancellationToken);
                var shopigoEmployees = await GetShopigoEmployeeNamesAsync(cashierCodes, cancellationToken);

                foreach (var item in rawShopigo)
                {
                    var cashierCodeInt = int.TryParse(item.CashierCodeRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var cc) ? cc : 0;
                    var cashierName = furpaCashiers.GetValueOrDefault(item.CashierCodeRaw)
                        ?? shopigoEmployees.GetValueOrDefault(item.CashierCodeRaw)
                        ?? string.Empty;
                    var parsedGuid = Guid.TryParse(item.DocId, out var g) ? g : Guid.Empty;

                    rows.Add(new KasaHareketGiderPusulasiRowDto(
                        item.BranchNo,
                        branchNames.GetValueOrDefault(item.BranchNo, string.Empty),
                        item.Tarih,
                        item.Saat,
                        ParseTrailingReceiptNumber(item.ReceiptNumber),
                        item.KasaNo,
                        cashierCodeInt,
                        cashierName,
                        item.Tutar,
                        parsedGuid,
                        "shopigo",
                        "Yeni Kasa",
                        item.DocId,
                        item.ReceiptNumber));
                }

                shopigoIncluded = true;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                shopigoWarning = ShopigoUnavailableWarning;
                logger?.LogWarning(ex, "Shopigo Gider Pusulasi raporu okunamadi.");
            }
        }

        var ordered = rows
            .OrderByDescending(r => r.Tarih)
            .ThenBy(r => r.BranchNo)
            .ThenByDescending(r => r.Saat)
            .ToArray();

        var legacyRows = ordered.Where(r => r.PosSource == "legacy").ToArray();
        var shopigoRows = ordered.Where(r => r.PosSource == "shopigo").ToArray();

        return new KasaHareketGiderPusulasiReportDto(
            startDate,
            endDate,
            request.BranchNo,
            Round(ordered.Sum(r => r.Tutar)),
            ordered.Length,
            ordered,
            Round(legacyRows.Sum(r => r.Tutar)),
            legacyRows.Length,
            Round(shopigoRows.Sum(r => r.Tutar)),
            shopigoRows.Length,
            shopigoIncluded,
            shopigoWarning);
    }

    public Task<KasaHareketGiderPusulasiDetailDto> GetGiderPusulasiDetailAsync(
        Guid faturaGuid,
        CancellationToken cancellationToken) =>
        GetGiderPusulasiDetailAsync(faturaGuid.ToString(), "all", cancellationToken);

    public async Task<KasaHareketGiderPusulasiDetailDto> GetGiderPusulasiDetailAsync(
        string documentId,
        string? source,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(documentId))
        {
            throw new ArgumentException("Geçerli bir belge kimliği belirtilmelidir.", nameof(documentId));
        }

        var normalizedSource = NormalizePosSourceFilter(source);
        var isGuid = Guid.TryParse(documentId.Trim(), out var faturaGuid) && faturaGuid != Guid.Empty;

        if (normalizedSource == "shopigo" || !isGuid)
        {
            return await GetShopigoGiderPusulasiDetailAsync(documentId.Trim(), cancellationToken);
        }

        try
        {
            var legacy = await GetLegacyGiderPusulasiDetailAsync(faturaGuid, cancellationToken);
            return legacy with
            {
                PosSource = "legacy",
                PosSourceName = "Eski Kasa",
                DocumentId = faturaGuid.ToString()
            };
        }
        catch (KeyNotFoundException) when (normalizedSource == "all")
        {
            return await GetShopigoGiderPusulasiDetailAsync(documentId.Trim(), cancellationToken);
        }
    }

    private async Task<KasaHareketGiderPusulasiDetailDto> GetShopigoGiderPusulasiDetailAsync(
        string refundUuid,
        CancellationToken cancellationToken)
    {
        var shopigoCs = GetShopigoConnectionString()
            ?? throw new InvalidOperationException("ShopigoCiroConnection yapılandırılmamış.");

        const string headerSql = """
            SELECT TOP 1
                r.uuid,
                CAST(r.received_at AS DATE) AS Tarih,
                CONVERT(varchar(5), r.received_at, 108) AS Saat,
                COALESCE(TRY_CONVERT(int, NULLIF(LTRIM(RTRIM(r.market_id)), N'')), TRY_CONVERT(int, NULLIF(LTRIM(RTRIM(orig.subeno)), N'')), TRY_CONVERT(int, orig.market_id), 0) AS BranchNo,
                COALESCE(TRY_CONVERT(int, NULLIF(LTRIM(RTRIM(r.workstation_uuid)), N'')), TRY_CONVERT(int, orig.kasano), 0) AS KasaNo,
                LTRIM(RTRIM(ISNULL(r.initiated_by, N''))) AS CashierCode,
                ISNULL(r.receipt_number, N'') AS ReceiptNumber,
                CAST(ISNULL(r.total_refund_amount, 0) AS DECIMAL(19, 2)) AS ToplamTutar
            FROM dbo.sale_refunds AS r WITH (NOLOCK)
            LEFT JOIN dbo.received_sales AS orig WITH (NOLOCK)
                ON orig.uuid = r.sale_uuid
            WHERE r.uuid = @uuid;
            """;

        const string lineSql = """
            SELECT
                ISNULL(ri.inventory_code, N'') AS ProductCode,
                ISNULL(ri.inventory_name, N'') AS ProductName,
                CAST(ISNULL(ri.quantity, 0) AS DECIMAL(19, 3)) AS Quantity,
                CAST(ISNULL(ri.unit_price, 0) AS DECIMAL(19, 2)) AS UnitPrice,
                CAST(ISNULL(ri.total_price, 0) AS DECIMAL(19, 2)) AS LineTotal
            FROM dbo.sale_refund_items AS ri WITH (NOLOCK)
            WHERE ri.refund_uuid = @uuid
              AND ri.deleted_at IS NULL
            ORDER BY ri.id;
            """;

        DateTime tarih = DateTime.MinValue;
        string saat = string.Empty;
        int branchNo = 0;
        int kasaNo = 0;
        string cashierCode = string.Empty;
        string receiptNumber = string.Empty;
        decimal toplamTutar = 0m;
        var rawLines = new List<(string ProductCode, string ProductName, decimal Quantity, decimal UnitPrice, decimal LineTotal)>();

        await using var conn = new SqlConnection(shopigoCs);
        await conn.OpenAsync(cancellationToken);

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = headerSql;
            cmd.CommandTimeout = 60;
            cmd.Parameters.Add("@uuid", SqlDbType.NVarChar, 128).Value = refundUuid;

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                throw new KeyNotFoundException($"Shopigo gider pusulası bulunamadı: {refundUuid}");
            }

            tarih = ReadDateTime(reader, "Tarih");
            saat = ReadString(reader, "Saat");
            branchNo = ReadInt(reader, "BranchNo");
            kasaNo = ReadInt(reader, "KasaNo");
            cashierCode = ReadString(reader, "CashierCode");
            receiptNumber = ReadString(reader, "ReceiptNumber");
            toplamTutar = Round(ReadDecimal(reader, "ToplamTutar"));
        }

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = lineSql;
            cmd.CommandTimeout = 60;
            cmd.Parameters.Add("@uuid", SqlDbType.NVarChar, 128).Value = refundUuid;

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rawLines.Add((
                    ReadString(reader, "ProductCode"),
                    ReadString(reader, "ProductName"),
                    ReadDecimal(reader, "Quantity"),
                    Round(ReadDecimal(reader, "UnitPrice")),
                    Round(ReadDecimal(reader, "LineTotal"))));
            }
        }

        var productCodes = rawLines.Select(l => l.ProductCode).Where(c => !string.IsNullOrWhiteSpace(c)).Distinct().ToArray();
        var barcodeByCode = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (productCodes.Length > 0)
        {
            var barRows = await mikroDbContext.BARKOD_TANIMLARIs
                .AsNoTracking()
                .Where(b => productCodes.Contains(b.bar_stokkodu))
                .Select(b => new { b.bar_stokkodu, b.bar_kodu })
                .ToArrayAsync(cancellationToken);

            foreach (var br in barRows)
            {
                if (!string.IsNullOrWhiteSpace(br.bar_stokkodu) && !string.IsNullOrWhiteSpace(br.bar_kodu))
                {
                    barcodeByCode.TryAdd(br.bar_stokkodu, br.bar_kodu);
                }
            }
        }

        var lines = rawLines.Select(l => new KasaHareketGiderPusulasiLineDto(
            l.ProductCode,
            barcodeByCode.GetValueOrDefault(l.ProductCode, string.Empty),
            l.ProductName,
            l.Quantity,
            l.UnitPrice,
            l.LineTotal)).ToArray();

        var depo = await mikroDbContext.DEPOLARs.AsNoTracking().FirstOrDefaultAsync(d => d.dep_no == branchNo, cancellationToken);
        var furpaCashiers = await GetCashierNamesAsync([cashierCode], cancellationToken);
        var shopigoEmployees = await GetShopigoEmployeeNamesAsync([cashierCode], cancellationToken);
        var cashierName = furpaCashiers.GetValueOrDefault(cashierCode)
            ?? shopigoEmployees.GetValueOrDefault(cashierCode)
            ?? cashierCode;

        return new KasaHareketGiderPusulasiDetailDto(
            Guid.TryParse(refundUuid, out var parsed) ? parsed : Guid.Empty,
            tarih,
            saat,
            branchNo,
            depo?.dep_adi ?? string.Empty,
            kasaNo,
            cashierName,
            toplamTutar,
            lines,
            "shopigo",
            "Yeni Kasa",
            refundUuid,
            receiptNumber);
    }

    // =========================================================================
    // 5. EK RAPOR: FATURA KDV KONTROLU (Eski Kasa + Yeni Kasa Shopigo)
    // =========================================================================
    public async Task<KasaHareketVatMismatchReportDto> GetVatMismatchReportAsync(
        KasaHareketVatMismatchReportRequest request,
        CancellationToken cancellationToken)
    {
        var (startDate, endDate) = NormalizeDateRange(request.StartDate, request.EndDate);
        if ((endDate - startDate).TotalDays > 31)
        {
            throw new ArgumentException("KDV uyumsuzluk raporu en fazla 32 gunluk tarih araliginda alinabilir.");
        }

        if (request.BranchNo is <= 0)
        {
            throw new ArgumentException("Sube numarasi sifirdan buyuk olmalidir.", nameof(request.BranchNo));
        }

        var sourceFilter = NormalizePosSourceFilter(request.Source);
        var allRows = new List<KasaHareketVatMismatchRowDto>();

        if (sourceFilter is "all" or "legacy")
        {
            var legacy = await GetLegacyVatMismatchReportAsync(request, cancellationToken);
            allRows.AddRange(legacy.Rows.Select(r => r with
            {
                PosSource = "legacy",
                PosSourceName = "Eski Kasa",
                DocumentId = r.InvoiceId.ToString()
            }));
        }

        var shopigoCs = GetShopigoConnectionString();
        if ((sourceFilter is "all" or "shopigo") && shopigoCs is not null)
        {
            const string shopigoSql = """
                SELECT
                    s.uuid AS DocumentId,
                    CAST(s.received_at AS DATE) AS BusinessDate,
                    TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) AS BranchNo,
                    TRY_CONVERT(int, s.kasano) AS CashRegisterNo,
                    ISNULL(s.receipt_number, N'') AS ReceiptNumber,
                    ISNULL(NULLIF(LTRIM(RTRIM(s.carikod)), N''), ISNULL(s.customer, N'')) AS CustomerCurrentCode,
                    CONVERT(bit, CASE WHEN ISNULL(s.mikroya_aktarildi, 0) = 1 THEN 1 ELSE 0 END) AS TransferredToMikro,
                    SUM(CASE WHEN i.perakende_vergi_orani = 8 THEN CONVERT(bigint, 1) ELSE CONVERT(bigint, 0) END) AS Vat8LineCount,
                    SUM(CASE WHEN i.perakende_vergi_orani = 18 THEN CONVERT(bigint, 1) ELSE CONVERT(bigint, 0) END) AS Vat18LineCount,
                    SUM(CONVERT(decimal(19, 4), ISNULL(i.total_price, 0))) AS GrossAmount,
                    SUM(CONVERT(decimal(19, 4), ISNULL(i.total_price, 0) - ISNULL(i.kdv_matrah, 0))) AS CurrentVatAmount,
                    SUM(CONVERT(decimal(19, 4),
                        ROUND(
                            ISNULL(i.total_price, 0)
                            - ROUND(
                                ISNULL(i.total_price, 0)
                                / CASE WHEN i.perakende_vergi_orani = 18 THEN 1.20 ELSE 1.10 END,
                                2),
                            2))) AS ExpectedVatAmount
                FROM dbo.sale_items AS i WITH (NOLOCK)
                INNER JOIN dbo.received_sales AS s WITH (NOLOCK)
                    ON s.uuid = i.sale_uuid
                WHERE i.deleted_at IS NULL
                  AND i.perakende_vergi_orani IN (8, 18)
                  AND s.deleted_at IS NULL
                  AND s.status = N'4'
                  AND s.received_at >= @startDate
                  AND s.received_at < @endExclusive
                  AND s.received_at >= @vatRateChangeDate
                  AND (@branchNo IS NULL OR TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) = @branchNo)
                  AND (@transferredToMikro IS NULL OR CASE WHEN ISNULL(s.mikroya_aktarildi, 0) = 1 THEN 1 ELSE 0 END = @transferredToMikro)
                GROUP BY
                    s.uuid,
                    CAST(s.received_at AS DATE),
                    TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)),
                    TRY_CONVERT(int, s.kasano),
                    ISNULL(s.receipt_number, N''),
                    ISNULL(NULLIF(LTRIM(RTRIM(s.carikod)), N''), ISNULL(s.customer, N'')),
                    CASE WHEN ISNULL(s.mikroya_aktarildi, 0) = 1 THEN 1 ELSE 0 END
                OPTION (RECOMPILE);
                """;

            try
            {
                var shopigoRaw = new List<(string DocId, DateTime Date, int BranchNo, int CashRegNo, string ReceiptNo, string CustomerCode, bool Transferred, long Vat8, long Vat18, decimal Gross, decimal CurVat, decimal ExpVat)>();
                await using var conn = new SqlConnection(shopigoCs);
                await conn.OpenAsync(cancellationToken);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = shopigoSql;
                cmd.CommandTimeout = GetShopigoTimeoutSeconds();
                cmd.Parameters.Add("@startDate", SqlDbType.DateTime2).Value = startDate;
                cmd.Parameters.Add("@endExclusive", SqlDbType.DateTime2).Value = endDate.AddDays(1);
                cmd.Parameters.Add("@vatRateChangeDate", SqlDbType.DateTime2).Value = VatRateChangeDate;
                cmd.Parameters.Add("@branchNo", SqlDbType.Int).Value = (object?)request.BranchNo ?? DBNull.Value;
                cmd.Parameters.Add("@transferredToMikro", SqlDbType.Int).Value = request.TransferredToMikro.HasValue
                    ? (request.TransferredToMikro.Value ? 1 : 0)
                    : DBNull.Value;

                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    shopigoRaw.Add((
                        ReadString(reader, "DocumentId"),
                        ReadDateTime(reader, "BusinessDate"),
                        ReadInt(reader, "BranchNo"),
                        ReadInt(reader, "CashRegisterNo"),
                        ReadString(reader, "ReceiptNumber"),
                        ReadString(reader, "CustomerCurrentCode"),
                        ReadInt(reader, "TransferredToMikro") == 1,
                        ReadInt64(reader, "Vat8LineCount"),
                        ReadInt64(reader, "Vat18LineCount"),
                        ReadDecimal(reader, "GrossAmount"),
                        ReadDecimal(reader, "CurrentVatAmount"),
                        ReadDecimal(reader, "ExpectedVatAmount")));
                }

                if (shopigoRaw.Count > 0)
                {
                    var bNames = await GetBranchNamesAsync(shopigoRaw.Select(x => x.BranchNo), cancellationToken);
                    foreach (var r in shopigoRaw)
                    {
                        var curVat = Round(r.CurVat);
                        var expVat = Round(r.ExpVat);
                        allRows.Add(new KasaHareketVatMismatchRowDto(
                            Guid.TryParse(r.DocId, out var g) ? g : Guid.Empty,
                            r.Date,
                            r.BranchNo,
                            bNames.GetValueOrDefault(r.BranchNo, string.Empty),
                            r.CashRegNo,
                            ParseTrailingReceiptNumber(r.ReceiptNo),
                            string.Empty,
                            r.CustomerCode,
                            r.Transferred,
                            r.Vat8,
                            r.Vat18,
                            Round(r.Gross),
                            curVat,
                            expVat,
                            Round(expVat - curVat),
                            "shopigo",
                            "Yeni Kasa",
                            r.DocId));
                    }
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger?.LogWarning(ex, "Shopigo KDV uyumsuzluk kontrolu okunamadi.");
            }
        }

        var ordered = allRows
            .OrderBy(r => r.Date)
            .ThenBy(r => r.BranchNo)
            .ThenBy(r => r.CashRegisterNo)
            .ThenBy(r => r.ReceiptNo)
            .ToArray();

        var summary = new KasaHareketVatMismatchSummaryDto(
            ordered.Length,
            ordered.Count(r => r.TransferredToMikro),
            ordered.Count(r => !r.TransferredToMikro),
            ordered.Sum(r => r.Vat8LineCount + r.Vat18LineCount),
            Round(ordered.Sum(r => r.GrossAmount)),
            Round(ordered.Sum(r => r.CurrentVatAmount)),
            Round(ordered.Sum(r => r.ExpectedVatAmount)),
            Round(ordered.Sum(r => r.VatDifference)));

        return new KasaHareketVatMismatchReportDto(
            startDate,
            endDate,
            request.BranchNo,
            request.TransferredToMikro,
            DateTime.UtcNow,
            summary,
            ordered);
    }

    // =========================================================================
    // 6. EK RAPOR: TRENDYOL SATISLARI (Yeni Kasa Shopigo + Eski Kasa + Mikro ONL)
    // =========================================================================
    public async Task<KasaHareketTrendyolReportDto> GetTrendyolReportAsync(
        KasaHareketTrendyolRequest request,
        CancellationToken cancellationToken)
    {
        ValidateDate(request.Date, nameof(request.Date));
        var startDate = request.Date.Date;
        var endDate = (request.EndDate ?? request.Date).Date;
        if (startDate > endDate)
        {
            throw new ArgumentException("Başlangıç tarihi bitiş tarihinden büyük olamaz.");
        }

        var endExclusive = endDate.AddDays(1);
        var sourceFilter = NormalizePosSourceFilter(request.Source);

        var branchNames = await mikroDbContext.DEPOLARs
            .AsNoTracking()
            .Where(d => d.dep_no.HasValue && d.dep_no.Value > 100)
            .ToDictionaryAsync(d => d.dep_no!.Value, d => d.dep_adi ?? string.Empty, cancellationToken);

        var rows = new List<KasaHareketTrendyolRowDto>();

        // 1) Eski Kasa Trendyol (MusteriCariKodu = 8590921777 veya 111111)
        if (sourceFilter is "all" or "legacy")
        {
            const string legacySql = """
                SELECT
                    p.Sube AS SubeNo,
                    CAST(p.Tarih AS DATE) AS Tarih,
                    CONVERT(varchar(5), p.Saat, 108) AS Saat,
                    ISNULL(p.FisNo, 0) AS FisNo,
                    ISNULL(p.KasaNo, 0) AS KasaNo,
                    ISNULL(k.CashierName, '') AS CashierName,
                    ISNULL(p.MusteriCariKodu, '') AS CustomerCode,
                    CONVERT(bit, CASE WHEN ISNULL(p.MikroAktarimDurumu, 0) = 1 THEN 1 ELSE 0 END) AS TransferredToMikro,
                    CAST(p.FaturaGuid AS nvarchar(64)) AS DocumentId,
                    SUM(ISNULL(p.Toplam, 0) + ISNULL(p.ToplamKdv, 0)) AS Tutar
                FROM dbo.PosFaturas AS p WITH (NOLOCK)
                LEFT JOIN dbo.Cashiers AS k WITH (NOLOCK) ON k.CashierCode = p.KullaniciKodu
                WHERE p.MusteriCariKodu IN (N'8590921777', N'111111')
                  AND p.Tarih >= @startDate
                  AND p.Tarih < @endExclusive
                  AND (@branchNo IS NULL OR p.Sube = @branchNo)
                GROUP BY p.Sube, CAST(p.Tarih AS DATE), p.Saat, p.FisNo, p.KasaNo, k.CashierName, p.MusteriCariKodu, p.MikroAktarimDurumu, p.FaturaGuid
                ORDER BY Tarih DESC, p.Sube, p.KasaNo, p.FisNo;
                """;

            var legacyRows = await ExecuteReaderAsync(
                furpaDbContext.Database.GetDbConnection(),
                legacySql,
                command =>
                {
                    AddParameter(command, "@startDate", startDate);
                    AddParameter(command, "@endExclusive", endExclusive);
                    AddParameter(command, "@branchNo", request.BranchNo);
                },
                reader =>
                {
                    var branchNo = ReadInt(reader, "SubeNo");
                    return new KasaHareketTrendyolRowDto(
                        branchNo,
                        branchNames.GetValueOrDefault(branchNo, string.Empty),
                        ReadDateTime(reader, "Tarih"),
                        ReadInt(reader, "FisNo"),
                        ReadInt(reader, "KasaNo"),
                        ReadString(reader, "CashierName"),
                        Round(ReadDecimal(reader, "Tutar")),
                        "legacy",
                        "Eski Kasa",
                        ReadString(reader, "Saat"),
                        null,
                        ReadString(reader, "CustomerCode"),
                        ReadInt(reader, "TransferredToMikro") == 1,
                        ReadString(reader, "DocumentId"));
                },
                cancellationToken);

            rows.AddRange(legacyRows);
        }

        // 2) Yeni Kasa (Shopigo) Trendyol (payment_method = 14 veya customer = 111111 / carikod = 111111, 8590921777)
        var shopigoIncluded = false;
        string? shopigoWarning = null;
        var shopigoCs = GetShopigoConnectionString();
        if ((sourceFilter is "all" or "shopigo" or "trendyol") && shopigoCs is not null)
        {
            const string shopigoSql = """
                SELECT
                    s.id AS SaleId,
                    s.uuid AS DocumentId,
                    TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) AS BranchNo,
                    CAST(s.received_at AS DATE) AS Tarih,
                    CONVERT(varchar(5), s.received_at, 108) AS Saat,
                    ISNULL(s.receipt_number, N'') AS ReceiptNumber,
                    TRY_CONVERT(int, s.kasano) AS KasaNo,
                    LTRIM(RTRIM(ISNULL(s.initiated_by, N''))) AS CashierCodeRaw,
                    ISNULL(NULLIF(LTRIM(RTRIM(s.OrderNo)), N''), ISNULL(s.InvoiceNo, N'')) AS OrderNo,
                    ISNULL(NULLIF(LTRIM(RTRIM(s.customer)), N''), ISNULL(s.carikod, N'')) AS CustomerCode,
                    CONVERT(bit, CASE WHEN ISNULL(s.mikroya_aktarildi, 0) = 1 THEN 1 ELSE 0 END) AS TransferredToMikro,
                    CAST(ISNULL(s.total_price, 0) AS DECIMAL(19, 2)) AS Tutar
                FROM dbo.received_sales AS s WITH (NOLOCK)
                WHERE s.deleted_at IS NULL
                  AND s.status = N'4'
                  AND s.received_at >= @startDate
                  AND s.received_at < @endExclusive
                  AND (@branchNo IS NULL OR TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) = @branchNo)
                  AND (
                        LTRIM(RTRIM(ISNULL(s.customer, N''))) = N'111111'
                     OR LTRIM(RTRIM(ISNULL(s.carikod, N''))) IN (N'111111', N'8590921777')
                     OR EXISTS (
                            SELECT 1
                            FROM dbo.payments AS p WITH (NOLOCK)
                            WHERE p.sale_uuid = s.uuid
                              AND p.deleted_at IS NULL
                              AND ISNULL(p.refunded, 0) = 0
                              AND LTRIM(RTRIM(ISNULL(p.payment_method, N''))) = N'14'
                        )
                  )
                ORDER BY s.received_at DESC
                OPTION (RECOMPILE);
                """;

            try
            {
                var rawShopigo = new List<(string DocId, int BranchNo, DateTime Tarih, string Saat, string ReceiptNo, int KasaNo, string CashierCodeRaw, string OrderNo, string CustomerCode, bool Transferred, decimal Tutar)>();
                await using var conn = new SqlConnection(shopigoCs);
                await conn.OpenAsync(cancellationToken);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = shopigoSql;
                cmd.CommandTimeout = GetShopigoTimeoutSeconds();
                cmd.Parameters.Add("@startDate", SqlDbType.DateTime2).Value = startDate;
                cmd.Parameters.Add("@endExclusive", SqlDbType.DateTime2).Value = endExclusive;
                cmd.Parameters.Add("@branchNo", SqlDbType.Int).Value = (object?)request.BranchNo ?? DBNull.Value;

                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    rawShopigo.Add((
                        ReadString(reader, "DocumentId"),
                        ReadInt(reader, "BranchNo"),
                        ReadDateTime(reader, "Tarih"),
                        ReadString(reader, "Saat"),
                        ReadString(reader, "ReceiptNumber"),
                        ReadInt(reader, "KasaNo"),
                        ReadString(reader, "CashierCodeRaw"),
                        ReadString(reader, "OrderNo"),
                        ReadString(reader, "CustomerCode"),
                        ReadInt(reader, "TransferredToMikro") == 1,
                        Round(ReadDecimal(reader, "Tutar"))));
                }

                var cashierCodes = rawShopigo.Select(x => x.CashierCodeRaw).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToArray();
                var furpaCashiers = await GetCashierNamesAsync(cashierCodes, cancellationToken);
                var shopigoEmployees = await GetShopigoEmployeeNamesAsync(cashierCodes, cancellationToken);

                foreach (var item in rawShopigo)
                {
                    var cashierName = furpaCashiers.GetValueOrDefault(item.CashierCodeRaw)
                        ?? shopigoEmployees.GetValueOrDefault(item.CashierCodeRaw)
                        ?? item.CashierCodeRaw;

                    rows.Add(new KasaHareketTrendyolRowDto(
                        item.BranchNo,
                        branchNames.GetValueOrDefault(item.BranchNo, string.Empty),
                        item.Tarih,
                        ParseTrailingReceiptNumber(item.ReceiptNo),
                        item.KasaNo,
                        cashierName,
                        item.Tutar,
                        "shopigo",
                        "Yeni Kasa",
                        item.Saat,
                        item.OrderNo,
                        item.CustomerCode,
                        item.Transferred,
                        item.DocId));
                }

                shopigoIncluded = true;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                shopigoWarning = ShopigoUnavailableWarning;
                logger?.LogWarning(ex, "Shopigo Trendyol raporu okunamadi.");
            }
        }

        // 3) Mikro ONL% aktarım özeti (kontrol için)
        decimal mikroOnlTotal = 0m;
        int mikroOnlCount = 0;
        const string mikroOnlSql = """
            SELECT
                COUNT(DISTINCT sth_evrakno_seri + N'/' + CONVERT(nvarchar(20), sth_evrakno_sira)) AS EvrakSayisi,
                CAST(ISNULL(SUM(
                    ISNULL(sth_tutar, 0)
                  - ISNULL(sth_iskonto1, 0)
                  - ISNULL(sth_iskonto2, 0)
                  - ISNULL(sth_iskonto3, 0)
                  - ISNULL(sth_iskonto4, 0)
                  - ISNULL(sth_iskonto5, 0)
                  - ISNULL(sth_iskonto6, 0)
                  + ISNULL(sth_vergi, 0)
                ), 0) AS DECIMAL(19, 2)) AS Tutar
            FROM dbo.STOK_HAREKETLERI WITH (READUNCOMMITTED)
            WHERE sth_tarih >= @startDate
              AND sth_tarih < @endExclusive
              AND sth_evrakno_seri LIKE 'ONL%'
              AND sth_tip = 1
              AND (@branchNo IS NULL OR sth_cikis_depo_no = @branchNo);
            """;

        var mikroOnlRows = await ExecuteReaderAsync(
            mikroDbContext.Database.GetDbConnection(),
            mikroOnlSql,
            command =>
            {
                AddParameter(command, "@startDate", startDate);
                AddParameter(command, "@endExclusive", endExclusive);
                AddParameter(command, "@branchNo", request.BranchNo);
            },
            reader => (Count: ReadInt(reader, "EvrakSayisi"), Amount: Round(ReadDecimal(reader, "Tutar"))),
            cancellationToken);

        if (mikroOnlRows.Count > 0)
        {
            mikroOnlCount = mikroOnlRows.First().Count;
            mikroOnlTotal = mikroOnlRows.First().Amount;
        }

        var ordered = rows
            .OrderByDescending(r => r.Tarih)
            .ThenByDescending(r => r.Saat ?? string.Empty)
            .ThenBy(r => r.BranchNo)
            .ThenBy(r => r.KasaNo)
            .ToArray();

        var legacyItems = ordered.Where(r => r.PosSource == "legacy").ToArray();
        var shopigoItems = ordered.Where(r => r.PosSource == "shopigo").ToArray();

        return new KasaHareketTrendyolReportDto(
            startDate,
            request.BranchNo,
            Round(ordered.Sum(r => r.Tutar)),
            ordered.Length,
            ordered,
            endDate,
            Round(legacyItems.Sum(r => r.Tutar)),
            legacyItems.Length,
            Round(shopigoItems.Sum(r => r.Tutar)),
            shopigoItems.Length,
            mikroOnlTotal,
            mikroOnlCount,
            shopigoIncluded,
            shopigoWarning);
    }

    // =========================================================================
    // 7. EK RAPOR: NAKIT RAPORU (Mikro Icmal + Eski Kasa POS Nakit + Yeni Kasa Shopigo Nakit)
    // =========================================================================
    public async Task<KasaHareketNakitReportDto> GetNakitReportAsync(
        KasaHareketNakitRequest request,
        CancellationToken cancellationToken)
    {
        ValidateDate(request.Date, nameof(request.Date));
        var businessDate = request.Date.Date;
        var nextDate = businessDate.AddDays(1);
        var sourceFilter = NormalizePosSourceFilter(request.Source);

        var branchNames = await mikroDbContext.DEPOLARs
            .AsNoTracking()
            .Where(d => d.dep_no.HasValue && d.dep_no.Value > 100)
            .ToDictionaryAsync(d => d.dep_no!.Value, d => d.dep_adi ?? string.Empty, cancellationToken);

        // 1) Mikro İcmal Nakit (deduplicated)
        const string summarySql = """
            WITH DistinctCash AS (
                SELECT DISTINCT
                    s.BranchNo,
                    s.CashNo,
                    s.DocumentSerie,
                    s.DocumentOrderNo,
                    s.Amount,
                    ISNULL(s.Description, N'Nakit Toplam') AS Description
                FROM dbo.Summaries AS s WITH (READUNCOMMITTED)
                WHERE s.SummaryDate >= @date
                  AND s.SummaryDate < @nextDate
                  AND (s.PaymentTypeID = 500 OR s.Description = N'Nakit Toplam')
                  AND s.BranchNo > 100
                  AND (@branchNo IS NULL OR s.BranchNo = @branchNo)
            )
            SELECT
                BranchNo,
                SUM(ISNULL(Amount, 0)) AS NakitTutar,
                MAX(Description) AS Description
            FROM DistinctCash
            GROUP BY BranchNo
            ORDER BY BranchNo;
            """;

        var icmalByBranch = (await ExecuteReaderAsync(
            mikroDbContext.Database.GetDbConnection(),
            summarySql,
            command =>
            {
                AddParameter(command, "@date", businessDate);
                AddParameter(command, "@nextDate", nextDate);
                AddParameter(command, "@branchNo", request.BranchNo);
            },
            reader => (
                BranchNo: ReadInt(reader, "BranchNo"),
                Amount: Round(ReadDecimal(reader, "NakitTutar")),
                Description: ReadString(reader, "Description")),
            cancellationToken)).ToDictionary(x => x.BranchNo);

        // 2) Eski Kasa POS Nakit (OdemeTipi = 1)
        const string legacyCashSql = """
            SELECT
                TRY_CONVERT(int, Sube) AS BranchNo,
                SUM(ISNULL(Tutar, 0)) AS CashAmount
            FROM dbo.PosFaturaOdemes WITH (NOLOCK)
            WHERE Tarih >= @date
              AND Tarih < @nextDate
              AND ISNULL(OdemeTipi, 0) = 1
              AND TRY_CONVERT(int, Sube) > 100
              AND (@branchNo IS NULL OR TRY_CONVERT(int, Sube) = @branchNo)
            GROUP BY TRY_CONVERT(int, Sube);
            """;

        var legacyCashByBranch = (await ExecuteReaderAsync(
            furpaDbContext.Database.GetDbConnection(),
            legacyCashSql,
            command =>
            {
                AddParameter(command, "@date", businessDate);
                AddParameter(command, "@nextDate", nextDate);
                AddParameter(command, "@branchNo", request.BranchNo);
            },
            reader => (BranchNo: ReadInt(reader, "BranchNo"), Amount: Round(ReadDecimal(reader, "CashAmount"))),
            cancellationToken)).ToDictionary(x => x.BranchNo, x => x.Amount);

        // 3) Yeni Kasa (Shopigo) Nakit (payment_method = 1)
        var shopigoCashByBranch = new Dictionary<int, decimal>();
        var shopigoIncluded = false;
        string? shopigoWarning = null;
        var shopigoCs = GetShopigoConnectionString();
        if (shopigoCs is not null)
        {
            const string shopigoCashSql = """
                SELECT
                    TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) AS BranchNo,
                    CAST(SUM(CAST(ISNULL(p.amount, 0) AS DECIMAL(19, 4))) AS DECIMAL(19, 2)) AS CashAmount
                FROM dbo.payments AS p WITH (NOLOCK)
                INNER JOIN dbo.received_sales AS s WITH (NOLOCK)
                    ON s.uuid = p.sale_uuid
                WHERE p.deleted_at IS NULL
                  AND ISNULL(p.refunded, 0) = 0
                  AND LTRIM(RTRIM(ISNULL(p.payment_method, N''))) = N'1'
                  AND s.deleted_at IS NULL
                  AND s.status = N'4'
                  AND s.received_at >= @date
                  AND s.received_at < @nextDate
                  AND (@branchNo IS NULL OR TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) = @branchNo)
                GROUP BY TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id));
                """;

            try
            {
                await using var conn = new SqlConnection(shopigoCs);
                await conn.OpenAsync(cancellationToken);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = shopigoCashSql;
                cmd.CommandTimeout = GetShopigoTimeoutSeconds();
                cmd.Parameters.Add("@date", SqlDbType.DateTime2).Value = businessDate;
                cmd.Parameters.Add("@nextDate", SqlDbType.DateTime2).Value = nextDate;
                cmd.Parameters.Add("@branchNo", SqlDbType.Int).Value = (object?)request.BranchNo ?? DBNull.Value;

                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    var b = ReadInt(reader, "BranchNo");
                    if (b > 100)
                    {
                        shopigoCashByBranch[b] = Round(ReadDecimal(reader, "CashAmount"));
                    }
                }

                shopigoIncluded = true;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                shopigoWarning = ShopigoUnavailableWarning;
                logger?.LogWarning(ex, "Shopigo Nakit raporu okunamadi.");
            }
        }

        var allBranches = icmalByBranch.Keys
            .Concat(legacyCashByBranch.Keys)
            .Concat(shopigoCashByBranch.Keys)
            .Where(b => b > 100)
            .Distinct()
            .OrderBy(b => b)
            .ToArray();

        var rows = new List<KasaHareketNakitRowDto>();
        foreach (var branchNo in allBranches)
        {
            icmalByBranch.TryGetValue(branchNo, out var icmal);
            var legacyCash = legacyCashByBranch.GetValueOrDefault(branchNo);
            var shopigoCash = shopigoCashByBranch.GetValueOrDefault(branchNo);
            var totalPosCash = Round(legacyCash + shopigoCash);
            var icmalCash = icmal.Amount;
            var diff = Round(icmalCash - totalPosCash);
            var (posSource, posSourceName) = ResolveCombinedSource(legacyCash != 0m, shopigoCash != 0m);

            if (sourceFilter == "legacy" && legacyCash == 0m)
            {
                continue;
            }

            if (sourceFilter == "shopigo" && shopigoCash == 0m)
            {
                continue;
            }

            rows.Add(new KasaHareketNakitRowDto(
                branchNo,
                branchNames.GetValueOrDefault(branchNo, string.Empty),
                icmalCash,
                string.IsNullOrWhiteSpace(icmal.Description) ? "Nakit Toplam" : icmal.Description,
                legacyCash,
                shopigoCash,
                totalPosCash,
                diff,
                posSource,
                posSourceName));
        }

        return new KasaHareketNakitReportDto(
            businessDate,
            Round(rows.Sum(r => r.NakitTutar)),
            rows.Count,
            rows,
            request.BranchNo,
            Round(rows.Sum(r => r.LegacyCashAmount)),
            Round(rows.Sum(r => r.ShopigoCashAmount)),
            Round(rows.Sum(r => r.TotalPosCashAmount)),
            Round(rows.Sum(r => r.DifferenceAmount)),
            shopigoIncluded,
            shopigoWarning);
    }

    // =========================================================================
    // 8. ANA SEKME: RAPOR (Eski Kasa + Yeni Kasa Shopigo + Trendyol)
    // =========================================================================
    public async Task<IReadOnlyCollection<KasaHareketReportRowDto>> GetReportAsync(
        KasaHareketReportRequest request,
        CancellationToken cancellationToken)
    {
        ValidateDate(request.Date, nameof(request.Date));
        var businessDate = request.Date.Date;
        var nextDate = businessDate.AddDays(1);
        var sourceFilter = NormalizePosSourceFilter(request.Source);

        var legacyRows = sourceFilter is "all" or "legacy" or "trendyol"
            ? await GetLegacyReportRowsAsync(request, cancellationToken)
            : [];

        IReadOnlyCollection<KasaHareketReportRowDto> shopigoRows = [];
        if (sourceFilter is "all" or "shopigo" or "trendyol")
        {
            var (sRows, _, _) = await GetShopigoReportRowsAsync(request, cancellationToken);
            shopigoRows = sRows;
        }

        // Trendyol per (BranchNo, CashRegisterNo)
        var trendyolByKey = new Dictionary<(int BranchNo, int CashRegisterNo), decimal>();

        const string legacyTrendyolSql = """
            SELECT
                TRY_CONVERT(int, Sube) AS BranchNo,
                TRY_CONVERT(int, KasaNo) AS CashRegisterNo,
                SUM(ISNULL(Toplam, 0) + ISNULL(ToplamKdv, 0)) AS TrendyolAmount
            FROM dbo.PosFaturas WITH (NOLOCK)
            WHERE Tarih >= @date
              AND Tarih < @nextDate
              AND MusteriCariKodu IN (N'8590921777', N'111111')
              AND (@branchNo IS NULL OR TRY_CONVERT(int, Sube) = @branchNo)
              AND (@cashRegisterNo IS NULL OR TRY_CONVERT(int, KasaNo) = @cashRegisterNo)
            GROUP BY TRY_CONVERT(int, Sube), TRY_CONVERT(int, KasaNo);
            """;

        if (sourceFilter is "all" or "legacy" or "trendyol")
        {
            var legTr = await ExecuteReaderAsync(
                furpaDbContext.Database.GetDbConnection(),
                legacyTrendyolSql,
                command =>
                {
                    AddParameter(command, "@date", businessDate);
                    AddParameter(command, "@nextDate", nextDate);
                    AddParameter(command, "@branchNo", request.BranchNo);
                    AddParameter(command, "@cashRegisterNo", request.CashRegisterNo);
                },
                reader => (BranchNo: ReadInt(reader, "BranchNo"), CashRegisterNo: ReadInt(reader, "CashRegisterNo"), Amount: Round(ReadDecimal(reader, "TrendyolAmount"))),
                cancellationToken);

            foreach (var item in legTr)
            {
                trendyolByKey[(item.BranchNo, item.CashRegisterNo)] =
                    Round(trendyolByKey.GetValueOrDefault((item.BranchNo, item.CashRegisterNo)) + item.Amount);
            }
        }

        var shopigoCs = GetShopigoConnectionString();
        if ((sourceFilter is "all" or "shopigo" or "trendyol") && shopigoCs is not null)
        {
            const string shopigoTrendyolSql = """
                SELECT
                    TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) AS BranchNo,
                    TRY_CONVERT(int, s.kasano) AS CashRegisterNo,
                    CAST(SUM(CAST(ISNULL(s.total_price, 0) AS DECIMAL(19, 4))) AS DECIMAL(19, 2)) AS TrendyolAmount
                FROM dbo.received_sales AS s WITH (NOLOCK)
                WHERE s.deleted_at IS NULL
                  AND s.status = N'4'
                  AND s.received_at >= @date
                  AND s.received_at < @nextDate
                  AND (@branchNo IS NULL OR TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) = @branchNo)
                  AND (@cashRegisterNo IS NULL OR TRY_CONVERT(int, s.kasano) = @cashRegisterNo)
                  AND (
                        LTRIM(RTRIM(ISNULL(s.customer, N''))) = N'111111'
                     OR LTRIM(RTRIM(ISNULL(s.carikod, N''))) IN (N'111111', N'8590921777')
                     OR EXISTS (
                            SELECT 1
                            FROM dbo.payments AS p WITH (NOLOCK)
                            WHERE p.sale_uuid = s.uuid
                              AND p.deleted_at IS NULL
                              AND ISNULL(p.refunded, 0) = 0
                              AND LTRIM(RTRIM(ISNULL(p.payment_method, N''))) = N'14'
                        )
                  )
                GROUP BY
                    TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)),
                    TRY_CONVERT(int, s.kasano);
                """;

            try
            {
                await using var conn = new SqlConnection(shopigoCs);
                await conn.OpenAsync(cancellationToken);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = shopigoTrendyolSql;
                cmd.CommandTimeout = GetShopigoTimeoutSeconds();
                cmd.Parameters.Add("@date", SqlDbType.DateTime2).Value = businessDate;
                cmd.Parameters.Add("@nextDate", SqlDbType.DateTime2).Value = nextDate;
                cmd.Parameters.Add("@branchNo", SqlDbType.Int).Value = (object?)request.BranchNo ?? DBNull.Value;
                cmd.Parameters.Add("@cashRegisterNo", SqlDbType.Int).Value = (object?)request.CashRegisterNo ?? DBNull.Value;

                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    var key = (ReadInt(reader, "BranchNo"), ReadInt(reader, "CashRegisterNo"));
                    trendyolByKey[key] = Round(trendyolByKey.GetValueOrDefault(key) + ReadDecimal(reader, "TrendyolAmount"));
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger?.LogWarning(ex, "Rapor sekmesi Shopigo Trendyol tutarlari okunamadi.");
            }
        }

        var merged = MergePosReportRows(businessDate, legacyRows, shopigoRows);
        var branchNames = await GetBranchNamesAsync(merged.Keys.Select(k => k.BranchNo), cancellationToken);

        var result = merged.Values
            .Select(m =>
            {
                var trAmount = trendyolByKey.GetValueOrDefault((m.BranchNo, m.CashRegisterNo));
                var posLabel = m.PosSource switch
                {
                    "mixed" => "Eski + Yeni",
                    "shopigo" => "Yeni Kasa",
                    _ => "Eski Kasa"
                };
                return new KasaHareketReportRowDto(
                    m.Date,
                    m.BranchNo,
                    ResolveBranchName(m.BranchNo, m.BranchName, branchNames),
                    m.CashRegisterNo,
                    m.NetAmount,
                    m.Expense,
                    m.CheckAmount,
                    m.Difference,
                    m.PosSource,
                    posLabel,
                    trAmount);
            })
            .Where(r => sourceFilter != "trendyol" || r.TrendyolAmount > 0m)
            .OrderBy(r => r.BranchNo)
            .ThenBy(r => r.CashRegisterNo)
            .ToArray();

        return result;
    }

    public async Task<KasaHareketReportSummaryDto> GetReportSummaryAsync(
        KasaHareketReportRequest request,
        CancellationToken cancellationToken)
    {
        var rows = await GetReportAsync(request, cancellationToken);

        return new KasaHareketReportSummaryDto(
            request.Date.Date,
            request.BranchNo,
            request.CashRegisterNo,
            rows.Count,
            Round(rows.Sum(row => row.NetAmount)),
            Round(rows.Sum(row => row.Expense)),
            Round(rows.Sum(row => row.CheckAmount)),
            Round(rows.Sum(row => row.Difference)),
            Round(rows.Sum(row => row.TrendyolAmount)),
            Round(rows.Where(row => row.PosSource == "legacy").Sum(row => row.NetAmount)),
            Round(rows.Where(row => row.PosSource == "shopigo").Sum(row => row.NetAmount)));
    }

    // =========================================================================
    // 9. ANA SEKME: GUNLUK SATIS-IADE (Eski Kasa + Yeni Kasa Shopigo + Trendyol)
    // =========================================================================
    public async Task<IReadOnlyCollection<KasaHareketDailySalesRefundReportRowDto>> GetDailySalesRefundReportAsync(
        KasaHareketDailySalesRefundReportRequest request,
        CancellationToken cancellationToken)
    {
        var startDate = request.StartDate.Date;
        var endDate = request.EndDate.Date;
        if (startDate >= endDate)
        {
            throw new ArgumentException("Bitis tarihi, baslangic tarihinden sonra olmalidir.", nameof(request));
        }

        if (request.BranchNo is < 100)
        {
            throw new ArgumentException("Sube numarasi en az 100 olmalidir.", nameof(request));
        }

        var sourceFilter = NormalizePosSourceFilter(request.Source);

        var branchQuery = mikroDbContext.DEPOLARs
            .AsNoTracking()
            .Where(d => d.dep_no.HasValue && d.dep_no.Value >= 100);
        if (request.BranchNo.HasValue)
        {
            branchQuery = branchQuery.Where(d => d.dep_no == request.BranchNo.Value);
        }

        var branchNames = await branchQuery
            .ToDictionaryAsync(d => d.dep_no!.Value, d => d.dep_adi ?? string.Empty, cancellationToken);

        // 1) Eski Kasa gunluk satis/iade/trendyol
        var legacyMap = new Dictionary<(DateTime Date, int BranchNo), (int ReceiptCount, decimal GrossSales, int RefundCount, decimal TotalRefund, int TrendyolReceiptCount, decimal TrendyolSales)>();
        if (sourceFilter is "all" or "legacy" or "trendyol")
        {
            const string legacySql = """
                SELECT
                    CAST(Tarih AS DATE) AS Gun,
                    TRY_CONVERT(int, Sube) AS BranchNo,
                    SUM(CASE WHEN ISNULL(BelgeTuru, 0) <> 4 THEN 1 ELSE 0 END) AS ReceiptCount,
                    SUM(CASE WHEN ISNULL(BelgeTuru, 0) <> 4 THEN ISNULL(Toplam, 0) + ISNULL(ToplamKdv, 0) ELSE 0 END) AS GrossSales,
                    SUM(CASE WHEN ISNULL(BelgeTuru, 0) = 4 THEN 1 ELSE 0 END) AS RefundCount,
                    SUM(CASE WHEN ISNULL(BelgeTuru, 0) = 4 THEN ISNULL(Toplam, 0) + ISNULL(ToplamKdv, 0) ELSE 0 END) AS TotalRefund,
                    SUM(CASE WHEN ISNULL(BelgeTuru, 0) <> 4 AND MusteriCariKodu IN (N'8590921777', N'111111') THEN 1 ELSE 0 END) AS TrendyolReceiptCount,
                    SUM(CASE WHEN ISNULL(BelgeTuru, 0) <> 4 AND MusteriCariKodu IN (N'8590921777', N'111111') THEN ISNULL(Toplam, 0) + ISNULL(ToplamKdv, 0) ELSE 0 END) AS TrendyolSales
                FROM dbo.PosFaturas WITH (NOLOCK)
                WHERE Tarih >= @startDate
                  AND Tarih < @endDate
                  AND TRY_CONVERT(int, Sube) >= 100
                  AND (@branchNo IS NULL OR TRY_CONVERT(int, Sube) = @branchNo)
                GROUP BY CAST(Tarih AS DATE), TRY_CONVERT(int, Sube);
                """;

            var legRows = await ExecuteReaderAsync(
                furpaDbContext.Database.GetDbConnection(),
                legacySql,
                command =>
                {
                    AddParameter(command, "@startDate", startDate);
                    AddParameter(command, "@endDate", endDate);
                    AddParameter(command, "@branchNo", request.BranchNo);
                },
                reader => (
                    Date: ReadDateTime(reader, "Gun").Date,
                    BranchNo: ReadInt(reader, "BranchNo"),
                    ReceiptCount: ReadInt(reader, "ReceiptCount"),
                    GrossSales: Round(ReadDecimal(reader, "GrossSales")),
                    RefundCount: ReadInt(reader, "RefundCount"),
                    TotalRefund: Round(ReadDecimal(reader, "TotalRefund")),
                    TrendyolReceiptCount: ReadInt(reader, "TrendyolReceiptCount"),
                    TrendyolSales: Round(ReadDecimal(reader, "TrendyolSales"))),
                cancellationToken);

            foreach (var r in legRows)
            {
                legacyMap[(r.Date, r.BranchNo)] = (r.ReceiptCount, r.GrossSales, r.RefundCount, r.TotalRefund, r.TrendyolReceiptCount, r.TrendyolSales);
            }
        }

        // 2) Yeni Kasa (Shopigo) gunluk satis/iade/trendyol
        var shopigoMap = new Dictionary<(DateTime Date, int BranchNo), (int ReceiptCount, decimal GrossSales, int RefundCount, decimal TotalRefund, int TrendyolReceiptCount, decimal TrendyolSales)>();
        var shopigoCs = GetShopigoConnectionString();
        if ((sourceFilter is "all" or "shopigo" or "trendyol") && shopigoCs is not null)
        {
            const string shopigoSql = """
                WITH Satislar AS (
                    SELECT
                        CAST(s.received_at AS DATE) AS Gun,
                        TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) AS BranchNo,
                        COUNT(*) AS ReceiptCount,
                        CAST(SUM(CAST(ISNULL(s.total_price, 0) AS DECIMAL(19, 4))) AS DECIMAL(19, 2)) AS GrossSales,
                        SUM(CASE
                            WHEN LTRIM(RTRIM(ISNULL(s.customer, N''))) = N'111111'
                              OR LTRIM(RTRIM(ISNULL(s.carikod, N''))) IN (N'111111', N'8590921777')
                              OR EXISTS (
                                    SELECT 1 FROM dbo.payments AS p WITH (NOLOCK)
                                    WHERE p.sale_uuid = s.uuid AND p.deleted_at IS NULL AND ISNULL(p.refunded, 0) = 0
                                      AND LTRIM(RTRIM(ISNULL(p.payment_method, N''))) = N'14'
                                 )
                            THEN 1
                            ELSE 0
                        END) AS TrendyolReceiptCount,
                        CAST(SUM(CASE
                            WHEN LTRIM(RTRIM(ISNULL(s.customer, N''))) = N'111111'
                              OR LTRIM(RTRIM(ISNULL(s.carikod, N''))) IN (N'111111', N'8590921777')
                              OR EXISTS (
                                    SELECT 1 FROM dbo.payments AS p WITH (NOLOCK)
                                    WHERE p.sale_uuid = s.uuid AND p.deleted_at IS NULL AND ISNULL(p.refunded, 0) = 0
                                      AND LTRIM(RTRIM(ISNULL(p.payment_method, N''))) = N'14'
                                 )
                            THEN CAST(ISNULL(s.total_price, 0) AS DECIMAL(19, 4))
                            ELSE 0
                        END) AS DECIMAL(19, 2)) AS TrendyolSales
                    FROM dbo.received_sales AS s WITH (NOLOCK)
                    WHERE s.status = N'4'
                      AND s.deleted_at IS NULL
                      AND s.received_at >= @startDate
                      AND s.received_at < @endDate
                      AND (@branchNo IS NULL OR TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) = @branchNo)
                    GROUP BY CAST(s.received_at AS DATE), TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id))
                ),
                Iadeler AS (
                    SELECT
                        CAST(r.received_at AS DATE) AS Gun,
                        TRY_CONVERT(int, r.market_id) AS BranchNo,
                        COUNT(*) AS RefundCount,
                        CAST(SUM(CAST(ISNULL(r.total_refund_amount, 0) AS DECIMAL(19, 4))) AS DECIMAL(19, 2)) AS TotalRefund
                    FROM dbo.sale_refunds AS r WITH (NOLOCK)
                    WHERE r.deleted_at IS NULL
                      AND r.received_at >= @startDate
                      AND r.received_at < @endDate
                      AND (@branchNo IS NULL OR TRY_CONVERT(int, r.market_id) = @branchNo)
                    GROUP BY CAST(r.received_at AS DATE), TRY_CONVERT(int, r.market_id)
                )
                SELECT
                    COALESCE(s.Gun, i.Gun) AS Gun,
                    COALESCE(s.BranchNo, i.BranchNo) AS BranchNo,
                    ISNULL(s.ReceiptCount, 0) AS ReceiptCount,
                    ISNULL(s.GrossSales, 0) AS GrossSales,
                    ISNULL(i.RefundCount, 0) AS RefundCount,
                    ISNULL(i.TotalRefund, 0) AS TotalRefund,
                    ISNULL(s.TrendyolReceiptCount, 0) AS TrendyolReceiptCount,
                    ISNULL(s.TrendyolSales, 0) AS TrendyolSales
                FROM Satislar AS s
                FULL OUTER JOIN Iadeler AS i
                    ON i.Gun = s.Gun AND i.BranchNo = s.BranchNo
                WHERE COALESCE(s.BranchNo, i.BranchNo) >= 100
                OPTION (RECOMPILE);
                """;

            try
            {
                await using var conn = new SqlConnection(shopigoCs);
                await conn.OpenAsync(cancellationToken);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = shopigoSql;
                cmd.CommandTimeout = GetShopigoTimeoutSeconds();
                cmd.Parameters.Add("@startDate", SqlDbType.DateTime2).Value = startDate;
                cmd.Parameters.Add("@endDate", SqlDbType.DateTime2).Value = endDate;
                cmd.Parameters.Add("@branchNo", SqlDbType.Int).Value = (object?)request.BranchNo ?? DBNull.Value;

                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    var key = (ReadDateTime(reader, "Gun").Date, ReadInt(reader, "BranchNo"));
                    shopigoMap[key] = (
                        ReadInt(reader, "ReceiptCount"),
                        Round(ReadDecimal(reader, "GrossSales")),
                        ReadInt(reader, "RefundCount"),
                        Round(ReadDecimal(reader, "TotalRefund")),
                        ReadInt(reader, "TrendyolReceiptCount"),
                        Round(ReadDecimal(reader, "TrendyolSales")));
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger?.LogWarning(ex, "Gunluk Satis-Iade Shopigo verisi okunamadi.");
            }
        }

        // Tum aktif subeleri ve gunleri birlestir
        var activeBranchNos = branchNames.Keys
            .Concat(legacyMap.Keys.Select(k => k.BranchNo))
            .Concat(shopigoMap.Keys.Select(k => k.BranchNo))
            .Where(b => b >= 100 && (!request.BranchNo.HasValue || b == request.BranchNo.Value))
            .Distinct()
            .OrderBy(b => b)
            .ToArray();

        var rows = new List<KasaHareketDailySalesRefundReportRowDto>();
        for (var day = startDate; day < endDate; day = day.AddDays(1))
        {
            foreach (var branchNo in activeBranchNos)
            {
                var hasLeg = legacyMap.TryGetValue((day, branchNo), out var leg);
                var hasShp = shopigoMap.TryGetValue((day, branchNo), out var shp);

                var legGross = hasLeg ? leg.GrossSales : 0m;
                var shpGross = hasShp ? shp.GrossSales : 0m;
                var legRef = hasLeg ? leg.TotalRefund : 0m;
                var shpRef = hasShp ? shp.TotalRefund : 0m;
                var trSales = Round((hasLeg ? leg.TrendyolSales : 0m) + (hasShp ? shp.TrendyolSales : 0m));

                var receiptCount = (hasLeg ? leg.ReceiptCount : 0) + (hasShp ? shp.ReceiptCount : 0);
                var grossSales = Round(legGross + shpGross);
                var refundCount = (hasLeg ? leg.RefundCount : 0) + (hasShp ? shp.RefundCount : 0);
                var totalRefund = Round(legRef + shpRef);

                if (sourceFilter == "trendyol")
                {
                    if (trSales <= 0m)
                    {
                        continue;
                    }

                    grossSales = trSales;
                    receiptCount = (hasLeg ? leg.TrendyolReceiptCount : 0) + (hasShp ? shp.TrendyolReceiptCount : 0);
                    totalRefund = 0m;
                    refundCount = 0;
                }
                else if (sourceFilter == "legacy" && !hasLeg)
                {
                    continue;
                }
                else if (sourceFilter == "shopigo" && !hasShp)
                {
                    continue;
                }

                var (posSource, posSourceName) = sourceFilter == "trendyol"
                    ? ("trendyol", "Trendyol")
                    : ResolveCombinedSource(hasLeg, hasShp);

                rows.Add(new KasaHareketDailySalesRefundReportRowDto(
                    day,
                    branchNo,
                    branchNames.GetValueOrDefault(branchNo, string.Empty),
                    receiptCount,
                    grossSales,
                    refundCount,
                    totalRefund,
                    Round(grossSales - totalRefund),
                    legGross,
                    shpGross,
                    trSales,
                    legRef,
                    shpRef,
                    posSource,
                    posSourceName));
            }
        }

        return rows;
    }

    // =========================================================================
    // 10. ICMAL KARSILASTIRMA -> DETAY (Shopigo destegi!)
    // =========================================================================
    private async Task<IReadOnlyCollection<KasaHareketCashierSummaryDto>> GetCombinedCashierSummariesAsync(
        KasaHareketDetailRequest request,
        string posSource,
        CancellationToken cancellationToken)
    {
        var combined = new Dictionary<string, KasaHareketCashierSummaryDto>(StringComparer.OrdinalIgnoreCase);

        if (posSource is "legacy" or "mixed" or "none")
        {
            foreach (var row in await GetCashierSummariesAsync(request, cancellationToken))
            {
                combined[row.CashierCode] = row;
            }
        }

        var shopigoCs = GetShopigoConnectionString();
        if (posSource is "shopigo" or "mixed" && shopigoCs is not null)
        {
            var businessDate = request.Date.Date;
            var nextDate = businessDate.AddDays(1);
            const string sql = """
                WITH Sales AS (
                    SELECT
                        LTRIM(RTRIM(ISNULL(s.initiated_by, N''))) AS CashierCode,
                        COUNT(*) AS ReceiptCount,
                        SUM(CAST(ISNULL(s.total_price, 0) AS DECIMAL(19, 4))) AS NetAmount
                    FROM dbo.received_sales AS s WITH (NOLOCK)
                    WHERE s.deleted_at IS NULL
                      AND s.status = N'4'
                      AND s.received_at >= @date
                      AND s.received_at < @nextDate
                      AND TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) = @branchNo
                      AND TRY_CONVERT(int, s.kasano) = @cashRegisterNo
                    GROUP BY LTRIM(RTRIM(ISNULL(s.initiated_by, N'')))
                ),
                Lines AS (
                    SELECT
                        LTRIM(RTRIM(ISNULL(s.initiated_by, N''))) AS CashierCode,
                        COUNT(*) AS LineCount
                    FROM dbo.sale_items AS i WITH (NOLOCK)
                    INNER JOIN dbo.received_sales AS s WITH (NOLOCK) ON s.uuid = i.sale_uuid
                    WHERE i.deleted_at IS NULL
                      AND s.deleted_at IS NULL
                      AND s.status = N'4'
                      AND s.received_at >= @date
                      AND s.received_at < @nextDate
                      AND TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) = @branchNo
                      AND TRY_CONVERT(int, s.kasano) = @cashRegisterNo
                    GROUP BY LTRIM(RTRIM(ISNULL(s.initiated_by, N'')))
                ),
                Refunds AS (
                    SELECT
                        LTRIM(RTRIM(ISNULL(r.initiated_by, N''))) AS CashierCode,
                        SUM(CAST(ISNULL(r.total_refund_amount, 0) AS DECIMAL(19, 4))) AS Expense
                    FROM dbo.sale_refunds AS r WITH (NOLOCK)
                    LEFT JOIN dbo.received_sales AS orig WITH (NOLOCK) ON orig.uuid = r.sale_uuid
                    WHERE r.deleted_at IS NULL
                      AND r.received_at >= @date
                      AND r.received_at < @nextDate
                      AND COALESCE(TRY_CONVERT(int, NULLIF(LTRIM(RTRIM(r.market_id)), N'')), TRY_CONVERT(int, NULLIF(LTRIM(RTRIM(orig.subeno)), N'')), TRY_CONVERT(int, orig.market_id)) = @branchNo
                      AND COALESCE(TRY_CONVERT(int, NULLIF(LTRIM(RTRIM(r.workstation_uuid)), N'')), TRY_CONVERT(int, orig.kasano)) = @cashRegisterNo
                    GROUP BY LTRIM(RTRIM(ISNULL(r.initiated_by, N'')))
                ),
                Checks AS (
                    SELECT
                        LTRIM(RTRIM(ISNULL(s.initiated_by, N''))) AS CashierCode,
                        SUM(CAST(ISNULL(p.amount, 0) AS DECIMAL(19, 4))) AS CheckAmount
                    FROM dbo.payments AS p WITH (NOLOCK)
                    INNER JOIN dbo.received_sales AS s WITH (NOLOCK) ON s.uuid = p.sale_uuid
                    WHERE p.deleted_at IS NULL
                      AND ISNULL(p.refunded, 0) = 0
                      AND LTRIM(RTRIM(ISNULL(p.payment_method, N''))) = N'0'
                      AND s.deleted_at IS NULL
                      AND s.status = N'4'
                      AND s.received_at >= @date
                      AND s.received_at < @nextDate
                      AND TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) = @branchNo
                      AND TRY_CONVERT(int, s.kasano) = @cashRegisterNo
                    GROUP BY LTRIM(RTRIM(ISNULL(s.initiated_by, N'')))
                ),
                Keys AS (
                    SELECT CashierCode FROM Sales
                    UNION SELECT CashierCode FROM Refunds
                    UNION SELECT CashierCode FROM Checks
                )
                SELECT
                    k.CashierCode,
                    ISNULL(s.ReceiptCount, 0) AS ReceiptCount,
                    ISNULL(l.LineCount, 0) AS LineCount,
                    CAST(ISNULL(s.NetAmount, 0) AS DECIMAL(19, 2)) AS NetAmount,
                    CAST(ISNULL(r.Expense, 0) AS DECIMAL(19, 2)) AS Expense,
                    CAST(ISNULL(c.CheckAmount, 0) AS DECIMAL(19, 2)) AS CheckAmount
                FROM Keys k
                LEFT JOIN Sales s ON s.CashierCode = k.CashierCode
                LEFT JOIN Lines l ON l.CashierCode = k.CashierCode
                LEFT JOIN Refunds r ON r.CashierCode = k.CashierCode
                LEFT JOIN Checks c ON c.CashierCode = k.CashierCode
                ORDER BY k.CashierCode;
                """;

            try
            {
                var shopigoRows = new List<KasaHareketCashierSummaryDto>();
                await using var conn = new SqlConnection(shopigoCs);
                await conn.OpenAsync(cancellationToken);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = sql;
                cmd.CommandTimeout = GetShopigoTimeoutSeconds();
                cmd.Parameters.Add("@date", SqlDbType.DateTime2).Value = businessDate;
                cmd.Parameters.Add("@nextDate", SqlDbType.DateTime2).Value = nextDate;
                cmd.Parameters.Add("@branchNo", SqlDbType.Int).Value = request.BranchNo;
                cmd.Parameters.Add("@cashRegisterNo", SqlDbType.Int).Value = request.CashRegisterNo;

                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    var net = Round(ReadDecimal(reader, "NetAmount"));
                    var exp = Round(ReadDecimal(reader, "Expense"));
                    var chk = Round(ReadDecimal(reader, "CheckAmount"));
                    shopigoRows.Add(new KasaHareketCashierSummaryDto(
                        ReadString(reader, "CashierCode"),
                        string.Empty,
                        ReadInt(reader, "ReceiptCount"),
                        ReadInt(reader, "LineCount"),
                        net,
                        exp,
                        chk,
                        Round(net - exp - chk)));
                }

                var empNames = await GetShopigoEmployeeNamesAsync(shopigoRows.Select(r => r.CashierCode), cancellationToken);
                foreach (var row in shopigoRows)
                {
                    var named = row with { CashierName = empNames.GetValueOrDefault(row.CashierCode, string.Empty) };
                    if (combined.TryGetValue(row.CashierCode, out var existing))
                    {
                        var net = Round(existing.NetAmount + named.NetAmount);
                        var exp = Round(existing.Expense + named.Expense);
                        var chk = Round(existing.CheckAmount + named.CheckAmount);
                        combined[row.CashierCode] = existing with
                        {
                            CashierName = !string.IsNullOrWhiteSpace(existing.CashierName) ? existing.CashierName : named.CashierName,
                            ReceiptCount = existing.ReceiptCount + named.ReceiptCount,
                            LineCount = existing.LineCount + named.LineCount,
                            NetAmount = net,
                            Expense = exp,
                            CheckAmount = chk,
                            ZReportAmount = Round(net - exp - chk)
                        };
                    }
                    else
                    {
                        combined[row.CashierCode] = named;
                    }
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger?.LogWarning(ex, "Shopigo kasiyer ozeti okunamadi.");
            }
        }

        return combined.Values.OrderBy(r => r.CashierCode).ToArray();
    }

    private async Task<IReadOnlyCollection<KasaHareketPaymentSummaryDto>> GetCombinedMovementPaymentSummariesAsync(
        KasaHareketDetailRequest request,
        string posSource,
        CancellationToken cancellationToken)
    {
        var result = new List<KasaHareketPaymentSummaryDto>();
        if (posSource is "legacy" or "mixed" or "none")
        {
            result.AddRange(await GetMovementPaymentSummariesAsync(request, cancellationToken));
        }

        var shopigoCs = GetShopigoConnectionString();
        if (posSource is "shopigo" or "mixed" && shopigoCs is not null)
        {
            var businessDate = request.Date.Date;
            var nextDate = businessDate.AddDays(1);
            const string sql = """
                SELECT
                    TRY_CONVERT(int, LTRIM(RTRIM(ISNULL(p.payment_method, N'-1')))) AS PaymentType,
                    COALESCE(MAX(pm.name), N'Shopigo Ödeme #' + LTRIM(RTRIM(ISNULL(p.payment_method, N'')))) AS PaymentName,
                    COUNT(*) AS PaymentCount,
                    CAST(SUM(CAST(ISNULL(p.amount, 0) AS DECIMAL(19, 4))) AS DECIMAL(19, 2)) AS Amount
                FROM dbo.payments AS p WITH (NOLOCK)
                INNER JOIN dbo.received_sales AS s WITH (NOLOCK) ON s.uuid = p.sale_uuid
                LEFT JOIN dbo.payment_methods AS pm WITH (NOLOCK)
                    ON pm.pavo_mediator = TRY_CONVERT(int, LTRIM(RTRIM(ISNULL(p.payment_method, N'-1'))))
                WHERE p.deleted_at IS NULL
                  AND ISNULL(p.refunded, 0) = 0
                  AND s.deleted_at IS NULL
                  AND s.status = N'4'
                  AND s.received_at >= @date
                  AND s.received_at < @nextDate
                  AND TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) = @branchNo
                  AND TRY_CONVERT(int, s.kasano) = @cashRegisterNo
                GROUP BY LTRIM(RTRIM(ISNULL(p.payment_method, N''))), TRY_CONVERT(int, LTRIM(RTRIM(ISNULL(p.payment_method, N'-1'))))
                ORDER BY Amount DESC;
                """;

            try
            {
                await using var conn = new SqlConnection(shopigoCs);
                await conn.OpenAsync(cancellationToken);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = sql;
                cmd.CommandTimeout = GetShopigoTimeoutSeconds();
                cmd.Parameters.Add("@date", SqlDbType.DateTime2).Value = businessDate;
                cmd.Parameters.Add("@nextDate", SqlDbType.DateTime2).Value = nextDate;
                cmd.Parameters.Add("@branchNo", SqlDbType.Int).Value = request.BranchNo;
                cmd.Parameters.Add("@cashRegisterNo", SqlDbType.Int).Value = request.CashRegisterNo;

                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    var pType = ReadInt(reader, "PaymentType");
                    var pName = pType == 14 ? "Trendyol / Online Ödeme" : pType == 0 ? "Furpa Birlik Kart" : ReadString(reader, "PaymentName");
                    result.Add(new KasaHareketPaymentSummaryDto(
                        1000 + pType,
                        $"Yeni Kasa • {pName}",
                        ReadInt(reader, "PaymentCount"),
                        Round(ReadDecimal(reader, "Amount"))));
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger?.LogWarning(ex, "Shopigo odeme ozeti okunamadi.");
            }
        }

        return result;
    }

    private async Task<IReadOnlyCollection<KasaHareketReceiptDto>> GetCombinedReceiptsAsync(
        KasaHareketDetailRequest request,
        string posSource,
        CancellationToken cancellationToken)
    {
        var result = new List<KasaHareketReceiptDto>();
        if (posSource is "legacy" or "mixed" or "none")
        {
            result.AddRange(await GetReceiptsAsync(request, cancellationToken));
        }

        var shopigoCs = GetShopigoConnectionString();
        if (posSource is "shopigo" or "mixed" && shopigoCs is not null)
        {
            var businessDate = request.Date.Date;
            var nextDate = businessDate.AddDays(1);
            const string sql = """
                WITH LineTotals AS (
                    SELECT sale_uuid, COUNT(*) AS LineCount
                    FROM dbo.sale_items WITH (NOLOCK)
                    WHERE deleted_at IS NULL
                    GROUP BY sale_uuid
                ),
                PayTotals AS (
                    SELECT
                        sale_uuid,
                        COUNT(*) AS PaymentCount,
                        SUM(CASE WHEN LTRIM(RTRIM(ISNULL(payment_method, N''))) = N'0' THEN CAST(ISNULL(amount, 0) AS DECIMAL(19, 4)) ELSE 0 END) AS CheckAmount
                    FROM dbo.payments WITH (NOLOCK)
                    WHERE deleted_at IS NULL AND ISNULL(refunded, 0) = 0
                    GROUP BY sale_uuid
                )
                SELECT TOP (@take)
                    s.uuid,
                    s.received_at,
                    ISNULL(s.receipt_number, N'') AS ReceiptNumber,
                    LTRIM(RTRIM(ISNULL(s.initiated_by, N''))) AS CashierCode,
                    ISNULL(NULLIF(LTRIM(RTRIM(s.carikod)), N''), ISNULL(s.customer, N'')) AS CustomerCode,
                    CAST(ISNULL(s.total_price, 0) AS DECIMAL(19, 2)) AS NetAmount,
                    CAST(ISNULL(s.discount, 0) + ISNULL(s.item_discounts_total, 0) AS DECIMAL(19, 2)) AS DiscountAmount,
                    CAST(ISNULL(p.CheckAmount, 0) AS DECIMAL(19, 2)) AS CheckAmount,
                    ISNULL(l.LineCount, 0) AS LineCount,
                    ISNULL(p.PaymentCount, 0) AS PaymentCount,
                    ISNULL(s.cihaz_seri_no, N'') AS FiscalMemoryCode
                FROM dbo.received_sales AS s WITH (NOLOCK)
                LEFT JOIN LineTotals AS l ON l.sale_uuid = s.uuid
                LEFT JOIN PayTotals AS p ON p.sale_uuid = s.uuid
                WHERE s.deleted_at IS NULL
                  AND s.status = N'4'
                  AND s.received_at >= @date
                  AND s.received_at < @nextDate
                  AND TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) = @branchNo
                  AND TRY_CONVERT(int, s.kasano) = @cashRegisterNo
                ORDER BY s.received_at;
                """;

            try
            {
                await using var conn = new SqlConnection(shopigoCs);
                await conn.OpenAsync(cancellationToken);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = sql;
                cmd.CommandTimeout = GetShopigoTimeoutSeconds();
                cmd.Parameters.Add("@take", SqlDbType.Int).Value = request.ReceiptTake;
                cmd.Parameters.Add("@date", SqlDbType.DateTime2).Value = businessDate;
                cmd.Parameters.Add("@nextDate", SqlDbType.DateTime2).Value = nextDate;
                cmd.Parameters.Add("@branchNo", SqlDbType.Int).Value = request.BranchNo;
                cmd.Parameters.Add("@cashRegisterNo", SqlDbType.Int).Value = request.CashRegisterNo;

                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    var dt = ReadDateTime(reader, "received_at");
                    var net = Round(ReadDecimal(reader, "NetAmount"));
                    var chk = Round(ReadDecimal(reader, "CheckAmount"));
                    var cust = ReadString(reader, "CustomerCode");
                    var isTrendyol = string.Equals(cust, "111111", StringComparison.OrdinalIgnoreCase);

                    result.Add(new KasaHareketReceiptDto(
                        Guid.TryParse(ReadString(reader, "uuid"), out var g) ? g : Guid.Empty,
                        dt.Date,
                        dt.TimeOfDay,
                        request.BranchNo,
                        request.CashRegisterNo,
                        ParseTrailingReceiptNumber(ReadString(reader, "ReceiptNumber")),
                        string.Empty,
                        1,
                        isTrendyol ? "Yeni Kasa • Trendyol" : "Yeni Kasa Satış",
                        ReadString(reader, "CashierCode"),
                        string.Empty,
                        string.Empty,
                        cust,
                        net,
                        0m,
                        Round(ReadDecimal(reader, "DiscountAmount")),
                        net,
                        0m,
                        chk,
                        Round(net - chk),
                        ReadInt(reader, "LineCount"),
                        ReadInt(reader, "PaymentCount"),
                        0,
                        ReadString(reader, "FiscalMemoryCode"),
                        "Shopigo",
                        0,
                        string.Empty));
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger?.LogWarning(ex, "Shopigo fis listesi okunamadi.");
            }
        }

        return result.OrderBy(r => r.Time).ThenBy(r => r.ReceiptNo).ToArray();
    }

    private async Task<IReadOnlyCollection<KasaHareketReceiptDto>> GetCombinedCanceledReceiptsAsync(
        KasaHareketDetailRequest request,
        string posSource,
        CancellationToken cancellationToken)
    {
        var result = new List<KasaHareketReceiptDto>();
        if (posSource is "legacy" or "mixed" or "none")
        {
            result.AddRange(await GetCanceledReceiptsAsync(request, cancellationToken));
        }

        var shopigoCs = GetShopigoConnectionString();
        if (posSource is "shopigo" or "mixed" && shopigoCs is not null)
        {
            var businessDate = request.Date.Date;
            var nextDate = businessDate.AddDays(1);
            const string sql = """
                WITH LineTotals AS (
                    SELECT sale_uuid, COUNT(*) AS LineCount
                    FROM dbo.sale_items WITH (NOLOCK)
                    WHERE deleted_at IS NULL
                    GROUP BY sale_uuid
                )
                SELECT TOP (@take)
                    s.uuid,
                    s.received_at,
                    ISNULL(s.receipt_number, N'') AS ReceiptNumber,
                    LTRIM(RTRIM(ISNULL(s.initiated_by, N''))) AS CashierCode,
                    CAST(ISNULL(s.total_price, 0) AS DECIMAL(19, 2)) AS GrossAmount,
                    ISNULL(l.LineCount, 0) AS LineCount,
                    ISNULL(s.cihaz_seri_no, N'') AS FiscalMemoryCode
                FROM dbo.received_sales AS s WITH (NOLOCK)
                LEFT JOIN LineTotals AS l ON l.sale_uuid = s.uuid
                WHERE s.deleted_at IS NULL
                  AND s.status = N'3'
                  AND s.received_at >= @date
                  AND s.received_at < @nextDate
                  AND TRY_CONVERT(int, COALESCE(NULLIF(LTRIM(RTRIM(s.subeno)), N''), s.market_id)) = @branchNo
                  AND TRY_CONVERT(int, s.kasano) = @cashRegisterNo
                ORDER BY s.received_at;
                """;

            try
            {
                await using var conn = new SqlConnection(shopigoCs);
                await conn.OpenAsync(cancellationToken);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = sql;
                cmd.CommandTimeout = GetShopigoTimeoutSeconds();
                cmd.Parameters.Add("@take", SqlDbType.Int).Value = request.ReceiptTake;
                cmd.Parameters.Add("@date", SqlDbType.DateTime2).Value = businessDate;
                cmd.Parameters.Add("@nextDate", SqlDbType.DateTime2).Value = nextDate;
                cmd.Parameters.Add("@branchNo", SqlDbType.Int).Value = request.BranchNo;
                cmd.Parameters.Add("@cashRegisterNo", SqlDbType.Int).Value = request.CashRegisterNo;

                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    var dt = ReadDateTime(reader, "received_at");
                    result.Add(new KasaHareketReceiptDto(
                        Guid.TryParse(ReadString(reader, "uuid"), out var g) ? g : Guid.Empty,
                        dt.Date,
                        dt.TimeOfDay,
                        request.BranchNo,
                        request.CashRegisterNo,
                        ParseTrailingReceiptNumber(ReadString(reader, "ReceiptNumber")),
                        string.Empty,
                        1,
                        "Yeni Kasa İptal",
                        ReadString(reader, "CashierCode"),
                        string.Empty,
                        string.Empty,
                        string.Empty,
                        Round(ReadDecimal(reader, "GrossAmount")),
                        0m,
                        0m,
                        0m,
                        0m,
                        0m,
                        0m,
                        ReadInt(reader, "LineCount"),
                        0,
                        0,
                        ReadString(reader, "FiscalMemoryCode"),
                        "Shopigo",
                        3,
                        "Shopigo Fiş İptali"));
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger?.LogWarning(ex, "Shopigo iptal fis listesi okunamadi.");
            }
        }

        return result.OrderBy(r => r.Time).ThenBy(r => r.ReceiptNo).ToArray();
    }

    // =========================================================================
    // 8. EK RAPOR: MAGAZA GIDERLERI (Icmal 110-199 / PaymentGenus = 4)
    // =========================================================================
    public async Task<KasaHareketMagazaGiderleriReportDto> GetMagazaGiderleriReportAsync(
        KasaHareketMagazaGiderleriRequest request,
        CancellationToken cancellationToken)
    {
        var (startDate, endDate) = NormalizeDateRange(request.StartDate, request.EndDate);
        if ((endDate - startDate).TotalDays > 366)
        {
            throw new ArgumentException("Magaza giderleri raporu en fazla 366 gunluk tarih araliginda alinabilir.");
        }

        if (request.BranchNo is <= 0)
        {
            throw new ArgumentException("Sube numarasi sifirdan buyuk olmalidir.", nameof(request.BranchNo));
        }

        if (request.MinAmount is < 0)
        {
            throw new ArgumentException("Minimum tutar negatif olamaz.", nameof(request.MinAmount));
        }

        var normalizedSearch = string.IsNullOrWhiteSpace(request.SearchText)
            ? null
            : request.SearchText.Trim();

        var typeRows = await furpaDbContext.PaymentTypes
            .AsNoTracking()
            .Where(item => item.PaymentGenus == 4 || (item.PaymentTypeNo >= 110 && item.PaymentTypeNo <= 199))
            .OrderBy(item => item.PaymentTypeNo)
            .Select(item => new
            {
                item.PaymentTypeNo,
                PaymentName = item.PaymentName ?? string.Empty
            })
            .ToArrayAsync(cancellationToken);

        var typeNameById = new Dictionary<int, string>();
        foreach (var item in typeRows)
        {
            var label = string.IsNullOrWhiteSpace(item.PaymentName)
                ? $"Gider #{item.PaymentTypeNo}"
                : item.PaymentName.Trim();
            typeNameById[item.PaymentTypeNo] = label;
        }

        if (typeNameById.Count == 0)
        {
            typeNameById[110] = "Kasadan Nakit Çıkış";
            typeNameById[111] = "Mağaza İçi Gider";
            typeNameById[112] = "Dışarıdan Alınan";
            typeNameById[113] = "Diğer Giderler";
        }

        var availableTypes = typeNameById
            .OrderBy(kv => kv.Key)
            .Select(kv => new KasaHareketMagazaGideriTypeOptionDto(kv.Key, kv.Value))
            .ToArray();

        var storeExpenseTypeIds = typeNameById.Keys.ToArray();
        var endExclusive = endDate.AddDays(1);

        var summaryQuery = mikroDbContext.Summaries
            .AsNoTracking()
            .Where(item =>
                item.SummaryDate >= startDate &&
                item.SummaryDate < endExclusive &&
                (storeExpenseTypeIds.Contains(item.PaymentTypeId) ||
                 (item.PaymentTypeId >= 110 && item.PaymentTypeId <= 199)));

        if (request.BranchNo.HasValue)
        {
            summaryQuery = summaryQuery.Where(item => item.WarehouseNo == request.BranchNo.Value);
        }

        if (request.PaymentTypeId.HasValue)
        {
            summaryQuery = summaryQuery.Where(item => item.PaymentTypeId == request.PaymentTypeId.Value);
        }

        if (request.MinAmount.HasValue)
        {
            var minAmountDouble = (double)request.MinAmount.Value;
            summaryQuery = summaryQuery.Where(item => item.Amount >= minAmountDouble);
        }

        var rawRows = await summaryQuery
            .Select(item => new
            {
                item.SummaryDate,
                item.WarehouseNo,
                item.CashNo,
                DocumentSerie = item.DocumentSerie ?? string.Empty,
                item.DocumentOrderNo,
                item.ZReportNo,
                item.CashierNo,
                item.ManagerNo,
                item.PaymentTypeId,
                Description = item.Description ?? string.Empty,
                item.Amount
            })
            .ToArrayAsync(cancellationToken);

        var branchNames = await GetBranchNamesAsync(
            rawRows.Select(r => r.WarehouseNo).Distinct(),
            cancellationToken);

        var cashierCodeStrings = rawRows
            .SelectMany(r => new[] { r.CashierNo, r.ManagerNo })
            .Where(code => code > 0)
            .Distinct()
            .Select(code => code.ToString(CultureInfo.InvariantCulture))
            .ToArray();
        var cashierNames = await GetCashierNamesAsync(cashierCodeStrings, cancellationToken);

        var trCulture = CultureInfo.GetCultureInfo("tr-TR");
        var mappedRows = new List<KasaHareketMagazaGideriRowDto>(rawRows.Length);

        foreach (var r in rawRows)
        {
            var branchName = branchNames.GetValueOrDefault(r.WarehouseNo, string.Empty);
            var cashierKey = r.CashierNo.ToString(CultureInfo.InvariantCulture);
            var managerKey = r.ManagerNo.ToString(CultureInfo.InvariantCulture);
            var cashierName = r.CashierNo > 0
                ? cashierNames.GetValueOrDefault(cashierKey, string.Empty)
                : string.Empty;
            var managerName = r.ManagerNo > 0
                ? cashierNames.GetValueOrDefault(managerKey, string.Empty)
                : string.Empty;
            var typeName = typeNameById.GetValueOrDefault(r.PaymentTypeId, $"Gider #{r.PaymentTypeId}");
            var description = r.Description.Trim();
            var documentSerie = r.DocumentSerie.Trim();
            var amount = Round((decimal)r.Amount);

            if (normalizedSearch is not null)
            {
                var docLabel = $"{documentSerie}/{r.DocumentOrderNo}";
                var matched =
                    ContainsIgnoreCase(description, normalizedSearch, trCulture) ||
                    ContainsIgnoreCase(branchName, normalizedSearch, trCulture) ||
                    ContainsIgnoreCase(typeName, normalizedSearch, trCulture) ||
                    ContainsIgnoreCase(cashierName, normalizedSearch, trCulture) ||
                    ContainsIgnoreCase(managerName, normalizedSearch, trCulture) ||
                    ContainsIgnoreCase(docLabel, normalizedSearch, trCulture) ||
                    ContainsIgnoreCase(r.WarehouseNo.ToString(CultureInfo.InvariantCulture), normalizedSearch, trCulture) ||
                    ContainsIgnoreCase(r.ZReportNo.ToString(CultureInfo.InvariantCulture), normalizedSearch, trCulture);

                if (!matched)
                {
                    continue;
                }
            }

            mappedRows.Add(new KasaHareketMagazaGideriRowDto(
                r.SummaryDate.Date,
                r.WarehouseNo,
                branchName,
                r.CashNo,
                documentSerie,
                r.DocumentOrderNo,
                r.ZReportNo,
                r.CashierNo,
                cashierName,
                r.ManagerNo,
                managerName,
                r.PaymentTypeId,
                typeName,
                description,
                amount));
        }

        var orderedRows = mappedRows
            .OrderByDescending(r => r.SummaryDate)
            .ThenByDescending(r => r.Amount)
            .ThenBy(r => r.BranchNo)
            .ThenBy(r => r.CashNo)
            .ToArray();

        var totalAmount = Round(orderedRows.Sum(r => r.Amount));
        var totalCount = orderedRows.Length;
        var maxAmount = totalCount > 0 ? orderedRows.Max(r => r.Amount) : 0m;

        var typeGroupLookup = orderedRows
            .GroupBy(r => r.PaymentTypeId)
            .ToDictionary(g => g.Key, g => g.ToArray());

        var allTypeIdsForSummary = availableTypes
            .Select(t => t.PaymentTypeId)
            .Concat(typeGroupLookup.Keys)
            .Distinct()
            .OrderBy(id => id)
            .ToArray();

        var typeSummaries = allTypeIdsForSummary
            .Select(typeId =>
            {
                var items = typeGroupLookup.GetValueOrDefault(typeId, []);
                var sum = Round(items.Sum(x => x.Amount));
                var share = totalAmount > 0m ? Math.Round(sum * 100m / totalAmount, 1) : 0m;
                var name = typeNameById.GetValueOrDefault(typeId, $"Gider #{typeId}");
                return new KasaHareketMagazaGideriTypeSummaryDto(
                    typeId,
                    name,
                    items.Length,
                    sum,
                    share);
            })
            .ToArray();

        var branchSummaries = orderedRows
            .GroupBy(r => new { r.BranchNo, r.BranchName })
            .Select(g =>
            {
                var sum = Round(g.Sum(x => x.Amount));
                var share = totalAmount > 0m ? Math.Round(sum * 100m / totalAmount, 1) : 0m;
                var topType = g
                    .GroupBy(x => x.TypeName)
                    .OrderByDescending(tg => tg.Sum(x => x.Amount))
                    .Select(tg => tg.Key)
                    .FirstOrDefault() ?? string.Empty;
                return new KasaHareketMagazaGideriBranchSummaryDto(
                    g.Key.BranchNo,
                    g.Key.BranchName,
                    g.Count(),
                    sum,
                    share,
                    topType);
            })
            .OrderByDescending(b => b.TotalAmount)
            .ThenBy(b => b.BranchNo)
            .ToArray();

        return new KasaHareketMagazaGiderleriReportDto(
            startDate,
            endDate,
            request.BranchNo,
            request.PaymentTypeId,
            normalizedSearch,
            request.MinAmount,
            totalAmount,
            totalCount,
            branchSummaries.Length,
            maxAmount,
            availableTypes,
            typeSummaries,
            branchSummaries,
            orderedRows);
    }

    private static bool ContainsIgnoreCase(string source, string value, CultureInfo culture) =>
        !string.IsNullOrEmpty(source) &&
        culture.CompareInfo.IndexOf(source, value, CompareOptions.IgnoreCase) >= 0;
}
