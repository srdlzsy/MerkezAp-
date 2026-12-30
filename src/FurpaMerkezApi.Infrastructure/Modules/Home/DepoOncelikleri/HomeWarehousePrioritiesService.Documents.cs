using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Application.Modules.Home.DepoOncelikleri;
using FurpaMerkezApi.Application.Modules.OperasyonIslemleri.BelgeAkisTakibi;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.OperasyonIslemleri.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using static FurpaMerkezApi.Application.Modules.Home.DepoOncelikleri.HomePriorityModules;

namespace FurpaMerkezApi.Infrastructure.Modules.Home.DepoOncelikleri;

public sealed partial class HomeWarehousePrioritiesService
{
    private static readonly string[] DespatchCodes =
        ["interWarehouseShipmentEDespatch", "warehouseReturnEDespatch", "companyShipmentEDespatch", "companyReturnEDespatch"];

    private sealed class DocumentIndex
    {
        public readonly Dictionary<string, List<HomePriorityDocumentDto>> Groups = new(StringComparer.Ordinal);
        public readonly List<string> Warnings = [];
        public DateTime? ReadAtUtc;
        public bool FromCache;
        public bool MissingSubmissions;

        public void Add(HomePriorityDocumentDto row, params string[] codes)
        {
            foreach (var code in codes)
            {
                if (!Groups.TryGetValue(code, out var group)) Groups.Add(code, group = []);
                group.Add(row);
            }
        }

        public int Count(string code) => Groups.GetValueOrDefault(code)?.Count ?? 0;
        public FlowSummary Summary(DateOnly end)
        {
            int Fail(int i) => Count(DespatchCodes[i] + ".failed");
            int Waiting(int i) => Count(DespatchCodes[i]) - Fail(i);
            return new FlowSummary(
                Count("todayShipment"), Count("warehouseShipment"), Count("companyShipment"), Count("todayReceiving"),
                Count("pendingReceiving"), Groups.GetValueOrDefault("pendingReceiving")?.Count(r => r.DocumentDate < end) ?? 0,
                Count("unacceptedOutgoing"), Count("unacceptedInterWarehouseShipment"), Count("unacceptedWarehouseReturn"),
                Count("despatchFailed"), Count("failedEDespatch") - Count("despatchFailed"),
                Fail(0), Waiting(0), Fail(1), Waiting(1), Fail(2), Waiting(2), Fail(3), Waiting(3),
                Count("otherFailedFlows"), Count("openOrder"), Count("openWarehouseOrder"), Count("openCompanyOrder"));
        }
    }

    public async Task<HomePriorityPageDto> GetDocumentsAsync(
        HomeWarehousePrioritiesRequest request, string priorityCode, int page, int pageSize, CancellationToken cancellationToken)
    {
        if (page is < 1 or > 10000000 || pageSize is < 1 or > 100)
            throw new ArgumentException("Geçersiz sayfalama.");
        if (priorityCode is not ("todayShipment" or "todayReceiving" or "unacceptedOutgoing" or "pendingReceiving"
            or "unacceptedInterWarehouseShipment" or "unacceptedWarehouseReturn" or "failedEDespatch"
            or "openOrder" or "openWarehouseOrder" or "openCompanyOrder" or "otherFailedFlows" or "carryOver"
            or "despatchFailed" or "despatchMissing" or "despatchVerification" or "despatchMetadata" or "despatchReview")
            && !DespatchCodes.Contains(priorityCode))
            throw new ArgumentException("Geçersiz öncelik kodu.");

        var (start, end, activityStart) = ResolveDates(request);
        var index = await LoadIndexAsync(request, start, end, activityStart, cancellationToken);
        var rows = priorityCode == "carryOver"
            ? new[] { "pendingReceiving", "unacceptedOutgoing", "failedEDespatch", "openOrder", "otherFailedFlows" }
                .SelectMany(code => index.Groups.GetValueOrDefault(code) ?? [])
                .DistinctBy(row => row.FlowKey ?? DocumentFlowKeys.Create(Enum.Parse<DocumentFlowType>(row.DocumentType),
                    row.SourceWarehouseNo, row.DocumentSerie, row.DocumentOrderNo), StringComparer.OrdinalIgnoreCase).ToList()
            : index.Groups.GetValueOrDefault(priorityCode) ?? [];

        var today = DateOnly.FromDateTime(clock.UtcNow.ToLocalTime());
        var items = rows.OrderBy(row => row.DocumentDate).ThenBy(row => row.SourceWarehouseNo)
            .ThenBy(row => row.DocumentSerie, StringComparer.Ordinal).ThenBy(row => row.DocumentOrderNo)
            .ThenBy(row => row.DocumentType).ThenBy(row => row.TargetWarehouseNo).ThenBy(row => row.FlowKey)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(row => priorityCode == "carryOver"
                ? row with { WaitingDays = Math.Max(0, today.DayNumber - row.DocumentDate.DayNumber) }
                : row).ToArray();
        return new(priorityCode, page, pageSize, rows.Count, items, clock.UtcNow, index.Warnings);
    }

