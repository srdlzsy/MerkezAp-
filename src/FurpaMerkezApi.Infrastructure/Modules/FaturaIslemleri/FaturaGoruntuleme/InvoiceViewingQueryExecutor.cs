using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using System.Text.Json;
using System.Globalization;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.FaturaIslemleri.FaturaGoruntuleme;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace FurpaMerkezApi.Infrastructure.Modules.FaturaIslemleri.FaturaGoruntuleme;

public sealed partial class InvoiceViewingQueryExecutor(
    AuthDbContext authDbContext,
    IClock clock,
    IConfiguration? configuration = null,
    ILogger<InvoiceViewingQueryExecutor>? logger = null)
{
    public async Task<InvoiceViewingListResponse> ListAsync(
        InvoiceViewingListRequest request,
        CancellationToken cancellationToken)
    {
        ValidateListRequest(request);

        var query = BuildListQuery(request);

        if (request.IsProcessed.HasValue)
        {
            query = query.Where(item => item.IsProcessed == request.IsProcessed.Value);
        }

        if (request.IsPrinted.HasValue)
        {
            query = query.Where(item => item.IsPrinted == request.IsPrinted.Value);
        }

        query = ApplySearchQuery(query, request);

        var started = Stopwatch.GetTimestamp();
        // Use the same Mikro matching window on every page, including searches outside the selected dates.
        var searchPage = request.Paginate && HasTextSearchCriteria(request) && authDbContext.Database.IsSqlServer()
            ? await InvoiceSearchPage.LoadAsync(authDbContext, query, request.PageNumber, request.PageSize, cancellationToken)
            : null;
        if (searchPage is not null)
        {
            if (searchPage.Ids.Count == 0)
                return new InvoiceViewingListResponse(searchPage.Count, request.PageNumber, request.PageSize, []);
            query = authDbContext.UyumsoftInboxInvoices.AsNoTracking().Where(x => searchPage.Ids.Contains(x.Id));
        }

        var summary = request.Paginate && searchPage is null
            ? await query.GroupBy(_ => 1).Select(g => new
            {
                Count = g.Count(),
                First = g.Min(x => x.InvoiceDate ?? x.CreateDate),
                Last = g.Max(x => x.InvoiceDate ?? x.CreateDate)
            }).SingleOrDefaultAsync(cancellationToken)
            : null;

        query = query
            .OrderByDescending(item => item.InvoiceDate ?? item.CreateDate)
            .ThenByDescending(item => item.CreateDate)
            .ThenByDescending(item => item.DocumentId)
            .ThenByDescending(item => item.Id);
        if (request.Paginate && searchPage is null)
        {
            query = query.Skip((request.PageNumber - 1) * request.PageSize).Take(request.PageSize);
        }

        var items = await query
            .Select(item => new InvoiceViewingListItemDto(
                item.DocumentId,
                item.InvoiceId,
                item.CustomerTitle.ToUpper(),
                item.CustomerTcknVkn,
                item.CreateDate,
                item.InvoiceDate,
                item.InvoiceType,
                item.InvoiceTotal,
                item.DespatchId,
                item.IsProcessed,
                item.IsPrinted,
                item.IsStandard,
                item.StatusCode,
                item.Status != string.Empty
                    ? item.Status
                    : item.StatusCode == "1000"
                        ? "Onaylandi"
                        : item.StatusCode == "1100"
                            ? "Onay Bekliyor"
                            : item.StatusCode == "1200"
                                ? "Reddedildi"
                                : item.StatusCode == "1300"
                                    ? "Iade Edildi"
                                    : item.StatusCode == "1400"
                                        ? "E-Arsiv Iptal"
                                        : item.StatusCode == "2000"
                                            ? "Hata"
                                            : item.StatusCode == string.Empty
                                                ? "Bilinmiyor"
                                                : item.StatusCode,
                item.EnvelopeIdentifier,
                item.EnvelopeStatusCode ?? string.Empty,
                item.Message,
                item.TaxTotal,
                item.TaxExclusiveAmount,
                item.DocumentCurrencyCode,
                item.ExchangeRate,
                item.OrderDocumentId,
                item.IsArchived,
                item.InvoiceTipType,
                item.InvoiceTipTypeCode,
                item.IsSeen,
                null,
                null,
                null,
                null,
                null))
            .ToListAsync(cancellationToken);

        var authMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var mikroStarted = Stopwatch.GetTimestamp();
        if (request.CheckMikroStatus)
        {
            items = await EnrichWithMikroStatusAsync(items, searchPage?.First ?? summary?.First, searchPage?.Last ?? summary?.Last,
                request.StartDate, request.EndDate, cancellationToken);
        }

        var totalCount = searchPage?.Count ?? summary?.Count ?? items.Count;
        var mikroMs = Stopwatch.GetElapsedTime(mikroStarted).TotalMilliseconds;
        if (authMs + mikroMs >= 1000)
        {
            logger?.LogInformation(
                "Gelen faturalar yavaş. AuthMs={AuthMs:F0} MikroMs={MikroMs:F0} Satır={Rows} Toplam={Total}",
                authMs, mikroMs, items.Count, totalCount);
        }

        return new InvoiceViewingListResponse(
            totalCount,
            request.Paginate ? request.PageNumber : 1,
            request.Paginate ? request.PageSize : totalCount,
            items);
    }

    public async Task<InvoiceViewingListItemDto> GetByDocumentIdAsync(
        string documentId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(documentId))
        {
            throw new ArgumentException("Document id is required.", nameof(documentId));
        }

        var normalizedDocumentId = documentId.Trim();
        var entity = await authDbContext.UyumsoftInboxInvoices
            .AsNoTracking()
            .SingleOrDefaultAsync(invoice => invoice.DocumentId == normalizedDocumentId, cancellationToken);
        var item = entity is null ? null : MapItem(entity);

        return item
               ?? throw new KeyNotFoundException($"Invoice viewing document was not found for documentId {documentId}.");
    }

    public async Task<InvoiceViewingRenderContext> GetRenderContextByLookupIdAsync(
        string documentId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(documentId))
        {
            throw new ArgumentException("Document id is required.", nameof(documentId));
        }

        var normalizedDocumentId = documentId.Trim();
        var entities = await authDbContext.UyumsoftInboxInvoices
            .AsNoTracking()
            .Where(invoice =>
                invoice.DocumentId == normalizedDocumentId ||
                invoice.InvoiceId == normalizedDocumentId ||
                invoice.ServiceDocumentId == normalizedDocumentId ||
                invoice.LocalDocumentId == normalizedDocumentId)
            .OrderByDescending(invoice => invoice.DocumentId == normalizedDocumentId)
            .ThenByDescending(invoice => invoice.InvoiceId == normalizedDocumentId)
            .ThenByDescending(invoice => invoice.ServiceDocumentId == normalizedDocumentId)
            .ThenByDescending(invoice => invoice.LocalDocumentId == normalizedDocumentId)
            .ThenByDescending(invoice => invoice.UpdatedAtUtc)
            .ThenBy(invoice => invoice.Id)
            .Take(5)
            .ToListAsync(cancellationToken);
        var entity = entities
            .OrderByDescending(invoice => string.Equals(invoice.DocumentId, normalizedDocumentId, StringComparison.Ordinal))
            .ThenByDescending(invoice => string.Equals(invoice.InvoiceId, normalizedDocumentId, StringComparison.Ordinal))
            .ThenByDescending(invoice => string.Equals(invoice.ServiceDocumentId, normalizedDocumentId, StringComparison.Ordinal))
            .ThenByDescending(invoice => string.Equals(invoice.LocalDocumentId, normalizedDocumentId, StringComparison.Ordinal))
            .FirstOrDefault();

        return entity is null
            ? throw new KeyNotFoundException($"Invoice viewing document was not found for documentId {documentId}.")
            : new InvoiceViewingRenderContext(
                MapItem(entity),
                BuildLookupCandidates(normalizedDocumentId, entity));
    }

    public async Task<InvoiceViewingListItemDto> UpdatePrintedStateAsync(
        string documentId,
        bool isPrinted,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(documentId))
        {
            throw new ArgumentException("Document id is required.", nameof(documentId));
        }

        var normalizedDocumentId = documentId.Trim();
        var entity = await authDbContext.UyumsoftInboxInvoices
            .SingleOrDefaultAsync(invoice => invoice.DocumentId == normalizedDocumentId, cancellationToken);

        if (entity is null)
        {
            throw new KeyNotFoundException($"Invoice viewing document was not found for documentId {documentId}.");
        }

        entity.SetPrintedState(isPrinted, clock.UtcNow);
        await authDbContext.SaveChangesAsync(cancellationToken);

        return MapItem(entity);
    }

    private static InvoiceViewingListItemDto MapItem(UyumsoftInboxInvoice item) =>
        new(
            item.DocumentId,
            item.InvoiceId,
            NormalizeCustomerTitle(item.CustomerTitle),
            item.CustomerTcknVkn,
            item.CreateDate,
            item.InvoiceDate,
            item.InvoiceType,
            item.InvoiceTotal,
            item.DespatchId,
            item.IsProcessed,
            item.IsPrinted,
            item.IsStandard,
            item.StatusCode,
            string.IsNullOrWhiteSpace(item.Status) ? MapStatus(item.StatusCode) : item.Status,
            item.EnvelopeIdentifier,
            item.EnvelopeStatusCode ?? string.Empty,
            item.Message,
            item.TaxTotal,
            item.TaxExclusiveAmount,
            item.DocumentCurrencyCode,
            item.ExchangeRate,
            item.OrderDocumentId,
            item.IsArchived,
            item.InvoiceTipType,
            item.InvoiceTipTypeCode,
            item.IsSeen);

    private static IReadOnlyCollection<string> BuildLookupCandidates(
        string requestedDocumentId,
        UyumsoftInboxInvoice item) =>
        new[]
            {
                item.DocumentId,
                item.ServiceDocumentId,
                item.LocalDocumentId,
                item.InvoiceId,
                requestedDocumentId
            }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static void ValidateListRequest(InvoiceViewingListRequest request)
    {
        if (request.Paginate && (request.PageSize is < 1 or > 500 ||
            ((long)request.PageNumber - 1) * request.PageSize > int.MaxValue))
        {
            throw new ArgumentException("Geçersiz sayfa aralığı. Sayfa boyutu 1-500 olmalı.", nameof(request.PageSize));
        }

        if (request.PageNumber <= 0)
        {
            throw new ArgumentException("Page number must be greater than zero.", nameof(request.PageNumber));
        }

        if (request.EndDate.Date < request.StartDate.Date)
        {
            throw new ArgumentException("End date can not be earlier than start date.", nameof(request.EndDate));
        }

        if (request.MinInvoiceTotal.HasValue &&
            request.MaxInvoiceTotal.HasValue &&
            request.MaxInvoiceTotal.Value < request.MinInvoiceTotal.Value)
        {
            throw new ArgumentException("Maximum invoice total can not be lower than minimum invoice total.", nameof(request.MaxInvoiceTotal));
        }
    }

    private static string NormalizeCustomerTitle(string value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : value.ToUpper(CultureInfo.GetCultureInfo("tr-TR"));

    private static string MapStatus(string statusCode)
    {
        if (int.TryParse(statusCode, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedStatus))
        {
            return parsedStatus switch
            {
                1000 => "Onaylandi",
                1100 => "Onay Bekliyor",
                1200 => "Reddedildi",
                1300 => "Iade Edildi",
                1400 => "E-Arsiv Iptal",
                2000 => "Hata",
                _ => "Bilinmiyor"
            };
        }

        return string.IsNullOrWhiteSpace(statusCode)
            ? "Bilinmiyor"
            : statusCode;
    }

    private static bool TryParseDate(string value, out DateTime parsedDate) =>
        DateTime.TryParse(
            value,
            CultureInfo.GetCultureInfo("tr-TR"),
            DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeLocal,
            out parsedDate) ||
        DateTime.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeLocal,
            out parsedDate);

    private static bool TryParseDecimal(string value, out decimal parsedDecimal) =>
        decimal.TryParse(
            value,
            NumberStyles.Number | NumberStyles.AllowCurrencySymbol,
            CultureInfo.GetCultureInfo("tr-TR"),
            out parsedDecimal) ||
        decimal.TryParse(
            value,
            NumberStyles.Number | NumberStyles.AllowCurrencySymbol,
            CultureInfo.InvariantCulture,
            out parsedDecimal);

    private async Task<List<InvoiceViewingListItemDto>> EnrichWithMikroStatusAsync(
        List<InvoiceViewingListItemDto> items,
        DateTime? first,
        DateTime? last,
        DateTime requestStartDate,
        DateTime requestEndDate,
        CancellationToken cancellationToken)
    {
        if (items.Count == 0)
        {
            return items;
        }

        var mikroConnectionString = configuration?.GetConnectionString("MikroConnection");
        if (string.IsNullOrWhiteSpace(mikroConnectionString))
        {
            return items;
        }

        try
        {
            var effectiveDates = items
                .Select(i => (i.InvoiceDate ?? i.CreateDate)?.Date)
                .Where(d => d.HasValue)
                .Select(d => d!.Value)
                .ToArray();

            var minDate = first?.Date ?? (effectiveDates.Length > 0 ? effectiveDates.Min() : requestStartDate.Date);
            var maxDate = last?.Date ?? (effectiveDates.Length > 0 ? effectiveDates.Max() : requestEndDate.Date);

            var scanStart = minDate.AddDays(-15);
            var scanEndExclusive = maxDate.AddDays(46);
            var todayPlusOne = clock.UtcNow.AddHours(3).Date.AddDays(1);
            if (todayPlusOne > scanEndExclusive && (todayPlusOne - maxDate).TotalDays <= 90)
            {
                scanEndExclusive = todayPlusOne;
            }

            var index = await LoadMikroPurchaseIndexAsync(
                mikroConnectionString,
                items,
                scanStart,
                scanEndExclusive,
                cancellationToken);

            return items.Select(item =>
            {
                var matched = index.FindMatch(item.DocumentId, item.InvoiceId, item.CustomerTcknVkn);
                if (matched is null)
                {
                    return item with
                    {
                        IsProcessedInMikro = false
                    };
                }

                return item with
                {
                    IsProcessedInMikro = true,
                    MikroDocumentNo = matched.DocumentNo,
                    MikroDocumentDate = matched.DocumentDate,
                    MikroTotal = matched.TotalAmount,
                    MikroAmountDifference = item.InvoiceTotal - matched.TotalAmount
                };
            }).ToList();
        }
        catch (Exception exception) when (cancellationToken.IsCancellationRequested &&
            exception is OperationCanceledException or System.Data.Common.DbException)
        {
            throw new OperationCanceledException("Invoice Mikro status lookup was canceled.", exception, cancellationToken);
        }
        catch (Exception exception)
        {
            logger?.LogWarning(
                exception,
                "Fatura goruntuleme Mikro islenme kontrolu yapilamadi; AuthDb is_processed degeri kullanildi.");
            return items;
        }
    }

    private readonly record struct PurchaseLookup(
        string ConnectionString, DateTime Start, DateTime EndExclusive, int Timeout,
        string Uuids, string Invoices, string Orders);

    // Share only identical, in-flight SELECTs. No completed invoice status is cached.
    private static readonly ConcurrentDictionary<PurchaseLookup, Lazy<Task<MikroPurchaseIndex>>> PendingPurchases = new();

    private async Task<MikroPurchaseIndex> LoadMikroPurchaseIndexAsync(
        string connectionString,
        IReadOnlyList<InvoiceViewingListItemDto> items,
        DateTime startDate,
        DateTime nextEndDate,
        CancellationToken cancellationToken)
    {
        // A key wider than the corresponding Mikro column must not be truncated to another invoice's key.
        static string[] Keys(IEnumerable<string?> values, int width) => values
            .Select(value => value?.Trim())
            .OfType<string>()
            .Where(value => value.Length > 0 && value.Length <= width)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

        var uuids = Keys(items.Select(item => item.DocumentId), 40);
        var invoices = Keys(items.Select(item => item.InvoiceId), 50);
        if (uuids.Length == 0 && invoices.Length == 0) return new MikroPurchaseIndex();
        var orders = invoices.Select(InvoiceOrder).Where(order => order > 0).Distinct().Order().ToArray();
        var lookup = new PurchaseLookup(connectionString, startDate, nextEndDate,
            Math.Clamp(configuration?.GetValue<int?>("DatabaseCommandTimeouts:MikroReadSeconds") ?? 120, 30, 600),
            JsonSerializer.Serialize(uuids), JsonSerializer.Serialize(invoices), JsonSerializer.Serialize(orders));

        var own = new Lazy<Task<MikroPurchaseIndex>>(() => ReadPurchasesAsync(lookup, cancellationToken));
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = PendingPurchases.GetOrAdd(lookup, own);
            try
            {
                if (current == own) return await own.Value;
                return await current.Value.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (current != own && !cancellationToken.IsCancellationRequested)
            {
                // The owner disconnected. Remaining callers elect a new owner.
                PendingPurchases.TryRemove(new(lookup, current));
            }
            finally
            {
                if (current == own) PendingPurchases.TryRemove(new(lookup, own));
            }
        }
    }

    private static async Task<MikroPurchaseIndex> ReadPurchasesAsync(PurchaseLookup lookup, CancellationToken cancellationToken)
    {
        // Deduplicate under the comparison collation before joining. A movement matching
        // several keys (or case variants) must still contribute to the amount exactly once.
        const string sql = """
            SELECT
                LTRIM(RTRIM(ISNULL(c.cha_evrakno_seri, ''))) AS DocumentSerie,
                ISNULL(c.cha_evrakno_sira, 0) AS DocumentOrderNo,
                LTRIM(RTRIM(ISNULL(c.cha_belge_no, ''))) AS DocumentNo,
                LTRIM(RTRIM(ISNULL(c.cha_uuid, ''))) AS Uuid,
                LTRIM(RTRIM(ISNULL(h.cari_vdaire_no, ''))) AS CustomerVkn,
                CONVERT(decimal(18, 2), SUM(ISNULL(c.cha_meblag, 0))) AS TotalAmount,
                MIN(CAST(c.cha_tarihi AS date)) AS DocumentDate
            FROM (
                SELECT cha_evrakno_seri, cha_evrakno_sira, cha_belge_no, cha_uuid, cha_meblag, cha_tarihi, cha_kod
                FROM dbo.CARI_HESAP_HAREKETLERI AS m WITH (READUNCOMMITTED)
                LEFT JOIN (
                    SELECT DISTINCT [value] COLLATE Latin1_General_100_CI_AS AS uuidKey
                    FROM OPENJSON(@uuids) WITH ([value] nvarchar(40) '$')
                ) AS u ON u.uuidKey = LTRIM(RTRIM(m.cha_uuid)) COLLATE Latin1_General_100_CI_AS
                LEFT JOIN (
                    SELECT DISTINCT [value] COLLATE Latin1_General_100_CI_AS AS invoiceKey
                    FROM OPENJSON(@invoices) WITH ([value] nvarchar(50) '$')
                ) AS i ON i.invoiceKey = LTRIM(RTRIM(m.cha_belge_no)) COLLATE Latin1_General_100_CI_AS
                LEFT JOIN (
                    SELECT DISTINCT [value] AS orderKey
                    FROM OPENJSON(@orders) WITH ([value] int '$')
                ) AS o ON o.orderKey = m.cha_evrakno_sira
                WHERE m.cha_tarihi IS NOT NULL AND m.cha_tarihi >= @startDate AND m.cha_tarihi < @nextEndDate
                  AND m.cha_evrak_tip IN (0, 61) AND ISNULL(m.cha_iptal, 0) = 0
                  AND (u.uuidKey IS NOT NULL OR i.invoiceKey IS NOT NULL OR o.orderKey IS NOT NULL)
            ) AS c
            LEFT JOIN dbo.CARI_HESAPLAR AS h WITH (READUNCOMMITTED) ON h.cari_kod = c.cha_kod
            GROUP BY
                LTRIM(RTRIM(ISNULL(c.cha_evrakno_seri, ''))),
                ISNULL(c.cha_evrakno_sira, 0),
                LTRIM(RTRIM(ISNULL(c.cha_belge_no, ''))),
                LTRIM(RTRIM(ISNULL(c.cha_uuid, ''))),
                LTRIM(RTRIM(ISNULL(h.cari_vdaire_no, '')))
            OPTION (RECOMPILE);
            """;

        await using var connection = new SqlConnection(lookup.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = lookup.Timeout };
        command.Parameters.Add("@startDate", SqlDbType.DateTime).Value = lookup.Start;
        command.Parameters.Add("@nextEndDate", SqlDbType.DateTime).Value = lookup.EndExclusive;
        command.Parameters.Add("@uuids", SqlDbType.NVarChar, -1).Value = lookup.Uuids;
        command.Parameters.Add("@invoices", SqlDbType.NVarChar, -1).Value = lookup.Invoices;
        command.Parameters.Add("@orders", SqlDbType.NVarChar, -1).Value = lookup.Orders;

        var index = new MikroPurchaseIndex();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            index.Add(
                reader.GetString(0),
                reader.GetInt32(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetDecimal(5),
                reader.IsDBNull(6) ? null : reader.GetDateTime(6));
        }

        return index;
    }

    private static int InvoiceOrder(string? invoiceId) =>
        invoiceId is { Length: 16 } && int.TryParse(invoiceId.AsSpan(7, 9), out var orderNo) ? orderNo : 0;

    private sealed record MikroPurchaseMatch(string DocumentNo, decimal TotalAmount, DateTime? DocumentDate);

    private sealed class MikroPurchaseIndex
    {
        private readonly Dictionary<string, MikroPurchaseMatch> _byUuid = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, MikroPurchaseMatch> _byDocumentNo = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, MikroPurchaseMatch> _byDocumentNoAndVkn = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, MikroPurchaseMatch> _byPrefixVknOrder = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, MikroPurchaseMatch> _byExactSerieOrder = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _ambiguousUuids = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _ambiguousDocumentNos = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _ambiguousDocumentNoAndVknKeys = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _ambiguousPrefixVknOrderKeys = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _ambiguousExactSerieOrders = new(StringComparer.OrdinalIgnoreCase);

        public void Add(
            string serie,
            int orderNo,
            string belgeNo,
            string uuid,
            string customerVkn,
            decimal totalAmount,
            DateTime? documentDate)
        {
            var docLabel = !string.IsNullOrWhiteSpace(belgeNo)
                ? belgeNo
                : orderNo > 0 ? $"{serie}/{orderNo}" : serie;
            var entry = new MikroPurchaseMatch(docLabel, totalAmount, documentDate);

            if (!string.IsNullOrWhiteSpace(uuid))
            {
                AddUnique(_byUuid, _ambiguousUuids, uuid, entry);
            }
            if (!string.IsNullOrWhiteSpace(belgeNo))
            {
                AddUnique(_byDocumentNo, _ambiguousDocumentNos, belgeNo, entry);
                if (!string.IsNullOrWhiteSpace(customerVkn))
                {
                    AddUnique(
                        _byDocumentNoAndVkn,
                        _ambiguousDocumentNoAndVknKeys,
                        $"{belgeNo}|{customerVkn}",
                        entry);
                }
            }
            if (!string.IsNullOrWhiteSpace(serie) && orderNo > 0)
            {
                AddUnique(
                    _byExactSerieOrder,
                    _ambiguousExactSerieOrders,
                    $"{serie}|{orderNo}",
                    entry);
                var prefix5 = serie.Length >= 5 ? serie[..5] : serie;
                if (!string.IsNullOrWhiteSpace(customerVkn))
                {
                    AddUnique(
                        _byPrefixVknOrder,
                        _ambiguousPrefixVknOrderKeys,
                        $"{prefix5}|{customerVkn}|{orderNo}",
                        entry);
                }
            }
        }

        public MikroPurchaseMatch? FindMatch(string? uuid, string? invoiceId, string? customerVkn)
        {
            var trimmedUuid = uuid?.Trim();
            if (!string.IsNullOrWhiteSpace(trimmedUuid) && _byUuid.TryGetValue(trimmedUuid, out var byUuid))
            {
                return byUuid;
            }

            var trimmedInvoiceId = invoiceId?.Trim();
            var trimmedVkn = customerVkn?.Trim();
            if (!string.IsNullOrWhiteSpace(trimmedInvoiceId)
                && !string.IsNullOrWhiteSpace(trimmedVkn)
                && _byDocumentNoAndVkn.TryGetValue($"{trimmedInvoiceId}|{trimmedVkn}", out var byDocAndVkn))
            {
                return byDocAndVkn;
            }
            if (!string.IsNullOrWhiteSpace(trimmedInvoiceId) && _byDocumentNo.TryGetValue(trimmedInvoiceId, out var byDoc))
            {
                return byDoc;
            }

            var orderNo = InvoiceOrder(trimmedInvoiceId);
            if (trimmedInvoiceId != null && orderNo > 0)
            {
                var prefix5 = string.Concat(trimmedInvoiceId.AsSpan(0, 3), trimmedInvoiceId.AsSpan(5, 2));
                if (!string.IsNullOrWhiteSpace(trimmedVkn)
                    && _byPrefixVknOrder.TryGetValue($"{prefix5}|{trimmedVkn}|{orderNo}", out var byVkn))
                {
                    return byVkn;
                }
                if (_byExactSerieOrder.TryGetValue($"{prefix5}|{orderNo}", out var byExact))
                {
                    return byExact;
                }
            }

            return null;
        }

        private static void AddUnique(
            IDictionary<string, MikroPurchaseMatch> index,
            ISet<string> ambiguousKeys,
            string key,
            MikroPurchaseMatch value)
        {
            if (ambiguousKeys.Contains(key))
            {
                return;
            }

            if (index.TryGetValue(key, out var existing) && existing != value)
            {
                index.Remove(key);
                ambiguousKeys.Add(key);
                return;
            }

            index.TryAdd(key, value);
        }
    }
}

public sealed record InvoiceViewingRenderContext(
    InvoiceViewingListItemDto Summary,
    IReadOnlyCollection<string> LookupIds);
