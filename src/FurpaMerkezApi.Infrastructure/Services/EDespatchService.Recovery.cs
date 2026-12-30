using System.Text.Json;
using FurpaMerkezApi.Application.Abstractions.Services;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using UyumsoftDespatch = FurpaMerkezApi.Infrastructure.Services.ServiceReferences.Uyumsoft.Despatch;

namespace FurpaMerkezApi.Infrastructure.Services;

// Stored with the existing durable work, so restarts preserve the original send and verification evidence.
internal sealed record EDespatchRecoveryState(
    string? EndpointUrl = null,
    string? Username = null,
    string? DespatchInfoXml = null,
    int ConsecutiveNotFoundCount = 0,
    DateTime? FirstNotFoundAtUtc = null,
    bool RetryAllowed = false,
    bool WasConfirmed = false,
    int RetryCount = 0)
{
    internal static EDespatchRecoveryState Create(EDespatchOptions config, UyumsoftDespatch.DespatchInfo despatch) =>
        new(config.EndpointUrl, config.Username, UyumsoftWcfClientHelper.SerializeDespatchInfo(despatch));

    internal bool MatchesAccount(EDespatchOptions config) =>
        !string.IsNullOrWhiteSpace(EndpointUrl) && !string.IsNullOrWhiteSpace(Username) &&
        string.Equals(UyumsoftHttps.Normalize(EndpointUrl).TrimEnd('/'), config.EndpointUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Username, config.Username, StringComparison.Ordinal);
}

public sealed partial class EDespatchService
{
    private const int MissingTrackedDocumentRetryAttemptCount = 6;
    private static readonly TimeSpan MissingTrackedDocumentMinimumWindow = TimeSpan.FromMinutes(10);
    private const string SubmissionReviewMessage =
        "E-irsaliyenin gonderildigi dogrulanamadi. Kayit korundu; destek kontrolu olmadan yeni evrak gondermeyin.";

    internal static EDespatchMetadataUpdateWorkItem ReadRecoveryWork(EDespatchSubmission submission)
    {
        var work = TryReadRecoveryWork(submission);
        if (work?.Request is null || work.Movements is not { Length: > 0 })
            throw new EDespatchMetadataConflictException("Stored e-despatch work is invalid.");
        return work;
    }

    private static EDespatchMetadataUpdateWorkItem? TryReadRecoveryWork(EDespatchSubmission submission)
    {
        try { return JsonSerializer.Deserialize<EDespatchMetadataUpdateWorkItem>(submission.PayloadJson); }
        catch (JsonException) { return null; }
    }

    internal static void RecordRecoveryFailure(EDespatchSubmission submission, Exception exception, DateTime now)
    {
        var work = TryReadRecoveryWork(submission);
        if (work is null) return;
        var recovery = work.Recovery ?? new EDespatchRecoveryState();
        var notFound = submission.Status == EDespatchSubmissionStatus.Unknown &&
            exception is UyumsoftServiceRejectionException && IsTrackedDocumentNotFound(exception);
        recovery = recovery with
        {
            ConsecutiveNotFoundCount = notFound ? recovery.ConsecutiveNotFoundCount + 1 : 0,
            FirstNotFoundAtUtc = notFound ? recovery.FirstNotFoundAtUtc ?? now : null,
            RetryAllowed = false,
            WasConfirmed = recovery.WasConfirmed ||
                submission.Status is EDespatchSubmissionStatus.PendingMetadata or EDespatchSubmissionStatus.Completed
        };
        submission.UpdateRecoveryPayload(JsonSerializer.Serialize(work with { Recovery = recovery }));
    }

