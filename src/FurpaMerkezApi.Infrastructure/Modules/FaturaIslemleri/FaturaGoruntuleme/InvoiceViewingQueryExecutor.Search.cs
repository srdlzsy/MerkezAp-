using FurpaMerkezApi.Application.Modules.FaturaIslemleri.FaturaGoruntuleme;
using FurpaMerkezApi.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FurpaMerkezApi.Infrastructure.Modules.FaturaIslemleri.FaturaGoruntuleme;

public sealed partial class InvoiceViewingQueryExecutor
{
    private IQueryable<UyumsoftInboxInvoice> ApplySearchQuery(
        IQueryable<UyumsoftInboxInvoice> query,
        InvoiceViewingListRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.SearchText))
        {
            return query;
        }

        var searchText = request.SearchText.Trim();
        var pattern = BuildLikePattern(searchText);

        return request.SearchField switch
        {
            InvoiceViewingSearchField.InvoiceDate =>
                TryParseDate(searchText, out var invoiceDate)
                    ? ApplyEffectiveDateFilter(query, invoiceDate)
                    : query.Where(_ => false),
            InvoiceViewingSearchField.InvoiceId =>
                query.Where(item => EF.Functions.Like(FoldSearchText ? item.InvoiceId.ToUpper() : item.InvoiceId, pattern)),
            InvoiceViewingSearchField.DocumentId =>
                query.Where(item => EF.Functions.Like(FoldSearchText ? item.DocumentId.ToUpper() : item.DocumentId, pattern)),
            InvoiceViewingSearchField.CustomerTitle =>
                query.Where(item => EF.Functions.Like(FoldSearchText ? item.CustomerTitle.ToUpper() : item.CustomerTitle, pattern)),
            InvoiceViewingSearchField.CustomerTcknVkn =>
                query.Where(item => EF.Functions.Like(FoldSearchText ? item.CustomerTcknVkn.ToUpper() : item.CustomerTcknVkn, pattern)),
            InvoiceViewingSearchField.InvoiceTotal =>
                TryParseDecimal(searchText, out var invoiceTotal)
                    ? query.Where(item => item.InvoiceTotal == invoiceTotal)
                    : query.Where(_ => false),
            InvoiceViewingSearchField.DespatchId =>
                query.Where(item => EF.Functions.Like(FoldSearchText ? item.DespatchId.ToUpper() : item.DespatchId, pattern)),
            InvoiceViewingSearchField.Status =>
                query.Where(item =>
                    EF.Functions.Like(FoldSearchText ? item.Status.ToUpper() : item.Status, pattern) ||
                    EF.Functions.Like(FoldSearchText ? item.StatusCode.ToUpper() : item.StatusCode, pattern) ||
                    (item.EnvelopeStatusCode != null &&
                     EF.Functions.Like(FoldSearchText ? item.EnvelopeStatusCode.ToUpper() : item.EnvelopeStatusCode, pattern))),
            InvoiceViewingSearchField.InvoiceType =>
                query.Where(item => EF.Functions.Like(FoldSearchText ? item.InvoiceType.ToUpper() : item.InvoiceType, pattern)),
            InvoiceViewingSearchField.EnvelopeIdentifier =>
                query.Where(item => EF.Functions.Like(FoldSearchText ? item.EnvelopeIdentifier.ToUpper() : item.EnvelopeIdentifier, pattern)),
            InvoiceViewingSearchField.OrderDocumentId =>
                query.Where(item => EF.Functions.Like(FoldSearchText ? item.OrderDocumentId.ToUpper() : item.OrderDocumentId, pattern)),
            InvoiceViewingSearchField.Message =>
                query.Where(item => EF.Functions.Like(FoldSearchText ? item.Message.ToUpper() : item.Message, pattern)),
            InvoiceViewingSearchField.Any or null => ApplyAnySearchQuery(query, searchText, pattern),
            _ => ApplyAnySearchQuery(query, searchText, pattern)
        };
    }

    private IQueryable<UyumsoftInboxInvoice> ApplyAnySearchQuery(
        IQueryable<UyumsoftInboxInvoice> query,
        string searchText,
        string pattern)
    {
        var hasDate = TryParseDate(searchText, out var invoiceDate);
        var dateStart = invoiceDate.Date;
        var dateEndExclusive = dateStart.AddDays(1);
        var hasTotal = TryParseDecimal(searchText, out var invoiceTotal);

        return query.Where(item =>
            EF.Functions.Like(FoldSearchText ? item.InvoiceId.ToUpper() : item.InvoiceId, pattern) ||
            EF.Functions.Like(FoldSearchText ? item.DocumentId.ToUpper() : item.DocumentId, pattern) ||
            EF.Functions.Like(FoldSearchText ? item.CustomerTitle.ToUpper() : item.CustomerTitle, pattern) ||
            EF.Functions.Like(FoldSearchText ? item.CustomerTcknVkn.ToUpper() : item.CustomerTcknVkn, pattern) ||
            EF.Functions.Like(FoldSearchText ? item.InvoiceType.ToUpper() : item.InvoiceType, pattern) ||
            EF.Functions.Like(FoldSearchText ? item.DespatchId.ToUpper() : item.DespatchId, pattern) ||
            EF.Functions.Like(FoldSearchText ? item.OrderDocumentId.ToUpper() : item.OrderDocumentId, pattern) ||
            EF.Functions.Like(FoldSearchText ? item.Status.ToUpper() : item.Status, pattern) ||
            EF.Functions.Like(FoldSearchText ? item.StatusCode.ToUpper() : item.StatusCode, pattern) ||
            EF.Functions.Like(FoldSearchText ? item.EnvelopeIdentifier.ToUpper() : item.EnvelopeIdentifier, pattern) ||
            (item.EnvelopeStatusCode != null &&
             EF.Functions.Like(FoldSearchText ? item.EnvelopeStatusCode.ToUpper() : item.EnvelopeStatusCode, pattern)) ||
            EF.Functions.Like(FoldSearchText ? item.Message.ToUpper() : item.Message, pattern) ||
            (hasDate &&
             (item.InvoiceDate ?? item.CreateDate) >= dateStart &&
             (item.InvoiceDate ?? item.CreateDate) < dateEndExclusive) ||
            (hasTotal && item.InvoiceTotal == invoiceTotal));
    }

    private static IQueryable<UyumsoftInboxInvoice> ApplyEffectiveDateFilter(
        IQueryable<UyumsoftInboxInvoice> query,
        DateTime invoiceDate)
    {
        var dateStart = invoiceDate.Date;
        var dateEndExclusive = dateStart.AddDays(1);

        return query.Where(item =>
            (item.InvoiceDate ?? item.CreateDate) >= dateStart &&
            (item.InvoiceDate ?? item.CreateDate) < dateEndExclusive);
    }

    private IQueryable<UyumsoftInboxInvoice> BuildListQuery(InvoiceViewingListRequest request)
    {
        var query = authDbContext.UyumsoftInboxInvoices
            .AsNoTracking();

        if (!HasTextSearchCriteria(request) || request.ApplyDateFilterWithSearch)
        {
            var startDate = request.StartDate.Date;
            var endDateExclusive = request.EndDate.Date.AddDays(1);

            query = query.Where(item =>
                (item.InvoiceDate.HasValue &&
                 item.InvoiceDate.Value >= startDate &&
                 item.InvoiceDate.Value < endDateExclusive) ||
                (!item.InvoiceDate.HasValue &&
                 item.CreateDate.HasValue &&
                 item.CreateDate.Value >= startDate &&
                 item.CreateDate.Value < endDateExclusive));
        }

        query = ApplyStructuredFilters(query, request);

        return query;
    }

    private static bool HasTextSearchCriteria(InvoiceViewingListRequest request) =>
        !string.IsNullOrWhiteSpace(request.SearchText) ||
        !string.IsNullOrWhiteSpace(request.InvoiceId) ||
        !string.IsNullOrWhiteSpace(request.DespatchId) ||
        !string.IsNullOrWhiteSpace(request.CustomerTitle) ||
        !string.IsNullOrWhiteSpace(request.CustomerTcknVkn) ||
        !string.IsNullOrWhiteSpace(request.DocumentId) ||
        !string.IsNullOrWhiteSpace(request.OrderDocumentId) ||
        !string.IsNullOrWhiteSpace(request.Status) ||
        !string.IsNullOrWhiteSpace(request.InvoiceType);

    private IQueryable<UyumsoftInboxInvoice> ApplyStructuredFilters(
        IQueryable<UyumsoftInboxInvoice> query,
        InvoiceViewingListRequest request)
    {
        query = ApplyTextFilter(query, request.InvoiceId, item => item.InvoiceId);
        query = ApplyTextFilter(query, request.DespatchId, item => item.DespatchId);
        query = ApplyTextFilter(query, request.CustomerTitle, item => item.CustomerTitle);
        query = ApplyTextFilter(query, request.CustomerTcknVkn, item => item.CustomerTcknVkn);
        query = ApplyTextFilter(query, request.OrderDocumentId, item => item.OrderDocumentId);
        query = ApplyTextFilter(query, request.InvoiceType, item => item.InvoiceType);

        if (!string.IsNullOrWhiteSpace(request.DocumentId))
        {
            var pattern = BuildLikePattern(request.DocumentId);
            query = query.Where(item =>
                EF.Functions.Like(FoldSearchText ? item.DocumentId.ToUpper() : item.DocumentId, pattern) ||
                (item.ServiceDocumentId != null && EF.Functions.Like(FoldSearchText ? item.ServiceDocumentId.ToUpper() : item.ServiceDocumentId, pattern)) ||
                (item.LocalDocumentId != null && EF.Functions.Like(FoldSearchText ? item.LocalDocumentId.ToUpper() : item.LocalDocumentId, pattern)));
        }

        if (!string.IsNullOrWhiteSpace(request.Status))
        {
            var pattern = BuildLikePattern(request.Status);
            query = query.Where(item =>
                EF.Functions.Like(FoldSearchText ? item.Status.ToUpper() : item.Status, pattern) ||
                EF.Functions.Like(FoldSearchText ? item.StatusCode.ToUpper() : item.StatusCode, pattern) ||
                (item.EnvelopeStatusCode != null && EF.Functions.Like(FoldSearchText ? item.EnvelopeStatusCode.ToUpper() : item.EnvelopeStatusCode, pattern)));
        }

        if (request.MinInvoiceTotal.HasValue)
        {
            query = query.Where(item => item.InvoiceTotal >= request.MinInvoiceTotal.Value);
        }

        if (request.MaxInvoiceTotal.HasValue)
        {
            query = query.Where(item => item.InvoiceTotal <= request.MaxInvoiceTotal.Value);
        }

        if (request.HasDespatchId.HasValue)
        {
            query = request.HasDespatchId.Value
                ? query.Where(item =>
                    item.DespatchId != string.Empty &&
                    item.DespatchId != "-" &&
                    item.DespatchId != "--" &&
                    item.DespatchId != "---")
                : query.Where(item =>
                    item.DespatchId == string.Empty ||
                    item.DespatchId == "-" ||
                    item.DespatchId == "--" ||
                    item.DespatchId == "---");
        }

        return query;
    }

    private IQueryable<UyumsoftInboxInvoice> ApplyTextFilter(
        IQueryable<UyumsoftInboxInvoice> query,
        string? value,
        System.Linq.Expressions.Expression<Func<UyumsoftInboxInvoice, string>> propertySelector)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return query;
        }

        var pattern = BuildLikePattern(value);
        var name = GetPropertyName(propertySelector);
        return FoldSearchText
            ? query.Where(item => EF.Functions.Like(EF.Property<string>(item, name).ToUpper(), pattern))
            : query.Where(item => EF.Functions.Like(EF.Property<string>(item, name), pattern));
    }

    private static string GetPropertyName(
        System.Linq.Expressions.Expression<Func<UyumsoftInboxInvoice, string>> propertySelector)
    {
        if (propertySelector.Body is System.Linq.Expressions.MemberExpression memberExpression)
        {
            return memberExpression.Member.Name;
        }

        throw new ArgumentException("Property selector must point to a string property.", nameof(propertySelector));
    }

    private bool FoldSearchText => !authDbContext.Database.IsSqlServer();

    private string BuildLikePattern(string value) =>
        $"%{(FoldSearchText ? value.Trim().ToUpperInvariant() : value.Trim())}%";
}