    private async Task<DocumentIndex> LoadIndexAsync(HomeWarehousePrioritiesRequest request, DateOnly start,
        DateOnly end, DateOnly activityStart, CancellationToken token)
    {
        var index = new DocumentIndex();
        bool Allowed(string module, int? warehouse, int? alternative = null)
        {
            var scope = request.WarehouseNo;
            if (request.ModuleScopes != null && !request.ModuleScopes.TryGetValue(module, out scope)) return false;
            return !scope.HasValue || scope == warehouse || scope == alternative;
        }

        bool CanList(string module) => request.ModuleScopes == null || request.ModuleScopes.ContainsKey(module);
        var needMovements = CanList(Shipment) || CanList(Return) || CanList(CompanyShipment) ||
            CanList(CompanyReturn) || CanList(Receiving);
        var needOrders = CanList(Order) || CanList(CompanyOrder);
        var movements = !needMovements ? new WarehouseMovementMikroSnapshot(true, []) : request.Refresh
            ? await warehouseMovementSnapshotReader.ReadFreshAsync(start, end, token)
            : await warehouseMovementSnapshotReader.ReadAsync(start, end, token);
        var orders = !needOrders ? new AxataOrderMikroSnapshot(true, []) : request.Refresh
            ? await axataOrderSnapshotReader.ReadFreshAsync(start, end, token)
            : await axataOrderSnapshotReader.ReadAsync(start, end, token);
        index.FromCache = movements.FromCache || orders.FromCache;
        index.ReadAtUtc = new DateTime?[] { needMovements && movements.IsAvailable ? movements.ReadAtUtc : null,
            needOrders && orders.IsAvailable ? orders.ReadAtUtc : null }.Min();
        if (!movements.IsAvailable) index.Warnings.Add("Mikro hareketleri okunamadı. Sevk ve kabuller belge akışından gösteriliyor.");
        if (!orders.IsAvailable) index.Warnings.Add("Mikro siparişleri okunamadı. AXATA bekleyenleri belge akışından tahmin edildi.");

        if (!needMovements && !needOrders && !CanList(Flow)) return index;
        var flows = await LoadFlowsAsync(request.WarehouseNo, ToUtc(start), ToUtc(activityStart), ToUtc(end.AddDays(1)),
            movements.IsAvailable && orders.IsAvailable, index, token);
        var failed = flows.Where(f => f.CurrentStep == DocumentFlowStep.EDespatchSubmission && f.Status == DocumentFlowStatus.Failed)
            .ToDictionary(f => f.FlowKey, StringComparer.OrdinalIgnoreCase);
        var pending = new Dictionary<string, (int Kind, HomePriorityDocumentDto Row, bool Inconsistent)>(StringComparer.OrdinalIgnoreCase);
        HomePriorityDocumentDto Row(string module, DocumentFlowType type, string serie, int number,
            int source, int? target, DateOnly date, string status, bool waiting = true, string? flowKey = null) =>
            new(module, type.ToString(), serie, number, source, target, date, status,
                waiting ? Math.Max(0, end.DayNumber - date.DayNumber) : 0, flowKey);

        void Movement(DocumentFlowType type, string serie, int number, int source, int? target,
            DateOnly date, bool sent, bool requiresDespatch, bool accepted, DateOnly? acceptedDate, bool inconsistent = false)
        {
            if (date < start || date > end) return;
            var kind = type switch
            {
                DocumentFlowType.InterWarehouseShipment => 0,
                DocumentFlowType.WarehouseReturn => 1,
                DocumentFlowType.CompanyShipment => 2,
                _ => 3
            };
            var module = kind switch { 0 => Shipment, 1 => Return, 2 => CompanyShipment, _ => CompanyReturn };
            var outgoing = Allowed(module, source);
            if (IsWarehouseMovement(type) && Allowed(Receiving, target))
            {
                if (accepted && acceptedDate >= activityStart && acceptedDate <= end)
                    index.Add(Row(Receiving, type, serie, number, source, target, date, "Kabul edildi", false), "todayReceiving");
                if (!accepted && sent)
                    index.Add(Row(Receiving, type, serie, number, source, target, date, "Kabul bekliyor"), "pendingReceiving");
            }
            if (!outgoing) return;
            var row = Row(module, type, serie, number, source, target, date, "Sevk edildi", false);
            if (IsShipment(type) && date >= activityStart && date <= end)
                index.Add(row, "todayShipment", kind == 0 ? "warehouseShipment" : "companyShipment");
            if (accepted) return;
            var waiting = row with { WaitingDays = Math.Max(0, end.DayNumber - date.DayNumber) };
            if (sent && IsWarehouseMovement(type))
                index.Add(waiting with { Status = "Karşı depoda kabul bekliyor" }, "unacceptedOutgoing",
                    kind == 0 ? "unacceptedInterWarehouseShipment" : "unacceptedWarehouseReturn");
            if (!sent && requiresDespatch)
                pending[DocumentFlowKeys.Create(type, source, serie, number)] = (kind, waiting, inconsistent);
        }

        void OrderRow(DocumentFlowType type, string serie, int number, int source, int? target, DateOnly date)
        {
            var company = type == DocumentFlowType.IssuedCompanyOrder;
            var module = company ? CompanyOrder : Order;
            if (date < start || date > end || !Allowed(module, source)) return;
            index.Add(Row(module, type, serie, number, source, target, date, "AXATA aktarımı bekliyor"),
                "openOrder", company ? "openCompanyOrder" : "openWarehouseOrder");
        }

        if (movements.IsAvailable)
        {
            foreach (var r in movements.Rows)
                Movement(r.IsReturn ? DocumentFlowType.WarehouseReturn : DocumentFlowType.InterWarehouseShipment,
                    r.DocumentSerie, r.DocumentOrderNo, r.SourceWarehouseNo, r.TargetWarehouseNo, r.DocumentDate,
                    r.IsEDespatchSent, true, r.IsAccepted, r.UpdatedAt.HasValue ? DateOnly.FromDateTime(r.UpdatedAt.Value) : null, r.HasInconsistentDespatch);
            foreach (var r in movements.CompanyRows ?? [])
                Movement(r.IsReturn ? DocumentFlowType.CompanyReturn : DocumentFlowType.CompanyShipment,
                    r.DocumentSerie, r.DocumentOrderNo, r.SourceWarehouseNo, null, r.DocumentDate,
                    r.IsEDespatchSent, r.IsEDespatchRequired, false, null, r.HasInconsistentDespatch);
        }
        if (orders.IsAvailable)
        {
            foreach (var r in orders.Rows.Where(r => !r.IsSent && r.DocumentType is
                DocumentFlowType.IssuedWarehouseOrder or DocumentFlowType.IssuedCompanyOrder))
                OrderRow(r.DocumentType, r.DocumentSerie, r.DocumentOrderNo, r.SourceWarehouseNo, r.TargetWarehouseNo,
                    r.DocumentDate ?? DateOnly.FromDateTime(r.CreatedAt));
        }

        foreach (var f in flows)
        {
            var date = DateOnly.FromDateTime(f.CreatedAtUtc.ToLocalTime());
            if (date >= start && date <= end)
            {
                if (f.Status == DocumentFlowStatus.Failed && f.CurrentStep != DocumentFlowStep.EDespatchSubmission &&
                    Allowed(Flow, f.SourceWarehouseNo, f.TargetWarehouseNo))
                    index.Add(Row(Flow, f.DocumentType, f.DocumentSerie, f.DocumentOrderNo,
                        f.SourceWarehouseNo, f.TargetWarehouseNo, date, "Hatalı belge akışı", true, f.FlowKey) with { FlowId = f.Id }, "otherFailedFlows");
                if (!orders.IsAvailable && IsOpenOrder(f))
                    OrderRow(f.DocumentType, f.DocumentSerie, f.DocumentOrderNo, f.SourceWarehouseNo, f.TargetWarehouseNo, date);
            }
            if (movements.IsAvailable || !IsDespatchDocument(f.DocumentType) || IsFailedCreation(f)) continue;
            var accepted = f.CurrentStep == DocumentFlowStep.WarehouseReceivingAccepted;
            var needsDespatch = f.CurrentStep == DocumentFlowStep.EDespatchSubmission && f.Status == DocumentFlowStatus.Failed ||
                f.Status == DocumentFlowStatus.Succeeded && f.ExternalUuid == null &&
                f.CurrentStep is DocumentFlowStep.DocumentCreated or DocumentFlowStep.AxataDocumentImported or DocumentFlowStep.DocumentUpdated;
            Movement(f.DocumentType, f.DocumentSerie, f.DocumentOrderNo, f.SourceWarehouseNo, f.TargetWarehouseNo,
                date, IsPendingReceiving(f), needsDespatch, accepted, DateOnly.FromDateTime(f.UpdatedAtUtc.ToLocalTime()));
        }

        var submissions = await ReadSubmissionStatesAsync(pending.Keys, index, token);
        foreach (var (key, (kind, row, inconsistent)) in pending)
        {
            var (code, status) = submissions.GetValueOrDefault(key) switch
            {
                EDespatchSubmissionStatus.Unknown => ("despatchVerification", "Uyumsoft doğrulaması bekleniyor"),
                EDespatchSubmissionStatus.NeedsReview => ("despatchReview", "Manuel inceleme gerekiyor"),
                EDespatchSubmissionStatus.PendingMetadata or EDespatchSubmissionStatus.Completed =>
                    ("despatchMetadata", "Mikro e-irsaliye bilgileri eksik"),
                _ when inconsistent => ("despatchReview", "E-irsaliye bilgileri satırlar arasında uyuşmuyor"),
                _ when index.MissingSubmissions || submissions.ContainsKey(key) =>
                    ("despatchReview", "Gönderim durumu doğrulanamadı"),
                _ when failed.TryGetValue(key, out var flow) && (flow.ExternalUuid != null || flow.ExternalDocumentNo != null) =>
                    ("despatchReview", "Gönderim kaydı kontrol edilmeli"),
                _ when failed.ContainsKey(key) => ("despatchFailed", "Gönderim hatası"),
                _ => ("despatchMissing", "E-irsaliye oluşturulmamış")
            };
            // The same row appears on mixed, type-specific and carry-over lists.
            var action = movements.IsAvailable ? code switch
            {
                "despatchMissing" => "send",
                "despatchFailed" => "retry",
                _ => "none"
            } : "none";
            var document = row with { Status = status, DespatchAction = action };
            index.Add(document, "failedEDespatch", DespatchCodes[kind], code);
            if (code == "despatchFailed") index.Add(document, DespatchCodes[kind] + ".failed");
        }
        return index;
    }

    private async Task<Dictionary<string, EDespatchSubmissionStatus>> ReadSubmissionStatesAsync(
        IEnumerable<string> keys, DocumentIndex index, CancellationToken token)
    {
        var result = new Dictionary<string, EDespatchSubmissionStatus>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var batch in keys.Chunk(500))
            {
                var rows = await authDbContext.EDespatchSubmissions.AsNoTracking()
                    .Where(item => batch.Contains(item.DocumentKey))
                    .Select(item => new { item.DocumentKey, item.Status }).ToArrayAsync(token);
                foreach (var row in rows) result[row.DocumentKey] = row.Status;
            }
        }
        catch (Exception error) when (OptionalAuthTableExceptionClassifier.IsMissingTable(error))
        {
            index.MissingSubmissions = true;
            index.Warnings.Add("E-irsaliye doğrulama kayıtlarına erişilemiyor.");
        }
        return result;
    }
}
