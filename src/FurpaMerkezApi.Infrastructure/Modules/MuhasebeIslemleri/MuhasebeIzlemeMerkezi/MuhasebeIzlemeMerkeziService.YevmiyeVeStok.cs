using System.Data;
using FurpaMerkezApi.Application.Modules.MuhasebeIslemleri.MuhasebeIzlemeMerkezi;
using Microsoft.Data.SqlClient;

namespace FurpaMerkezApi.Infrastructure.Modules.MuhasebeIslemleri.MuhasebeIzlemeMerkezi;

public sealed partial class MuhasebeIzlemeMerkeziService
{
    public async Task<YevmiyeSaglikDto> GetYevmiyeSaglikAsync(
        MuhasebeIzlemeAralikRequest request,
        CancellationToken cancellationToken)
    {
        var (startDate, endDate) = ValidateDateRange(request.StartDate, request.EndDate);
        var nextEndDate = endDate.AddDays(1);

        var slipHealthTask = CaptureAsync(
            "Mikro Yevmiye Fisleri",
            () => LoadJournalSlipHealthAsync(startDate, nextEndDate, request.WarehouseNo, cancellationToken));
        var reverseBalanceTask = CaptureAsync(
            "Mikro Mizan Ters Bakiye",
            () => LoadReverseBalanceAccountsAsync(startDate, nextEndDate, request.WarehouseNo, cancellationToken));

        await Task.WhenAll(slipHealthTask, reverseBalanceTask);

        var slipHealthResult = await slipHealthTask;
        var reverseBalanceResult = await reverseBalanceTask;

        var warnings = new[] { slipHealthResult.Error, reverseBalanceResult.Error }
            .Where(w => !string.IsNullOrWhiteSpace(w))
            .Select(w => w!)
            .ToArray();

        var snapshot = slipHealthResult.Value ?? new JournalSlipHealthSnapshot(0, 0, 0, 0, 0, 0, 0, 0, []);
        var reverseBalanceStats = reverseBalanceResult.Value ?? new ReverseBalanceSnapshot(0, []);

        var summary = new YevmiyeSaglikSummaryDto(
            snapshot.TotalSlipCount,
            snapshot.TotalLineCount,
            snapshot.TotalDebit,
            snapshot.TotalCredit,
            snapshot.UnbalancedCount,
            snapshot.ZeroCount,
            snapshot.DuplicateRefCount,
            reverseBalanceStats.TotalCount,
            snapshot.LateModifiedCount);

        return new YevmiyeSaglikDto(
            startDate,
            endDate,
            DateTime.UtcNow,
            request.WarehouseNo,
            warnings,
            summary,
            snapshot.Anomalies,
            reverseBalanceStats.Items,
            slipHealthResult.Error is null && reverseBalanceResult.Error is null);
    }