    internal static bool HasSufficientNotFoundEvidence(EDespatchSubmission submission, DateTime now)
    {
        var recovery = TryReadRecoveryWork(submission)?.Recovery;
        return submission.Status == EDespatchSubmissionStatus.Unknown &&
            recovery is { WasConfirmed: false, ConsecutiveNotFoundCount: >= MissingTrackedDocumentRetryAttemptCount } &&
            recovery.FirstNotFoundAtUtc.HasValue &&
            recovery.FirstNotFoundAtUtc.Value >= submission.CreatedAtUtc &&
            now - recovery.FirstNotFoundAtUtc.Value >= MissingTrackedDocumentMinimumWindow;
    }

    internal static string? BuildSubmissionStatusMessage(EDespatchSubmission submission, bool isSent) =>
        submission.Status switch
        {
            EDespatchSubmissionStatus.Unknown => "E-irsaliye sonucu Uyumsoft'ta dogrulaniyor. Yeni gonderim yapmayin.",
            EDespatchSubmissionStatus.PendingMetadata => BuildQueuedMikroMetadataWarning(),
            EDespatchSubmissionStatus.NeedsReview when isSent =>
                "E-irsaliye Uyumsoft'a gonderildi; Mikro isaretleme manuel inceleme bekliyor.",
            EDespatchSubmissionStatus.NeedsReview when TryReadRecoveryWork(submission)?.Recovery?.RetryAllowed == true =>
                "E-irsaliye Uyumsoft'ta bulunamadi. Ayni belge kimligi korunarak yeniden gondermeyi deneyebilirsiniz.",
            EDespatchSubmissionStatus.NeedsReview => SubmissionReviewMessage,
            _ => null
        };

    private Task<bool> HasConfirmedFlowAsync(EDespatchSubmission submission, CancellationToken cancellationToken) =>
        authDbContext.DocumentFlows.AsNoTracking().AnyAsync(flow =>
            flow.FlowKey == submission.DocumentKey && flow.ExternalDocumentNo == submission.DocumentNo &&
            flow.ExternalUuid == submission.Uuid, cancellationToken);

    private async Task<bool> VerifyConfirmedFlowForRecoveryAsync(
        EDespatchSubmission submission, CancellationToken cancellationToken)
    {
        var flow = await authDbContext.DocumentFlows.AsNoTracking()
            .Where(item => item.FlowKey == submission.DocumentKey)
            .Select(item => new { item.ExternalDocumentNo, item.ExternalUuid })
            .SingleOrDefaultAsync(cancellationToken);
        return flow is not null && ConfirmedFlowMatchesRecovery(submission, flow.ExternalDocumentNo, flow.ExternalUuid);
    }

