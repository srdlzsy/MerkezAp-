using System.Security.Cryptography;
using System.Text.Json;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.EtiketBelgeleri;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.EtiketBelgeleri;

public sealed class LabelDocumentWriteService(FurpaDbContext furpaDbContext)
{
    internal async Task<CreateLabelDocumentResponse> ExecuteAsync(
        CreateLabelDocumentRequest request,
        CancellationToken cancellationToken)
    {
        Validate(request);

        var codes = request.Lines.Select(line => NormalizeText(line.ProductCode)).ToArray();
        // Every row matters, including repeated scans. Only a retry of this one save shares the key.
        var requestId = request.ClientRequestId ?? Guid.NewGuid();
        var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.RequestedByUserId, request.WarehouseNo, codes
        }));

        return await furpaDbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            furpaDbContext.ChangeTracker.Clear();
            if (request.ClientRequestId.HasValue && await ReplayAsync() is { } existing)
                return existing;

            var document = new LabelDocumentEntity
            {
                CreateDate = new System.Data.SqlTypes.SqlDateTime(DateTime.Now).Value,
                BranchNo = request.WarehouseNo,
                ClientRequestId = requestId,
                RequestHash = hash,
                Details = codes.Select(code => new LabelDocumentDetailEntity { ProductCode = code }).ToList()
            };

            // The header key and every detail are committed in the same EF transaction.
            furpaDbContext.LabelDocuments.Add(document);
            try
            {
                await furpaDbContext.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
            {
                // Another request won the race. Only replay the matching committed document.
                furpaDbContext.ChangeTracker.Clear();
                if (await ReplayAsync() is { } winner)
                    return winner;
                throw;
            }

            return new CreateLabelDocumentResponse(document.Id, document.CreateDate, document.BranchNo, codes.Length);
        });

        async Task<CreateLabelDocumentResponse?> ReplayAsync()
        {
            var previous = await furpaDbContext.LabelDocuments.AsNoTracking()
                .Where(row => row.ClientRequestId == requestId)
                .Select(row => new { row.Id, row.CreateDate, row.BranchNo, row.RequestHash })
                .SingleOrDefaultAsync(cancellationToken);
            if (previous is null) return null;
            if (previous.BranchNo != request.WarehouseNo || previous.RequestHash is null ||
                !previous.RequestHash.SequenceEqual(hash))
                throw new OperationConflictException(
                    OperationConflictErrorCodes.ClientRequestPayloadMismatch,
                    OperationConflictMessages.ClientRequestPayloadMismatch, retryable: false);

            return new CreateLabelDocumentResponse(previous.Id, previous.CreateDate, previous.BranchNo, codes.Length);
        }
    }

    private static void Validate(CreateLabelDocumentRequest request)
    {
        if (request.ClientRequestId == Guid.Empty)
        {
            throw new ArgumentException("Geçerli bir istek kimliği girin.", nameof(request.ClientRequestId));
        }

        if (request.WarehouseNo <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }

        if (request.Lines is null || request.Lines.Count == 0)
        {
            throw new ArgumentException("At least one label document line is required.", nameof(request.Lines));
        }

        foreach (var line in request.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.ProductCode))
            {
                throw new ArgumentException("Product code is required.", nameof(request.Lines));
            }
        }
    }

    private static string NormalizeText(string value) =>
        value.Trim();
}