    public async Task<YevmiyeFisDetayDto> GetYevmiyeDetayAsync(
        YevmiyeDetayRequest request,
        CancellationToken cancellationToken)
    {
        ValidateDate(request.Date);
        if (!request.SlipNo.HasValue && (!request.WarehouseNo.HasValue || !request.ZNo.HasValue))
        {
            throw new ArgumentException("Yevmiye detayi icin SlipNo veya (WarehouseNo + ZNo) zorunludur.");
        }

        const string sql = """
            SELECT
                CAST(fis_tarih AS date) AS SlipDate,
                fis_sira_no AS SlipNo,
                ROW_NUMBER() OVER (ORDER BY fis_sira_no, fis_hesap_kod, fis_meblag0 DESC) AS LineIndex,
                LTRIM(RTRIM(ISNULL(fis_hesap_kod, ''))) AS AccountCode,
                LTRIM(RTRIM(ISNULL(fis_sorumluluk_kodu, ''))) AS ResponsibilityCenter,
                LTRIM(RTRIM(ISNULL(fis_tic_belgeno, ''))) AS DocumentNo,
                ISNULL(fis_tic_evrak_sira, 0) AS CommercialDocOrderNo,
                LTRIM(RTRIM(ISNULL(fis_aciklama1, ''))) AS Description,
                CONVERT(decimal(18, 2), CASE WHEN fis_meblag0 > 0 THEN fis_meblag0 ELSE 0 END) AS Debit,
                CONVERT(decimal(18, 2), CASE WHEN fis_meblag0 < 0 THEN -fis_meblag0 ELSE 0 END) AS Credit,
                fis_lastup_date
            FROM dbo.MUHASEBE_FISLERI WITH (READUNCOMMITTED)
            WHERE fis_tarih >= @date
              AND fis_tarih < @nextDate
              AND (
                  (@slipNo IS NOT NULL
                   AND fis_sira_no = @slipNo
                   AND (@warehouseNo IS NULL OR TRY_CONVERT(int, LTRIM(RTRIM(fis_sorumluluk_kodu))) = @warehouseNo))
                  OR (
                      @slipNo IS NULL
                      AND TRY_CONVERT(int, LTRIM(RTRIM(fis_sorumluluk_kodu))) = @warehouseNo
                      AND LTRIM(RTRIM(ISNULL(fis_tic_belgeno, ''))) = @zNoText
                  )
              )
            ORDER BY fis_sira_no, CASE WHEN fis_meblag0 > 0 THEN 0 ELSE 1 END, fis_hesap_kod;
            """;

        var date = request.Date.Date;
        await using var connection = CreateMikroConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.AddWithValue("@date", date);
        command.Parameters.AddWithValue("@nextDate", date.AddDays(1));
        command.Parameters.Add("@slipNo", SqlDbType.Int).Value = request.SlipNo ?? (object)DBNull.Value;
        command.Parameters.Add("@warehouseNo", SqlDbType.Int).Value = request.WarehouseNo ?? (object)DBNull.Value;
        command.Parameters.Add("@zNoText", SqlDbType.NVarChar, 50).Value = request.ZNo.HasValue ? request.ZNo.Value.ToString() : (object)DBNull.Value;

        var lines = new List<YevmiyeFisSatirDto>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            lines.Add(new YevmiyeFisSatirDto(
                reader.GetDateTime(0),
                reader.GetInt32(1),
                Convert.ToInt32(reader.GetInt64(2)),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetInt32(6),
                reader.GetString(7),
                reader.GetDecimal(8),
                reader.GetDecimal(9),
                reader.IsDBNull(10) ? null : reader.GetDateTime(10)));
        }