    internal static bool ConfirmedFlowMatchesRecovery(EDespatchSubmission submission, string? documentNo, string? uuid)
    {
        if (string.IsNullOrWhiteSpace(documentNo) && string.IsNullOrWhiteSpace(uuid)) return false;
        if (string.Equals(documentNo, submission.DocumentNo, StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParse(uuid, out var flowUuid) && Guid.TryParse(submission.Uuid, out var originalUuid) && flowUuid == originalUuid)
            return true;
        throw new EDespatchMetadataConflictException(
            "Auth document flow contains different or partial e-despatch metadata. Resubmission was blocked.");
    }

    private async Task<STOK_HAREKETLERI[]> LoadUnsentRecoveryMovementsAsync(
        EDespatchMetadataUpdateWorkItem work, CancellationToken cancellationToken)
    {
        // Read the writable source; an unavailable/stale replica must never authorize another send.
        var rows = await BuildDocumentMovementQuery(mikroWriteDbContext, work.Request)
            .AsNoTracking().ToArrayAsync(cancellationToken);
        EnsureRecoveryMovementsAreUnsent(work, rows);
        return rows;
    }

    internal static void EnsureRecoveryMovementsAreUnsent(
        EDespatchMetadataUpdateWorkItem work, IReadOnlyCollection<STOK_HAREKETLERI> rows)
    {
        EnsureSnapshotMatches(work.Movements, rows, work.Request.DocumentType);
        if (rows.Any(row => HasAnyEDespatchMarker(row.sth_belge_no, row.sth_aciklama)))
            throw new EDespatchMetadataConflictException(
                "Mikro already contains e-despatch metadata. Automatic resubmission was blocked.");
    }

    private async Task TryAllowIdentityPreservingRetryAsync(
        EDespatchSubmission submission, CancellationToken cancellationToken)
    {
        if (!HasSufficientNotFoundEvidence(submission, DateTime.UtcNow)) return;
        var work = ReadRecoveryWork(submission);
        var recovery = work.Recovery!;
        if (string.IsNullOrWhiteSpace(recovery.DespatchInfoXml) || !recovery.MatchesAccount(options.Value))
        {
            submission.RequireReview(
                "E-irsaliye gonderimi dogrulanamadi. Ilk gonderim icerigi veya servis hesabi dogrulanamadigi icin destek kontrolu gerekiyor.");
            return;
        }

        try
        {
            if (await VerifyConfirmedFlowForRecoveryAsync(submission, cancellationToken))
            {
                await ConfirmSubmissionAsync(submission, cancellationToken);
                return;
            }
            await LoadUnsentRecoveryMovementsAsync(work, cancellationToken);
            if (await IsOutboxDocumentNumberUsedAsync(options.Value, submission.DocumentNo, cancellationToken, requireCompleteResult: true))
                throw new EDespatchMetadataConflictException(
                    "Uyumsoft contains the reserved document number but its UUID could not be verified. Resubmission was blocked.");

            submission.UpdateRecoveryPayload(JsonSerializer.Serialize(work with
            {
                Recovery = recovery with { RetryAllowed = true }
            }));
            submission.RequireReview("E-irsaliye bulunamadi; ayni belge kimligi ile yeniden deneme acildi.");
            logger.LogWarning(
                "E-despatch retry enabled without deleting its identity or payload. Document={Document}, Uuid={Uuid}, ConsecutiveNotFound={Count}",
                submission.DocumentKey, submission.Uuid, recovery.ConsecutiveNotFoundCount);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            ApplyMetadataProcessingFailure(submission, exception, DateTime.UtcNow);
            logger.LogWarning(exception, "E-despatch retry authorization failed; reservation retained. Document={Document}", submission.DocumentKey);
        }
    }

    private async Task<SendEDespatchResponse> RetryMissingSubmissionAsync(Guid id, CancellationToken cancellationToken)
    {
        var submission = await authDbContext.EDespatchSubmissions.SingleAsync(item => item.Id == id, cancellationToken);
        if (await HasConfirmedFlowAsync(submission, cancellationToken))
        {
            await ConfirmSubmissionAsync(submission, cancellationToken);
            return SubmissionResponse(submission);
        }
        var work = ReadRecoveryWork(submission);
        if (work.Recovery is not { RetryAllowed: true, WasConfirmed: false } recovery ||
            !recovery.MatchesAccount(options.Value) || string.IsNullOrWhiteSpace(recovery.DespatchInfoXml))
            throw new InvalidOperationException(SubmissionReviewMessage);

        // A crash during either re-verification or sending returns to Unknown, never to an unlocked new identity.
        submission.UpdateRecoveryPayload(JsonSerializer.Serialize(work with
        {
            Recovery = recovery with
            {
                RetryAllowed = false, ConsecutiveNotFoundCount = 0, FirstNotFoundAtUtc = null,
                RetryCount = recovery.RetryCount + 1
            }
        }));
        submission.ResumeVerification(DateTime.UtcNow);
        await authDbContext.SaveChangesAsync(cancellationToken);
        try
        {
            if (await VerifyConfirmedFlowForRecoveryAsync(submission, cancellationToken))
            {
                await ConfirmSubmissionAsync(submission, cancellationToken);
                return SubmissionResponse(submission);
            }
            var despatch = RestoreRecoveryDespatch(submission, work);
            await UyumsoftSubmissionThrottle.WaitAsync(cancellationToken);
            try
            {
                await LoadUnsentRecoveryMovementsAsync(work, cancellationToken);
                if (await IsOriginalSubmissionPresentAsync(submission, work, cancellationToken))
                {
                    await ConfirmSubmissionAsync(submission, cancellationToken);
                    return SubmissionResponse(submission);
                }
                await LoadUnsentRecoveryMovementsAsync(work, cancellationToken);
                await SendToUyumsoftWithDeadlockRetryAsync(submission.DocumentKey, despatch, options.Value, cancellationToken);
            }
            finally { UyumsoftSubmissionThrottle.Release(); }
            using var completion = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await ConfirmSubmissionAsync(submission, completion.Token);
            return SubmissionResponse(submission);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            authDbContext.ChangeTracker.Clear();
            submission = await authDbContext.EDespatchSubmissions.SingleAsync(item => item.Id == id, CancellationToken.None);
            ApplyMetadataProcessingFailure(submission, exception, DateTime.UtcNow);
            await authDbContext.SaveChangesAsync(CancellationToken.None);
            throw;
        }
    }

    internal static UyumsoftDespatch.DespatchInfo RestoreRecoveryDespatch(
        EDespatchSubmission submission, EDespatchMetadataUpdateWorkItem work)
    {
        var xml = work.Recovery?.DespatchInfoXml
            ?? throw new EDespatchMetadataConflictException("Original e-despatch payload is unavailable.");
        var despatch = UyumsoftWcfClientHelper.DeserializeUbl<UyumsoftDespatch.DespatchInfo>(
            xml, "DespatchInfo", "http://tempuri.org/");
        EnsureTrackedSubmissionMatchesDocument(despatch.DespatchAdvice?.ID?.Value,
            despatch.DespatchAdvice?.UUID?.Value, despatch.DespatchAdvice?.DespatchLine?.Length ?? 0,
            submission.DocumentNo, submission.Uuid, work.Movements.Length);
        EnsureUyumsoftLinesMatch(despatch.DespatchAdvice!.DespatchLine, work.Movements);
        return despatch;
    }

    private async Task<bool> IsOriginalSubmissionPresentAsync(
        EDespatchSubmission submission, EDespatchMetadataUpdateWorkItem work, CancellationToken cancellationToken) =>
        await VerifyOriginalSubmissionAsync(
            () => EnsureTrackedSubmissionContainsCompleteDocumentAsync(options.Value,
                new SentDespatchInfo(submission.DocumentNo, submission.Uuid), work.Movements.Length,
                cancellationToken, work.Movements),
            () => IsOutboxDocumentNumberUsedAsync(options.Value, submission.DocumentNo, cancellationToken, requireCompleteResult: true));

    internal static bool ReadRecoveryDocumentNumberResult(
        UyumsoftDespatch.OutboxDespatchListResponse response, string documentNo)
    {
        EnsureSucceeded(response, "e-despatch recovery number verification");
        var page = response.Value;
        var items = page?.Items ?? [];
        if (items.Any(item => string.Equals(item.DespatchNumber?.Trim(), documentNo, StringComparison.OrdinalIgnoreCase)))
            return true;
        if (page is null || page.TotalCount != 0 || items.Length != 0)
            throw new InvalidOperationException(
                "Uyumsoft returned an incomplete or inconsistent outbox result. Document absence could not be verified.");
        return false;
    }

    internal static async Task<bool> VerifyOriginalSubmissionAsync(
        Func<Task> verifyUuid, Func<Task<bool>> isDocumentNumberUsed)
    {
        try
        {
            await verifyUuid();
            return true;
        }
        catch (UyumsoftServiceRejectionException exception) when (IsTrackedDocumentNotFound(exception))
        {
            if (await isDocumentNumberUsed())
                throw new EDespatchMetadataConflictException(
                    "The reserved Uyumsoft document number exists but its UUID could not be verified. Resubmission was blocked.");
            return false;
        }
    }
}
