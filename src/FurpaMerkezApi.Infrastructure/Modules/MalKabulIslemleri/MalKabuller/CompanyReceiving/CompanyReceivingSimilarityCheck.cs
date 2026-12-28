using System.Text.Json;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.MalKabulIslemleri.MalKabuller.CompanyReceiving;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FurpaMerkezApi.Infrastructure.Modules.MalKabulIslemleri.MalKabuller.CompanyReceiving;

public sealed class CompanyReceivingSimilarityCheck(AuthDbContext db, IClock clock)
{
    internal async Task CheckAsync(CreateCompanyReceivingRequest request, CancellationToken cancellationToken)
    {
        // Only an advisory for a changed series. Do not replace the official document or identity checks.
        var cutoff = clock.UtcNow.AddMinutes(-10);
        var recent = db.MobileOfflineSyncRequests.AsNoTracking()
            .Where(row => row.OperationCode == CreateCompanyReceivingUseCase.OfflineOperationCode &&
                          row.WarehouseNo == request.WarehouseNo &&
                          row.UpdatedAtUtc >= cutoff && row.CompletedAtUtc >= cutoff &&
                          row.Status == MobileOfflineSyncRequestStatus.Completed &&
                          row.RequestPayload != null)
            .OrderByDescending(row => row.UpdatedAtUtc)
            .Select(row => row.RequestPayload!);

        var date = DateOf(request);
        var currentLines = Items(request);
        await foreach (var payload in recent.AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            CreateCompanyReceivingRequest? previous;
            try
            {
                previous = JsonSerializer.Deserialize<CreateCompanyReceivingRequest>(payload, JsonSerializerOptions.Web);
            }
            catch (JsonException)
            {
                // Old payloads that cannot be compared must not block a legitimate receipt.
                continue;
            }

            if (previous?.Lines is not { Count: > 0 } || previous.Lines.Count != request.Lines.Count ||
                previous.WarehouseNo != request.WarehouseNo ||
                previous.DocumentOrderNo != request.DocumentOrderNo ||
                !CompanyReceivingDocumentIdentityParser.IsValidSerie(previous.DocumentSerie) ||
                SameText(previous.DocumentSerie, request.DocumentSerie) ||
                !SameText(previous.CustomerCode, request.CustomerCode) ||
                DateOf(previous) != date ||
                (!string.IsNullOrWhiteSpace(previous.OfficialDocumentNo) &&
                 !string.IsNullOrWhiteSpace(request.OfficialDocumentNo) &&
                 !SameText(previous.OfficialDocumentNo, request.OfficialDocumentNo)) ||
                previous.Lines.Any(line => line is null || string.IsNullOrWhiteSpace(line.StockCode)) ||
                !currentLines.SequenceEqual(Items(previous)))
                continue;

            throw new OperationConflictException(
                OperationConflictErrorCodes.CompanyReceivingSimilarReceipt,
                $"Son 10 dakika içinde aynı firmaya ait {previous.DocumentSerie}/{previous.DocumentOrderNo} " +
                $"numaralı mal kabul kaydedildi. Ürünler ve miktarlar aynı ({currentLines.Length} satır). " +
                "Yalnızca ayrı bir teslimatsa yeni kayıt oluşturun.",
                retryable: false);
        }
    }

    private static DateTime DateOf(CreateCompanyReceivingRequest receipt) =>
        (receipt.DocumentDate ?? receipt.MovementDate ?? DateTime.Today).Date;

    private static bool SameText(string? left, string? right) =>
        string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static Item[] Items(CreateCompanyReceivingRequest receipt) =>
        receipt.Lines.Select(line => new Item(
                line.StockCode.Trim().ToUpperInvariant(),
                Math.Round(line.DispatchQuantity ?? line.Quantity, 6),
                Math.Round(line.AcceptedQuantity ?? line.Quantity, 6),
                line.PartyCode?.Trim() ?? string.Empty, line.LotNo))
            .OrderBy(item => item.Code, StringComparer.Ordinal)
            .ThenBy(item => item.Dispatch)
            .ThenBy(item => item.Accepted)
            .ThenBy(item => item.Party, StringComparer.Ordinal)
            .ThenBy(item => item.Lot)
            .ToArray();

    private readonly record struct Item(string Code, double Dispatch, double Accepted, string Party, int Lot);
}