        var totalDebit = lines.Sum(l => l.Debit);
        var totalCredit = lines.Sum(l => l.Credit);
        return new YevmiyeFisDetayDto(
            date,
            request.SlipNo ?? lines.FirstOrDefault()?.SlipNo,
            request.WarehouseNo,
            request.ZNo,
            totalDebit,
            totalCredit,
            Math.Abs(totalDebit - totalCredit) <= AmountTolerance,
            lines);
    }

    public async Task<StokLojistikEtkisiDto> GetStokLojistikEtkisiAsync(
        MuhasebeIzlemeAralikRequest request,
        CancellationToken cancellationToken)
    {
        var (startDate, endDate) = ValidateDateRange(request.StartDate, request.EndDate);
        var nextEndDate = endDate.AddDays(1);

        var transitTask = CaptureAsync(
            "Yoldaki Sevkler",
            () => LoadInTransitShipmentsAsync(request.WarehouseNo, cancellationToken));
        var receivingReturnTask = CaptureAsync(
            "Mal Kabul ve Firma Iade",
            () => LoadUninvoicedReceivingAndReturnsAsync(startDate, nextEndDate, request.WarehouseNo, cancellationToken));
        var axataTask = CaptureAsync(
            "AXATA Senkron Hatalari",
            () => LoadAuthAxataFailuresAsync(startDate, nextEndDate, cancellationToken));

        await Task.WhenAll(transitTask, receivingReturnTask, axataTask);

        var transitResult = await transitTask;
        var receivingReturnResult = await receivingReturnTask;
        var axataResult = await axataTask;

        var warnings = new[] { transitResult.Error, receivingReturnResult.Error, axataResult.Error }
            .Where(w => !string.IsNullOrWhiteSpace(w))
            .Select(w => w!)
            .Append("Yoldaki sevkler secilen tarih araligindan bagimsiz olarak son 90 gundeki halen teslim alinmamis sevklerin anlik durumunu gosterir.")
            .Concat(request.WarehouseNo.HasValue
                ? ["AXATA senkronizasyon hata kayitlarinda ayri depo kolonu bulunmadigi icin AXATA ozeti secilen donemdeki tum depolari kapsar."]
                : [])
            .ToArray();

        var transit = transitResult.Value ?? new InTransitSnapshot(0, 0, 0m, []);
        var recRet = receivingReturnResult.Value ?? new ReceivingReturnSnapshot(0, 0m, 0, 0m, []);
        var axata = axataResult.Value ?? new AxataFailureSnapshot(0, []);

        var summary = new StokLojistikSummaryDto(
            transit.TotalCount,
            transit.DelayedCount,
            transit.TotalAmount,
            recRet.UninvoicedReceivingCount,
            recRet.UninvoicedReceivingAmount,
            recRet.OpenCompanyReturnCount,
            recRet.OpenCompanyReturnAmount,
            axata.TotalCount,
            transit.TotalAmount + recRet.UninvoicedReceivingAmount + recRet.OpenCompanyReturnAmount);

        return new StokLojistikEtkisiDto(
            startDate,
            endDate,
            DateTime.UtcNow,
            request.WarehouseNo,
            warnings,
            summary,
            transit.Items,
            recRet.Items,
            axata.Items,
            transitResult.Error is null && receivingReturnResult.Error is null && axataResult.Error is null);
    }

    private async Task<JournalSlipHealthSnapshot> LoadJournalSlipHealthAsync(
        DateTime startDate,
        DateTime nextEndDate,
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        // Single-pass aggregation into a table variable so MUHASEBE_FISLERI is scanned only once instead of twice.
        const string sql = """
            DECLARE @Slips TABLE
            (
                SlipDate date NOT NULL,
                SlipNo int NOT NULL,
                WarehouseNo int NULL,
                ReferenceNo nvarchar(60) NOT NULL,
                LineCount int NOT NULL,
                DebitTotal decimal(18, 2) NOT NULL,
                CreditTotal decimal(18, 2) NOT NULL,
                LastUpdatedAt datetime NULL,
                CommercialType int NOT NULL,
                RefDupCount int NOT NULL
            );

            WITH SlipAgg AS
            (
                SELECT
                    CAST(fis_tarih AS date) AS SlipDate,
                    fis_sira_no AS SlipNo,
                    MAX(TRY_CONVERT(int, LTRIM(RTRIM(fis_sorumluluk_kodu)))) AS WarehouseNo,
                    MAX(LTRIM(RTRIM(ISNULL(fis_tic_belgeno, '')))) AS ReferenceNo,
                    COUNT(*) AS LineCount,
                    CONVERT(decimal(18, 2), SUM(CASE WHEN fis_meblag0 > 0 THEN fis_meblag0 ELSE 0 END)) AS DebitTotal,
                    CONVERT(decimal(18, 2), SUM(CASE WHEN fis_meblag0 < 0 THEN -fis_meblag0 ELSE 0 END)) AS CreditTotal,
                    MAX(fis_lastup_date) AS LastUpdatedAt,
                    MAX(CAST(fis_ticari_tip AS int)) AS CommercialType
                FROM dbo.MUHASEBE_FISLERI WITH (READUNCOMMITTED)
                WHERE fis_tarih >= @startDate
                  AND fis_tarih < @nextEndDate
                  AND (@warehouseNo IS NULL OR TRY_CONVERT(int, LTRIM(RTRIM(fis_sorumluluk_kodu))) = @warehouseNo)
                GROUP BY CAST(fis_tarih AS date), fis_sira_no
            )
            INSERT INTO @Slips
            SELECT
                s.SlipDate,
                s.SlipNo,
                s.WarehouseNo,
                s.ReferenceNo,
                s.LineCount,
                s.DebitTotal,
                s.CreditTotal,
                s.LastUpdatedAt,
                s.CommercialType,
                CASE
                    WHEN s.CommercialType = 1 AND s.ReferenceNo <> '' AND s.WarehouseNo IS NOT NULL
                    THEN COUNT(*) OVER (PARTITION BY s.SlipDate, s.WarehouseNo, s.ReferenceNo)
                    ELSE 1
                END AS RefDupCount
            FROM SlipAgg AS s;

            SELECT
                COUNT(*) AS TotalSlipCount,
                ISNULL(SUM(LineCount), 0) AS TotalLineCount,
                CONVERT(decimal(18, 2), ISNULL(SUM(DebitTotal), 0)) AS TotalDebit,
                CONVERT(decimal(18, 2), ISNULL(SUM(CreditTotal), 0)) AS TotalCredit,
                ISNULL(SUM(CASE WHEN ABS(DebitTotal - CreditTotal) > 0.01 THEN 1 ELSE 0 END), 0) AS UnbalancedCount,
                ISNULL(SUM(CASE WHEN DebitTotal <= 0.01 AND CreditTotal <= 0.01 THEN 1 ELSE 0 END), 0) AS ZeroCount,
                ISNULL(SUM(CASE WHEN RefDupCount > 1 THEN 1 ELSE 0 END), 0) AS DuplicateRefCount,
                ISNULL(SUM(CASE WHEN LastUpdatedAt IS NOT NULL AND LastUpdatedAt > DATEADD(DAY, 3, CAST(SlipDate AS datetime)) THEN 1 ELSE 0 END), 0) AS LateModifiedCount
            FROM @Slips;

            SELECT TOP 250
                SlipDate,
                SlipNo,
                WarehouseNo,
                ReferenceNo,
                LineCount,
                DebitTotal,
                CreditTotal,
                LastUpdatedAt,
                RefDupCount
            FROM @Slips
            WHERE ABS(DebitTotal - CreditTotal) > 0.01
               OR (DebitTotal <= 0.01 AND CreditTotal <= 0.01)
               OR RefDupCount > 1
               OR (LastUpdatedAt IS NOT NULL AND LastUpdatedAt > DATEADD(DAY, 3, CAST(SlipDate AS datetime)))
            ORDER BY
                CASE WHEN ABS(DebitTotal - CreditTotal) > 0.01 THEN 0 WHEN RefDupCount > 1 THEN 1 ELSE 2 END,
                SlipDate DESC,
                SlipNo DESC;
            """;

        await using var connection = CreateMikroConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.AddWithValue("@startDate", startDate);
        command.Parameters.AddWithValue("@nextEndDate", nextEndDate);
        command.Parameters.Add("@warehouseNo", SqlDbType.Int).Value = warehouseNo ?? (object)DBNull.Value;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        int totalSlips = 0, totalLines = 0, unbalanced = 0, zero = 0, dup = 0, lateMod = 0;
        decimal totalDebit = 0m, totalCredit = 0m;
        if (await reader.ReadAsync(cancellationToken))
        {
            totalSlips = reader.GetInt32(0);
            totalLines = reader.GetInt32(1);
            totalDebit = reader.GetDecimal(2);
            totalCredit = reader.GetDecimal(3);
            unbalanced = reader.GetInt32(4);
            zero = reader.GetInt32(5);
            dup = reader.GetInt32(6);
            lateMod = reader.GetInt32(7);
        }

        var anomalies = new List<YevmiyeFisAnomaliRowDto>();
        if (await reader.NextResultAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                var slipDate = reader.GetDateTime(0);
                var slipNo = reader.GetInt32(1);
                var whNo = reader.IsDBNull(2) ? (int?)null : reader.GetInt32(2);
                var refNo = reader.GetString(3);
                var lineCount = reader.GetInt32(4);
                var debit = reader.GetDecimal(5);
                var credit = reader.GetDecimal(6);
                var lastUp = reader.IsDBNull(7) ? (DateTime?)null : reader.GetDateTime(7);
                var refDupCount = reader.GetInt32(8);
                var diff = debit - credit;

                string anomalyType;
                string status;
                string issue;
                if (Math.Abs(diff) > AmountTolerance)
                {
                    anomalyType = "Unbalanced";
                    status = MonitoringStatus.Critical;
                    issue = $"Borc ({debit:N2}) ile Alacak ({credit:N2}) dengeli degil; fark {diff:N2} TL.";
                }
                else if (refDupCount > 1)
                {
                    anomalyType = "DuplicateRef";
                    status = MonitoringStatus.Critical;
                    issue = $"Ayni gun ve sube icin '{refNo}' referansiyla {refDupCount} mukerrer fis var.";
                }
                else if (debit <= AmountTolerance && credit <= AmountTolerance)
                {
                    anomalyType = "ZeroAmount";
                    status = MonitoringStatus.Warning;
                    issue = "Sifir tutarli / bos yevmiye fisi.";
                }
                else
                {
                    anomalyType = "LateModified";
                    status = MonitoringStatus.Warning;
                    issue = $"Fis tarihinden 3+ gun sonra ({lastUp:dd.MM.yyyy HH:mm}) guncellenmis.";
                }

                anomalies.Add(new YevmiyeFisAnomaliRowDto(
                    slipDate,
                    slipNo,
                    whNo,
                    refNo,
                    anomalyType,
                    lineCount,
                    debit,
                    credit,
                    diff,
                    lastUp,
                    status,
                    issue));
            }
        }

        return new JournalSlipHealthSnapshot(totalSlips, totalLines, totalDebit, totalCredit, unbalanced, zero, dup, lateMod, anomalies);
    }

    private async Task<ReverseBalanceSnapshot> LoadReverseBalanceAccountsAsync(
        DateTime startDate,
        DateTime nextEndDate,
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        const string sql = """
            DECLARE @Rev TABLE
            (
                AccountCode nvarchar(50) NOT NULL,
                AccountGroup nvarchar(3) NOT NULL,
                PeriodDebit decimal(18, 2) NOT NULL,
                PeriodCredit decimal(18, 2) NOT NULL,
                NetBalance decimal(18, 2) NOT NULL
            );

            INSERT INTO @Rev
            SELECT
                LTRIM(RTRIM(fis_hesap_kod)) AS AccountCode,
                LEFT(LTRIM(RTRIM(fis_hesap_kod)), 3) AS AccountGroup,
                CONVERT(decimal(18, 2), SUM(CASE WHEN fis_meblag0 > 0 THEN fis_meblag0 ELSE 0 END)) AS PeriodDebit,
                CONVERT(decimal(18, 2), SUM(CASE WHEN fis_meblag0 < 0 THEN -fis_meblag0 ELSE 0 END)) AS PeriodCredit,
                CONVERT(decimal(18, 2), SUM(ISNULL(fis_meblag0, 0))) AS NetBalance
            FROM dbo.MUHASEBE_FISLERI WITH (READUNCOMMITTED)
            WHERE fis_tarih >= @startDate
              AND fis_tarih < @nextEndDate
              AND LEFT(LTRIM(RTRIM(fis_hesap_kod)), 3) IN ('100', '102', '108')
              AND (@warehouseNo IS NULL OR TRY_CONVERT(int, LTRIM(RTRIM(fis_sorumluluk_kodu))) = @warehouseNo)
            GROUP BY LTRIM(RTRIM(fis_hesap_kod)), LEFT(LTRIM(RTRIM(fis_hesap_kod)), 3)
            HAVING SUM(ISNULL(fis_meblag0, 0)) < -100;

            SELECT COUNT(*) FROM @Rev;

            SELECT TOP 150 AccountCode, AccountGroup, PeriodDebit, PeriodCredit, NetBalance
            FROM @Rev
            ORDER BY NetBalance ASC;
            """;

        await using var connection = CreateMikroConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.AddWithValue("@startDate", startDate);
        command.Parameters.AddWithValue("@nextEndDate", nextEndDate);
        command.Parameters.Add("@warehouseNo", SqlDbType.Int).Value = warehouseNo ?? (object)DBNull.Value;

        var totalCount = 0;
        var rows = new List<MizanTersBakiyeRowDto>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (await reader.ReadAsync(cancellationToken))
        {
            totalCount = reader.GetInt32(0);
        }
        if (await reader.NextResultAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                var code = reader.GetString(0);
                var group = reader.GetString(1);
                var debit = reader.GetDecimal(2);
                var credit = reader.GetDecimal(3);
                var net = reader.GetDecimal(4);
                rows.Add(new MizanTersBakiyeRowDto(
                    code,
                    group,
                    debit,
                    credit,
                    net,
                    group == "100" ? MonitoringStatus.Critical : MonitoringStatus.Warning,
                    $"Aktif hesap ({group}) donem icinde alacak fazlasi ({net:N2} TL) veriyor; ters bakiye kontrol edilmeli."));
            }
        }
        return new ReverseBalanceSnapshot(totalCount, rows);
    }

    private async Task<InTransitSnapshot> LoadInTransitShipmentsAsync(
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        const string sql = """
            DECLARE @Transit TABLE
            (
                DocumentDate date NOT NULL,
                DocumentSerie nvarchar(30) NOT NULL,
                DocumentOrderNo int NOT NULL,
                SourceWarehouseNo int NOT NULL,
                SourceWarehouseName nvarchar(120) NOT NULL,
                LineCount int NOT NULL,
                TotalAmount decimal(18, 2) NOT NULL
            );

            INSERT INTO @Transit
            SELECT
                MIN(CAST(s.sth_tarih AS date)) AS DocumentDate,
                LTRIM(RTRIM(ISNULL(s.sth_evrakno_seri, ''))) AS DocumentSerie,
                s.sth_evrakno_sira AS DocumentOrderNo,
                s.sth_cikis_depo_no AS SourceWarehouseNo,
                ISNULL(d.dep_adi, CONCAT('Depo ', s.sth_cikis_depo_no)) AS SourceWarehouseName,
                COUNT(*) AS LineCount,
                CONVERT(decimal(18, 2), SUM(
                    ISNULL(s.sth_tutar, 0) + ISNULL(s.sth_vergi, 0)
                    - ISNULL(s.sth_iskonto1, 0) - ISNULL(s.sth_iskonto2, 0) - ISNULL(s.sth_iskonto3, 0)
                    - ISNULL(s.sth_iskonto4, 0) - ISNULL(s.sth_iskonto5, 0) - ISNULL(s.sth_iskonto6, 0)
                )) AS TotalAmount
            FROM dbo.STOK_HAREKETLERI AS s WITH (READUNCOMMITTED)
            LEFT JOIN dbo.DEPOLAR AS d WITH (READUNCOMMITTED)
                ON d.dep_no = s.sth_cikis_depo_no
            WHERE s.sth_evraktip = 17
              AND s.sth_giris_depo_no = 60
              AND s.sth_nakliyedurumu = 0
              AND s.sth_tarih >= DATEADD(DAY, -90, CAST(GETDATE() AS date))
              AND (@warehouseNo IS NULL OR s.sth_cikis_depo_no = @warehouseNo)
            GROUP BY s.sth_evrakno_seri, s.sth_evrakno_sira, s.sth_cikis_depo_no, d.dep_adi;

            SELECT
                COUNT(*) AS TotalCount,
                ISNULL(SUM(CASE WHEN DATEDIFF(DAY, DocumentDate, CAST(GETDATE() AS date)) >= 3 THEN 1 ELSE 0 END), 0) AS DelayedCount,
                CONVERT(decimal(18, 2), ISNULL(SUM(TotalAmount), 0)) AS TotalAmount
            FROM @Transit;

            SELECT TOP 250
                DocumentDate, DocumentSerie, DocumentOrderNo, SourceWarehouseNo, SourceWarehouseName, LineCount, TotalAmount
            FROM @Transit
            ORDER BY DocumentDate ASC, TotalAmount DESC;
            """;

        await using var connection = CreateMikroConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.Add("@warehouseNo", SqlDbType.Int).Value = warehouseNo ?? (object)DBNull.Value;

        int totalCount = 0, delayedCount = 0;
        decimal totalAmount = 0m;
        var rows = new List<YoldakiSevkRowDto>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (await reader.ReadAsync(cancellationToken))
        {
            totalCount = reader.GetInt32(0);
            delayedCount = reader.GetInt32(1);
            totalAmount = reader.GetDecimal(2);
        }
        if (await reader.NextResultAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                var docDate = reader.GetDateTime(0);
                var days = Math.Max(0, (DateTime.Today - docDate.Date).Days);
                var status = days >= 7
                    ? MonitoringStatus.Critical
                    : days >= 3 ? MonitoringStatus.Warning : MonitoringStatus.Waiting;
                var issue = days >= 3
                    ? $"{days} gundur yolda (depo 60) bekliyor; teslim alinmamis."
                    : "Yolda; normal teslim suresi icinde.";

                rows.Add(new YoldakiSevkRowDto(
                    docDate,
                    reader.GetString(1),
                    reader.GetInt32(2),
                    reader.GetInt32(3),
                    reader.GetString(4),
                    days,
                    reader.GetInt32(5),
                    reader.GetDecimal(6),
                    status,
                    issue));
            }
        }
        return new InTransitSnapshot(totalCount, delayedCount, totalAmount, rows);
    }

    private async Task<ReceivingReturnSnapshot> LoadUninvoicedReceivingAndReturnsAsync(
        DateTime startDate,
        DateTime nextEndDate,
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        const string sql = """
            DECLARE @Docs TABLE
            (
                MovementKind nvarchar(30) NOT NULL,
                DocumentDate date NOT NULL,
                DocumentSerie nvarchar(30) NOT NULL,
                DocumentOrderNo int NOT NULL,
                WarehouseNo int NOT NULL,
                WarehouseName nvarchar(120) NOT NULL,
                CustomerCode nvarchar(60) NOT NULL,
                LineCount int NOT NULL,
                TotalAmount decimal(18, 2) NOT NULL
            );

            INSERT INTO @Docs
            SELECT
                CASE WHEN s.sth_evraktip = 13 THEN 'MalKabulFaturasiz' ELSE 'AcikFirmaIadesi' END AS MovementKind,
                MIN(CAST(s.sth_tarih AS date)) AS DocumentDate,
                LTRIM(RTRIM(ISNULL(s.sth_evrakno_seri, ''))) AS DocumentSerie,
                s.sth_evrakno_sira AS DocumentOrderNo,
                CASE WHEN s.sth_evraktip = 13 THEN s.sth_giris_depo_no ELSE s.sth_cikis_depo_no END AS WarehouseNo,
                ISNULL(d.dep_adi, CONCAT('Depo ', CASE WHEN s.sth_evraktip = 13 THEN s.sth_giris_depo_no ELSE s.sth_cikis_depo_no END)) AS WarehouseName,
                LTRIM(RTRIM(ISNULL(MAX(s.sth_cari_kodu), ''))) AS CustomerCode,
                COUNT(*) AS LineCount,
                CONVERT(decimal(18, 2), SUM(
                    ISNULL(s.sth_tutar, 0) + ISNULL(s.sth_vergi, 0)
                    - ISNULL(s.sth_iskonto1, 0) - ISNULL(s.sth_iskonto2, 0) - ISNULL(s.sth_iskonto3, 0)
                    - ISNULL(s.sth_iskonto4, 0) - ISNULL(s.sth_iskonto5, 0) - ISNULL(s.sth_iskonto6, 0)
                )) AS TotalAmount
            FROM dbo.STOK_HAREKETLERI AS s WITH (READUNCOMMITTED)
            LEFT JOIN dbo.DEPOLAR AS d WITH (READUNCOMMITTED)
                ON d.dep_no = CASE WHEN s.sth_evraktip = 13 THEN s.sth_giris_depo_no ELSE s.sth_cikis_depo_no END
            WHERE s.sth_tarih >= @startDate
              AND s.sth_tarih < @nextEndDate
              AND (
                  (s.sth_evraktip = 13 AND s.sth_tip = 0 AND (@warehouseNo IS NULL OR s.sth_giris_depo_no = @warehouseNo))
                  OR
                  (s.sth_evraktip = 1 AND s.sth_normal_iade = 1 AND (@warehouseNo IS NULL OR s.sth_cikis_depo_no = @warehouseNo))
              )
              AND (s.sth_fat_uid IS NULL OR s.sth_fat_uid = '00000000-0000-0000-0000-000000000000')
            GROUP BY
                CASE WHEN s.sth_evraktip = 13 THEN 'MalKabulFaturasiz' ELSE 'AcikFirmaIadesi' END,
                s.sth_evrakno_seri,
                s.sth_evrakno_sira,
                CASE WHEN s.sth_evraktip = 13 THEN s.sth_giris_depo_no ELSE s.sth_cikis_depo_no END,
                d.dep_adi;

            SELECT
                ISNULL(SUM(CASE WHEN MovementKind = 'MalKabulFaturasiz' THEN 1 ELSE 0 END), 0) AS RecCount,
                CONVERT(decimal(18, 2), ISNULL(SUM(CASE WHEN MovementKind = 'MalKabulFaturasiz' THEN TotalAmount ELSE 0 END), 0)) AS RecAmount,
                ISNULL(SUM(CASE WHEN MovementKind = 'AcikFirmaIadesi' THEN 1 ELSE 0 END), 0) AS RetCount,
                CONVERT(decimal(18, 2), ISNULL(SUM(CASE WHEN MovementKind = 'AcikFirmaIadesi' THEN TotalAmount ELSE 0 END), 0)) AS RetAmount
            FROM @Docs;

            SELECT TOP 250
                MovementKind, DocumentDate, DocumentSerie, DocumentOrderNo, WarehouseNo, WarehouseName, CustomerCode, LineCount, TotalAmount
            FROM @Docs
            ORDER BY TotalAmount DESC;
            """;

        await using var connection = CreateMikroConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.AddWithValue("@startDate", startDate);
        command.Parameters.AddWithValue("@nextEndDate", nextEndDate);
        command.Parameters.Add("@warehouseNo", SqlDbType.Int).Value = warehouseNo ?? (object)DBNull.Value;

        int recCount = 0, retCount = 0;
        decimal recAmount = 0m, retAmount = 0m;
        var rows = new List<MalKabulIadeEtkiRowDto>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (await reader.ReadAsync(cancellationToken))
        {
            recCount = reader.GetInt32(0);
            recAmount = reader.GetDecimal(1);
            retCount = reader.GetInt32(2);
            retAmount = reader.GetDecimal(3);
        }
        if (await reader.NextResultAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                var kind = reader.GetString(0);
                var docDate = reader.GetDateTime(1);
                var age = Math.Max(0, (DateTime.Today - docDate.Date).Days);
                var status = age >= 7 ? MonitoringStatus.Critical : MonitoringStatus.Warning;
                var issue = kind == "MalKabulFaturasiz"
                    ? "Mal kabul irsaliyesi henuz alis faturasi ile eslesmemis (153/320 acik)."
                    : "Firma iade irsaliyesi henuz iade faturasi ile kapatilmamis.";

                rows.Add(new MalKabulIadeEtkiRowDto(
                    kind,
                    docDate,
                    reader.GetString(2),
                    reader.GetInt32(3),
                    reader.GetInt32(4),
                    reader.GetString(5),
                    reader.GetString(6),
                    reader.GetInt32(7),
                    reader.GetDecimal(8),
                    status,
                    issue));
            }
        }
        return new ReceivingReturnSnapshot(recCount, recAmount, retCount, retAmount, rows);
    }

    private async Task<AxataFailureSnapshot> LoadAuthAxataFailuresAsync(
        DateTime startDate,
        DateTime nextEndDate,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT COUNT(*)
            FROM dbo.axata_synchronization_document_states WITH (READUNCOMMITTED)
            WHERE last_failed_at_utc >= @startDateUtc
              AND last_failed_at_utc < @nextEndDateUtc;

            SELECT TOP 250
                ISNULL(task_code, '') AS TaskCode,
                ISNULL(document_key, '') AS DocumentKey,
                ISNULL(failure_count, 0) AS FailureCount,
                first_failed_at_utc,
                last_failed_at_utc,
                ISNULL(last_error, '') AS LastError
            FROM dbo.axata_synchronization_document_states WITH (READUNCOMMITTED)
            WHERE last_failed_at_utc >= @startDateUtc
              AND last_failed_at_utc < @nextEndDateUtc
            ORDER BY last_failed_at_utc DESC;
            """;

        await using var connection = CreateAuthConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.Add("@startDateUtc", SqlDbType.DateTime2).Value = ToTurkeyUtc(startDate);
        command.Parameters.Add("@nextEndDateUtc", SqlDbType.DateTime2).Value = ToTurkeyUtc(nextEndDate);

        var totalCount = 0;
        var rows = new List<AxataSenkronAnomaliRowDto>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (await reader.ReadAsync(cancellationToken))
        {
            totalCount = reader.GetInt32(0);
        }
        if (await reader.NextResultAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                var failCount = reader.GetInt32(2);
                rows.Add(new AxataSenkronAnomaliRowDto(
                    reader.GetString(0),
                    reader.GetString(1),
                    failCount,
                    reader.IsDBNull(3) ? null : reader.GetDateTime(3),
                    reader.IsDBNull(4) ? null : reader.GetDateTime(4),
                    reader.GetString(5),
                    failCount >= 5 ? MonitoringStatus.Critical : MonitoringStatus.Warning));
            }
        }
        return new AxataFailureSnapshot(totalCount, rows);
    }

    private sealed record JournalSlipHealthSnapshot(
        int TotalSlipCount,
        int TotalLineCount,
        decimal TotalDebit,
        decimal TotalCredit,
        int UnbalancedCount,
        int ZeroCount,
        int DuplicateRefCount,
        int LateModifiedCount,
        IReadOnlyList<YevmiyeFisAnomaliRowDto> Anomalies);

    private sealed record ReverseBalanceSnapshot(int TotalCount, IReadOnlyList<MizanTersBakiyeRowDto> Items);

    private sealed record InTransitSnapshot(int TotalCount, int DelayedCount, decimal TotalAmount, IReadOnlyList<YoldakiSevkRowDto> Items);

    private sealed record ReceivingReturnSnapshot(
        int UninvoicedReceivingCount,
        decimal UninvoicedReceivingAmount,
        int OpenCompanyReturnCount,
        decimal OpenCompanyReturnAmount,
        IReadOnlyList<MalKabulIadeEtkiRowDto> Items);

    private sealed record AxataFailureSnapshot(int TotalCount, IReadOnlyList<AxataSenkronAnomaliRowDto> Items);
}
