using System.Security.Cryptography;
using System.Text.Json;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.Common.OfflineSync;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.VeritabaniIzleme;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.OfflineSync;

public sealed class MobileOfflineSyncService(
    AuthDbContext authDbContext,
    IClock clock,
    ILogger<MobileOfflineSyncService>? logger = null,
    IOptionsMonitor<DatabaseMonitoringOptions>? monitoringOptions = null)
{
    private const int StatusRetryAfterSeconds = 5;
    private const string PreReservationFailureMarker = "pre-reservation-validation";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan InFlightJoinTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan InFlightJoinPollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan PersistedIdentityConflictRevalidationInterval = TimeSpan.FromMinutes(5);
    // The lease includes a short hand-off window after bounded create execution,
    // so status checks cannot start a competing readback while the owner is active.
    internal static readonly TimeSpan ProcessingLeaseTimeout = DurableCreateExecution.Timeout + TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RecoveryTimeout = TimeSpan.FromSeconds(180);

    internal async Task<MobileOfflineSyncAcquireResult<TResponse>> AcquireAsync<TRequest, TResponse>(
        string operationCode,
        Guid requestedByUserId,
        int warehouseNo,
        Guid clientRequestId,
        TRequest requestPayload,
        Func<string?, CancellationToken, Task<TResponse?>> recoverAsync,
        CancellationToken cancellationToken,
        bool preventReexecutionAfterUncertainOutcome = false,
        bool verifyCompletedWithRecovery = false,
        TimeSpan? recentCompletedDuplicateWindow = null,
        bool forceCreateNew = false,
        Func<CancellationToken, Task>? validateBeforeReservation = null,
        object? logicalRequestPayload = null,
        Action<string>? restoreRequestPayload = null)
    {
        var normalizedClientRequestId = NormalizeClientRequestId(clientRequestId);
        var requestJson = JsonSerializer.Serialize(requestPayload, JsonOptions);
        var logicalRequestJson = logicalRequestPayload is null
            ? requestJson
            : JsonSerializer.Serialize(logicalRequestPayload, JsonOptions);
        var requestFingerprint = ComputeLogicalFingerprint(logicalRequestJson, operationCode);

        await using var logicalRequestLock = await OfflineLogicalRequestLock.AcquireAsync(
            authDbContext,
            operationCode,
            requestedByUserId,
            warehouseNo,
            requestFingerprint,
            cancellationToken);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var existing = await GetTrackedAsync(
                operationCode,
                requestedByUserId,
                normalizedClientRequestId,
                cancellationToken);

            if (existing is not null)
            {
                var storedRequestJson = existing.RequestPayload;
                var preservePreparedRequest = logicalRequestPayload is not null &&
                    !IsEditablePreReservationFailure(existing) && !string.IsNullOrWhiteSpace(storedRequestJson);
                var matchesLegacyPreparedRequest = preservePreparedRequest &&
                    string.Equals(existing.RequestFingerprint, ComputeLogicalFingerprint(storedRequestJson!), StringComparison.Ordinal) &&
                    PurchaseCreateRequestIdentity.MatchesLegacyRequest(operationCode, storedRequestJson!, logicalRequestJson);
                var result = await ResolveAcquireAsync(
                    existing,
                    requestFingerprint,
                    preservePreparedRequest ? storedRequestJson! : requestJson,
                    recoverAsync,
                    cancellationToken,
                    preventReexecutionAfterUncertainOutcome,
                    verifyCompletedWithRecovery,
                    validateBeforeReservation,
                    matchesLegacyPreparedRequest);
                if (result.State == MobileOfflineSyncAcquireState.Proceed && preservePreparedRequest)
                {
                    restoreRequestPayload?.Invoke(storedRequestJson!);
                }
                return result;
            }

            if (!forceCreateNew && recentCompletedDuplicateWindow > TimeSpan.Zero)
            {
                var recentCompletedDuplicate = await FindRecentCompletedLogicalDuplicateAsync(
                    operationCode,
                    requestedByUserId,
                    warehouseNo,
                    normalizedClientRequestId,
                    requestFingerprint,
                    recentCompletedDuplicateWindow.Value,
                    cancellationToken,
                    logicalRequestPayload is null ? null : logicalRequestJson);

                if (recentCompletedDuplicate is not null)
                {
                    var completedResult = await ResolveCompletedAcquireAsync<TResponse>(
                        recentCompletedDuplicate,
                        recoverAsync,
                        cancellationToken,
                        verifyCompletedWithRecovery);
                    var alias = new MobileOfflineSyncRequest(
                        Guid.NewGuid(),
                        operationCode,
                        requestedByUserId,
                        warehouseNo,
                        normalizedClientRequestId,
                        requestFingerprint,
                        recentCompletedDuplicate.RequestPayload ?? requestJson,
                        clock.UtcNow);
                    alias.MarkCompleted(
                        JsonSerializer.Serialize(completedResult.Response, JsonOptions),
                        clock.UtcNow);
                    await authDbContext.MobileOfflineSyncRequests.AddAsync(alias, cancellationToken);
                    await authDbContext.SaveChangesAsync(cancellationToken);

                    logger?.LogWarning(
                        "Recent duplicate create was replayed without a new Mikro write. OperationCode={OperationCode}, OriginalClientRequestId={OriginalClientRequestId}, ReplayedClientRequestId={ReplayedClientRequestId}, WindowMinutes={WindowMinutes}",
                        operationCode,
                        recentCompletedDuplicate.ClientRequestId,
                        normalizedClientRequestId,
                        recentCompletedDuplicateWindow.Value.TotalMinutes);

                    return completedResult;
                }
            }

            var unresolvedDuplicate = await FindUnresolvedLogicalDuplicateAsync(
                operationCode,
                requestedByUserId,
                warehouseNo,
                normalizedClientRequestId,
                requestFingerprint,
                cancellationToken,
                logicalRequestPayload is null ? null : logicalRequestJson);

            if (unresolvedDuplicate is not null)
            {
                throw new OperationConflictException(
                    OperationConflictErrorCodes.MikroWriteInProgress,
                    $"Ayni kayit icerigi daha once {unresolvedDuplicate.ClientRequestId} istek kimligiyle gonderildi ve sonucu henuz kesinlesmedi. Yeni istek kimligiyle tekrar yazmayin; onceki kimlikle durum kontrolu yapin.",
                    retryable: true,
                    relatedClientRequestId: Guid.Parse(unresolvedDuplicate.ClientRequestId));
            }

            if (validateBeforeReservation is not null)
            {
                try
                {
                    await validateBeforeReservation(cancellationToken);
                }
                catch (Exception exception) when (ShouldPersistValidationFailure(exception, cancellationToken))
                {
                    await PersistPreReservationFailureAsync(
                        operationCode,
                        requestedByUserId,
                        warehouseNo,
                        normalizedClientRequestId,
                        requestFingerprint,
                        requestJson,
                        exception,
                        cancellationToken);
                    throw;
                }
            }

            var record = new MobileOfflineSyncRequest(
                Guid.NewGuid(),
                operationCode,
                requestedByUserId,
                warehouseNo,
                normalizedClientRequestId,
                requestFingerprint,
                requestJson,
                clock.UtcNow);

            await authDbContext.MobileOfflineSyncRequests.AddAsync(record, cancellationToken);

            try
            {
                await authDbContext.SaveChangesAsync(cancellationToken);
                return MobileOfflineSyncAcquireResult<TResponse>.Proceed();
            }
            catch (DbUpdateException) when (attempt == 0)
            {
                authDbContext.ChangeTracker.Clear();
            }
        }

        throw new InvalidOperationException("Offline sync request could not be reserved.");
    }

    // A similarity prompt is not a failed write. A confirmation can reuse the same request id.
    private static bool ShouldPersistValidationFailure(Exception exception, CancellationToken cancellationToken) =>
        exception is not OperationConflictException { ErrorCode: OperationConflictErrorCodes.CompanyReceivingSimilarReceipt } &&
        (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested);

    private async Task PersistPreReservationFailureAsync(
        string operationCode,
        Guid requestedByUserId,
        int warehouseNo,
        string normalizedClientRequestId,
        string requestFingerprint,
        string requestJson,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var failure = OfflineWriteFailureClassifier.Classify(exception);
        var record = new MobileOfflineSyncRequest(
            Guid.NewGuid(),
            operationCode,
            requestedByUserId,
            warehouseNo,
            normalizedClientRequestId,
            requestFingerprint,
            requestJson,
            clock.UtcNow);
        record.ReplacePreReservationFailure(
            requestFingerprint,
            requestJson,
            Truncate(failure.Message, 1000),
            failure.ErrorCode,
            failure.Retryable,
            PreReservationFailureMarker,
            clock.UtcNow);

        await authDbContext.MobileOfflineSyncRequests.AddAsync(record, cancellationToken);
        try
        {
            await authDbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            authDbContext.ChangeTracker.Clear();
            var existing = await GetTrackedAsync(
                operationCode,
                requestedByUserId,
                normalizedClientRequestId,
                cancellationToken);
            if (existing is null)
            {
                throw;
            }
        }
    }

    internal async Task CompleteAsync<TResponse>(
        string operationCode,
        Guid requestedByUserId,
        Guid clientRequestId,
        TResponse response,
        CancellationToken cancellationToken)
    {
        var normalizedClientRequestId = NormalizeClientRequestId(clientRequestId);
        var responsePayload = JsonSerializer.Serialize(response, JsonOptions);
        var record = await GetTrackedAsync(
            operationCode,
            requestedByUserId,
            normalizedClientRequestId,
            cancellationToken);

        if (record is null)
        {
            throw new KeyNotFoundException("Offline sync request was not found.");
        }

        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (record.Status == MobileOfflineSyncRequestStatus.Completed)
            {
                return;
            }

            ThrowIfReviewRequired(record);
            record.MarkCompleted(responsePayload, clock.UtcNow);

            try
            {
                await authDbContext.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateConcurrencyException exception)
            {
                authDbContext.ChangeTracker.Clear();
                record = await GetTrackedAsync(
                    operationCode,
                    requestedByUserId,
                    normalizedClientRequestId,
                    cancellationToken)
                    ?? throw new KeyNotFoundException("Offline sync request was not found.");

                if (record.Status == MobileOfflineSyncRequestStatus.Completed)
                {
                    return;
                }

                ThrowIfReviewRequired(record);
                if (attempt == 2)
                {
                    throw new OperationConflictException(
                        OperationConflictErrorCodes.MikroWriteInProgress,
                        "The request completion state changed concurrently. Retry with the same clientRequestId.",
                        retryable: true,
                        innerException: exception);
                }
            }
        }
    }

    internal async Task MarkFailedAsync(
        string operationCode,
        Guid requestedByUserId,
        Guid clientRequestId,
        string errorMessage,
        CancellationToken cancellationToken,
        string? errorCode = null,
        bool? retryable = null)
    {
        var record = await GetTrackedAsync(
            operationCode,
            requestedByUserId,
            NormalizeClientRequestId(clientRequestId),
            cancellationToken);

        if (record is null)
        {
            return;
        }

        record.MarkFailed(Truncate(errorMessage, 1000), clock.UtcNow, errorCode, retryable);
        try
        {
            await authDbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A stale attempt must not overwrite a newer owner or a completed result.
            await authDbContext.Entry(record).ReloadAsync(cancellationToken);
        }
    }

    internal async Task<OfflineSyncStatusDto<TResponse>> GetStatusAsync<TResponse>(
        string operationCode,
        Guid requestedByUserId,
        Guid clientRequestId,
        Func<string?, CancellationToken, Task<TResponse?>> recoverAsync,
        CancellationToken cancellationToken,
        bool verifyCompletedWithRecovery = false)
    {
        var record = await GetTrackedAsync(
            operationCode,
            requestedByUserId,
            NormalizeClientRequestId(clientRequestId),
            cancellationToken)
            ?? throw new KeyNotFoundException("Offline sync request was not found.");

        TResponse? result = default;

        if (record.Status == MobileOfflineSyncRequestStatus.Completed)
        {
            result = verifyCompletedWithRecovery
                ? await VerifyCompletedAsync(record, recoverAsync, cancellationToken)
                : DeserializeResponse<TResponse>(record.ResponsePayload);
        }
        else if (record.Retryable != false &&
                 (record.Status != MobileOfflineSyncRequestStatus.Processing ||
                  IsProcessingLeaseExpired(record)))
        {
            var expiryCandidate = IsUnwrittenExpiryCandidate(record);
            result = await TryRecoverAsync(record, recoverAsync, cancellationToken);
            if (result is null)
            {
                if (expiryCandidate)
                {
                    await ExpireUnwrittenAfterReadbackAsync(record, cancellationToken);
                }
                await MarkExpiredProcessingAsUnconfirmedAsync(record);
                await ClassifyLegacyUncertainFailureAsync(record);
            }
        }

        var externalStatus = record.Status.ToExternalValue();
        var clientDecision = SafeWriteClientContract.Resolve(
            externalStatus,
            record.ErrorCode,
            record.Retryable);

        return new OfflineSyncStatusDto<TResponse>(
            clientRequestId,
            record.OperationCode,
            externalStatus,
            record.CreatedAtUtc,
            record.CompletedAtUtc,
            OperationConflictMessages.Resolve(record.ErrorCode, record.ErrorMessage),
            record.ErrorCode,
            record.Retryable,
            record.Status == MobileOfflineSyncRequestStatus.Processing || record.Retryable == true
                ? StatusRetryAfterSeconds
                : null,
            result,
            clientDecision.RecoveryState,
            clientDecision.RecommendedAction);
    }

    private static string NormalizeClientRequestId(Guid clientRequestId) =>
        clientRequestId.ToString("D").ToLowerInvariant();

    internal static string ToTraceKey(Guid clientRequestId)
    {
        var encoded = Convert.ToBase64String(clientRequestId.ToByteArray());
        return "FR" + encoded
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    internal static TRequest DeserializeRequest<TRequest>(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            throw new InvalidOperationException("Offline sync request payload was not stored.");
        }

        var request = JsonSerializer.Deserialize<TRequest>(payload, JsonOptions);
        return request ?? throw new InvalidOperationException(
            "Offline sync request payload could not be deserialized.");
    }

    private async Task<MobileOfflineSyncAcquireResult<TResponse>> ResolveAcquireAsync<TResponse>(
        MobileOfflineSyncRequest existing,
        string requestFingerprint,
        string requestJson,
        Func<string?, CancellationToken, Task<TResponse?>> recoverAsync,
        CancellationToken cancellationToken,
        bool preventReexecutionAfterUncertainOutcome,
        bool verifyCompletedWithRecovery,
        Func<CancellationToken, Task>? validateBeforeReservation,
        bool matchesLegacyPreparedRequest = false)
    {
        if (validateBeforeReservation is not null && IsEditablePreReservationFailure(existing))
        {
            if (CanReplayPersistedIdentityConflict(existing, requestFingerprint, clock.UtcNow))
            {
                throw new OperationConflictException(
                    existing.ErrorCode!,
                    existing.ErrorMessage!,
                    retryable: false);
            }

            return await RetryAfterPreReservationFailureAsync<TResponse>(
                existing,
                requestFingerprint,
                requestJson,
                validateBeforeReservation,
                cancellationToken);
        }

        try
        {
            if (!MatchesLogicalRequest(existing, requestFingerprint) && !matchesLegacyPreparedRequest)
            {
                throw new InvalidOperationException(
                    "The same clientRequestId was already used with a different request payload.");
            }
        }
        catch (InvalidOperationException exception)
        {
            throw new OperationConflictException(
                OperationConflictErrorCodes.ClientRequestPayloadMismatch,
                exception.Message,
                retryable: false,
                innerException: exception);
        }

        if (existing.Status == MobileOfflineSyncRequestStatus.Completed)
        {
            return await ResolveCompletedAcquireAsync(
                existing,
                recoverAsync,
                cancellationToken,
                verifyCompletedWithRecovery);
        }

        if (existing.Status == MobileOfflineSyncRequestStatus.Processing &&
            !IsProcessingLeaseExpired(existing))
        {
            if (authDbContext.Database.IsRelational())
            {
                await WaitForInFlightResolutionAsync(existing, cancellationToken);
            }

            if (existing.Status == MobileOfflineSyncRequestStatus.Completed)
            {
                return await ResolveCompletedAcquireAsync(
                    existing,
                    recoverAsync,
                    cancellationToken,
                    verifyCompletedWithRecovery);
            }

            if (existing.Status == MobileOfflineSyncRequestStatus.Processing)
            {
                return MobileOfflineSyncAcquireResult<TResponse>.Processing();
            }
        }

        ThrowIfReviewRequired(existing);

        var expiryCandidate = IsUnwrittenExpiryCandidate(existing);
        var recovered = await TryRecoverAsync(existing, recoverAsync, cancellationToken);
        if (recovered is not null)
        {
            return MobileOfflineSyncAcquireResult<TResponse>.Completed(recovered);
        }

        if (expiryCandidate)
        {
            await ExpireUnwrittenAfterReadbackAsync(existing, cancellationToken);
            ThrowIfReviewRequired(existing);
        }

        await MarkExpiredProcessingAsUnconfirmedAsync(existing);
        await ClassifyLegacyUncertainFailureAsync(existing);

        if (preventReexecutionAfterUncertainOutcome &&
            (existing.Status == MobileOfflineSyncRequestStatus.Processing ||
             existing.ErrorCode is OperationConflictErrorCodes.MikroWriteInProgress or
                 OperationConflictErrorCodes.MikroWriteOutcomeUnconfirmed or
                 OperationConflictErrorCodes.MikroDocumentIncomplete ||
             IsUncertainWriteOutcome(existing.ErrorMessage)))
        {
            return MobileOfflineSyncAcquireResult<TResponse>.Processing();
        }

        if (existing.Status == MobileOfflineSyncRequestStatus.Failed || IsProcessingLeaseExpired(existing))
        {
            existing.RestartProcessing(requestFingerprint, requestJson, clock.UtcNow);
            try
            {
                await authDbContext.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                await authDbContext.Entry(existing).ReloadAsync(cancellationToken);
                ThrowIfReviewRequired(existing);
                if (existing.Status == MobileOfflineSyncRequestStatus.Completed)
                {
                    return await ResolveCompletedAcquireAsync(
                        existing,
                        recoverAsync,
                        cancellationToken,
                        verifyCompletedWithRecovery);
                }

                return MobileOfflineSyncAcquireResult<TResponse>.Processing();
            }
            return MobileOfflineSyncAcquireResult<TResponse>.Proceed();
        }

        return MobileOfflineSyncAcquireResult<TResponse>.Processing();
    }

    private async Task<MobileOfflineSyncAcquireResult<TResponse>> RetryAfterPreReservationFailureAsync<TResponse>(
        MobileOfflineSyncRequest existing,
        string requestFingerprint,
        string requestJson,
        Func<CancellationToken, Task> validateBeforeReservation,
        CancellationToken cancellationToken)
    {
        try
        {
            await validateBeforeReservation(cancellationToken);
        }
        catch (Exception exception) when (ShouldPersistValidationFailure(exception, cancellationToken))
        {
            var failure = OfflineWriteFailureClassifier.Classify(exception);
            existing.ReplacePreReservationFailure(
                requestFingerprint,
                requestJson,
                Truncate(failure.Message, 1000),
                failure.ErrorCode,
                failure.Retryable,
                PreReservationFailureMarker,
                clock.UtcNow);
            await SavePreReservationRetryAsync(existing, cancellationToken);
            throw;
        }

        existing.RestartAfterPreReservationFailure(requestFingerprint, requestJson, clock.UtcNow);
        await SavePreReservationRetryAsync(existing, cancellationToken);
        return MobileOfflineSyncAcquireResult<TResponse>.Proceed();
    }

    private async Task SavePreReservationRetryAsync(
        MobileOfflineSyncRequest existing,
        CancellationToken cancellationToken)
    {
        try
        {
            await authDbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            await authDbContext.Entry(existing).ReloadAsync(cancellationToken);
            throw new OperationConflictException(
                OperationConflictErrorCodes.MikroWriteInProgress,
                "Kayit ayni anda baska bir istek tarafindan degistirildi. Ayni istek kimligiyle durumu yeniden kontrol edin.",
                retryable: true,
                innerException: exception);
        }
    }

    private static bool IsEditablePreReservationFailure(MobileOfflineSyncRequest record)
    {
        if (record.Status != MobileOfflineSyncRequestStatus.Failed || record.Retryable != false)
        {
            return false;
        }

        if (string.Equals(
                record.ResponsePayload,
                PreReservationFailureMarker,
                StringComparison.Ordinal))
        {
            return true;
        }

        if (record.ErrorCode == OperationConflictErrorCodes.MikroDocumentIdentityConflict)
        {
            return true;
        }

        return record.ErrorCode == OperationConflictErrorCodes.SafeWriteValidationRejected &&
               record.ErrorMessage?.Contains(
                   "Mikro'ya evrak yazilmadi",
                   StringComparison.OrdinalIgnoreCase) == true;
    }

    private static bool CanReplayPersistedIdentityConflict(
        MobileOfflineSyncRequest record,
        string requestFingerprint,
        DateTime utcNow)
    {
        return record.ErrorCode == OperationConflictErrorCodes.MikroDocumentIdentityConflict &&
               record.Retryable == false &&
               !string.IsNullOrWhiteSpace(record.ErrorMessage) &&
               MatchesLogicalRequest(record, requestFingerprint) &&
               record.UpdatedAtUtc is { } updatedAtUtc &&
               updatedAtUtc > utcNow.Subtract(PersistedIdentityConflictRevalidationInterval);
    }

    private async Task WaitForInFlightResolutionAsync(
        MobileOfflineSyncRequest record,
        CancellationToken cancellationToken)
    {
        var startedAt = System.Diagnostics.Stopwatch.GetTimestamp();

        while (System.Diagnostics.Stopwatch.GetElapsedTime(startedAt) < InFlightJoinTimeout)
        {
            await Task.Delay(InFlightJoinPollInterval, cancellationToken);
            await authDbContext.Entry(record).ReloadAsync(cancellationToken);

            if (record.Status != MobileOfflineSyncRequestStatus.Processing)
            {
                logger?.LogInformation(
                    "A repeated safe create request joined its existing result. OperationCode={OperationCode}, ClientRequestId={ClientRequestId}, Status={Status}",
                    record.OperationCode,
                    record.ClientRequestId,
                    record.Status);
                return;
            }
        }
    }

    private async Task<MobileOfflineSyncAcquireResult<TResponse>> ResolveCompletedAcquireAsync<TResponse>(
        MobileOfflineSyncRequest record,
        Func<string?, CancellationToken, Task<TResponse?>> recoverAsync,
        CancellationToken cancellationToken,
        bool verifyCompletedWithRecovery)
    {
        var response = verifyCompletedWithRecovery
            ? await VerifyCompletedAsync(record, recoverAsync, cancellationToken)
            : DeserializeResponse<TResponse>(record.ResponsePayload);

        return MobileOfflineSyncAcquireResult<TResponse>.Completed(response);
    }

    private async Task<TResponse> VerifyCompletedAsync<TResponse>(
        MobileOfflineSyncRequest record,
        Func<string?, CancellationToken, Task<TResponse?>> recoverAsync,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var recoveryTimeout = new CancellationTokenSource(RecoveryTimeout);

        try
        {
            var recovered = await recoverAsync(record.RequestPayload, recoveryTimeout.Token);
            if (recovered is null)
            {
                throw new OperationConflictException(
                    OperationConflictErrorCodes.MikroDocumentContentMismatch,
                    "The stored completed result could not be verified in Mikro. Manual review is required; do not reuse this clientRequestId.",
                    retryable: false);
            }

            return recovered;
        }
        catch (OperationConflictException exception)
        {
            await MarkCompletedVerificationFailedAsync(
                record,
                exception.Message,
                exception.ErrorCode,
                exception.Retryable);
            throw;
        }
        catch (Exception exception)
        {
            var rootCause = exception.GetBaseException();
            var errorMessage = string.IsNullOrWhiteSpace(rootCause.Message)
                ? "Completed result verification failed; the Mikro document could not be confirmed."
                : $"Completed result verification failed; the Mikro document could not be confirmed. {rootCause.Message}";

            await MarkCompletedVerificationFailedAsync(
                record,
                errorMessage,
                OperationConflictErrorCodes.MikroWriteOutcomeUnconfirmed,
                retryable: true);

            logger?.LogWarning(
                exception,
                "Completed offline write verification failed. OperationCode={OperationCode}, ClientRequestId={ClientRequestId}; the stored success response will not be replayed.",
                record.OperationCode,
                record.ClientRequestId);

            throw new OperationConflictException(
                OperationConflictErrorCodes.MikroWriteOutcomeUnconfirmed,
                errorMessage,
                retryable: true,
                innerException: exception);
        }
    }

    private async Task MarkCompletedVerificationFailedAsync(
        MobileOfflineSyncRequest record,
        string errorMessage,
        string errorCode,
        bool retryable)
    {
        record.MarkCompletedVerificationFailed(
            Truncate(errorMessage, 1000),
            clock.UtcNow,
            errorCode,
            retryable);

        try
        {
            using var persistenceTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await authDbContext.SaveChangesAsync(persistenceTimeout.Token);
        }
        catch (DbUpdateConcurrencyException)
        {
            await authDbContext.Entry(record).ReloadAsync(CancellationToken.None);
        }
    }

    internal static bool IsUncertainWriteOutcome(string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(errorMessage))
        {
            return false;
        }

        var normalized = errorMessage.Trim();
        return WriteTimeoutClassifier.ContainsTimeoutMarker(normalized) ||
               normalized.Contains("canceled", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("cancelled", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("write outcome could not be confirmed", StringComparison.OrdinalIgnoreCase);
    }

    private async Task ClassifyLegacyUncertainFailureAsync(MobileOfflineSyncRequest record)
    {
        if (record.Status != MobileOfflineSyncRequestStatus.Failed ||
            record.Retryable.HasValue ||
            !string.IsNullOrWhiteSpace(record.ErrorCode) ||
            !IsUncertainWriteOutcome(record.ErrorMessage))
        {
            return;
        }

        record.MarkFailed(
            OfflineWriteFailureClassifier.UnconfirmedMessage,
            clock.UtcNow,
            OperationConflictErrorCodes.MikroWriteOutcomeUnconfirmed,
            retryable: true);

        try
        {
            await authDbContext.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateConcurrencyException)
        {
            await authDbContext.Entry(record).ReloadAsync(CancellationToken.None);
        }
    }

    private async Task<TResponse?> TryRecoverAsync<TResponse>(
        MobileOfflineSyncRequest record,
        Func<string?, CancellationToken, Task<TResponse?>> recoverAsync,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var recoveryTimeout = new CancellationTokenSource(RecoveryTimeout);
        var recoveryCancellationToken = recoveryTimeout.Token;
        TResponse? recovered;
        try
        {
            recovered = await recoverAsync(record.RequestPayload, recoveryCancellationToken);
        }
        catch (OperationConflictException exception)
        {
            using var persistenceTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await MarkFailedAsync(record.OperationCode, record.RequestedByUserId,
                Guid.Parse(record.ClientRequestId), exception.Message, persistenceTimeout.Token,
                exception.ErrorCode, exception.Retryable);
            throw;
        }
        catch (Exception exception)
        {
            var rootCause = exception.GetBaseException();
            var errorMessage = string.IsNullOrWhiteSpace(rootCause.Message)
                ? "Recovery readback failed; the write outcome could not be confirmed."
                : $"Recovery readback failed; the write outcome could not be confirmed. {rootCause.Message}";

            using var persistenceTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await MarkFailedAsync(
                record.OperationCode,
                record.RequestedByUserId,
                Guid.Parse(record.ClientRequestId),
                errorMessage,
                persistenceTimeout.Token,
                OperationConflictErrorCodes.MikroWriteOutcomeUnconfirmed,
                retryable: true);

            logger?.LogWarning(
                exception,
                "Offline write recovery readback failed. OperationCode={OperationCode}, ClientRequestId={ClientRequestId}; the request was marked retryable instead of remaining Processing.",
                record.OperationCode,
                record.ClientRequestId);

            return default;
        }
        if (recovered is null)
        {
            return default;
        }

        record.MarkCompleted(JsonSerializer.Serialize(recovered, JsonOptions), clock.UtcNow);
        try
        {
            await authDbContext.SaveChangesAsync(recoveryCancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            await authDbContext.Entry(record).ReloadAsync(recoveryCancellationToken);
            ThrowIfReviewRequired(record);
            if (record.Status == MobileOfflineSyncRequestStatus.Completed)
                return DeserializeResponse<TResponse>(record.ResponsePayload);

            throw new OperationConflictException(OperationConflictErrorCodes.MikroWriteInProgress,
                "The request changed during readback. Retry with the same clientRequestId.", true);
        }
        return recovered;
    }

    private bool IsUnwrittenExpiryCandidate(MobileOfflineSyncRequest record)
    {
        var options = monitoringOptions?.CurrentValue ?? new DatabaseMonitoringOptions();
        return options.SafeWriteUnwrittenExpiryEnabled &&
               options.SafeWriteUnwrittenExpiryHours is >= 1 and <= 720 &&
               record.Status == MobileOfflineSyncRequestStatus.Failed &&
               record.Retryable == true &&
               record.ErrorCode == OperationConflictErrorCodes.SafeWriteRetryAllowed &&
               !string.IsNullOrWhiteSpace(record.RequestPayload) &&
               record.CreatedAtUtc <= clock.UtcNow.AddHours(-options.SafeWriteUnwrittenExpiryHours);
    }

    // Only call after a fresh readback. A failed readback changes the error code,
    // and the second eligibility check prevents cancelling an uncertain result.
    private async Task ExpireUnwrittenAfterReadbackAsync(
        MobileOfflineSyncRequest record,
        CancellationToken cancellationToken)
    {
        if (!IsUnwrittenExpiryCandidate(record)) return;

        var now = clock.UtcNow;
        var audit = new SafeWriteReviewAudit(
            Guid.NewGuid(), record.Id, "AutoExpireUnwritten", "Cancelled",
            "Bekleme suresi doldu; yeni Mikro kontrolunde belge bulunamadi.",
            record.RequestedByUserId, now, record.Status.ToExternalValue(), record.ErrorCode,
            "Cancelled", OperationConflictErrorCodes.SafeWriteUnwrittenExpired,
            OperationConflictMessages.SafeWriteUnwrittenExpired);
        record.CancelAfterManualReview(
            OperationConflictErrorCodes.SafeWriteUnwrittenExpired,
            OperationConflictMessages.SafeWriteUnwrittenExpired, now);
        authDbContext.SafeWriteReviewAudits.Add(audit);

        try
        {
            await authDbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            authDbContext.Entry(audit).State = EntityState.Detached;
            await authDbContext.Entry(record).ReloadAsync(cancellationToken);
            throw new OperationConflictException(
                OperationConflictErrorCodes.MikroWriteInProgress,
                "Bekleyen istek kontrol sirasinda degisti. Ayni istek kimligiyle durumunu yeniden kontrol edin.",
                retryable: true);
        }

        logger?.LogInformation(
            "Expired unwritten safe create request was cancelled after fresh Mikro readback. OperationCode={OperationCode}, ClientRequestId={ClientRequestId}, CreatedAtUtc={CreatedAtUtc}",
            record.OperationCode, record.ClientRequestId, record.CreatedAtUtc);
    }

    private static void ThrowIfReviewRequired(MobileOfflineSyncRequest record)
    {
        if (record.Retryable == false)
        {
            throw new OperationConflictException(
                record.ErrorCode ?? OperationConflictErrorCodes.MikroDocumentContentMismatch,
                record.ErrorMessage ?? "Manual review is required; do not submit a new request.", false);
        }
    }

    private Task<MobileOfflineSyncRequest?> GetTrackedAsync(
        string operationCode,
        Guid requestedByUserId,
        string normalizedClientRequestId,
        CancellationToken cancellationToken) =>
        authDbContext.MobileOfflineSyncRequests
            .FirstOrDefaultAsync(
                item =>
                    item.OperationCode == operationCode &&
                    item.RequestedByUserId == requestedByUserId &&
                    item.ClientRequestId == normalizedClientRequestId,
                cancellationToken);

    private async Task<MobileOfflineSyncRequest?> FindUnresolvedLogicalDuplicateAsync(
        string operationCode,
        Guid requestedByUserId,
        int warehouseNo,
        string normalizedClientRequestId,
        string requestFingerprint,
        CancellationToken cancellationToken,
        string? logicalRequestJson = null)
    {
        var candidates = await authDbContext.MobileOfflineSyncRequests
            .AsNoTracking()
            .Where(item =>
                item.OperationCode == operationCode &&
                item.RequestedByUserId == requestedByUserId &&
                item.WarehouseNo == warehouseNo &&
                item.ClientRequestId != normalizedClientRequestId &&
                (item.Status == MobileOfflineSyncRequestStatus.Processing ||
                 (item.Status == MobileOfflineSyncRequestStatus.Failed &&
                  item.Retryable == true &&
                  item.ErrorCode != OperationConflictErrorCodes.SafeWriteRetryAllowed &&
                  item.ErrorCode != OperationConflictErrorCodes.MikroWriteQueueBusy)))
            .OrderByDescending(item => item.UpdatedAtUtc ?? item.CreatedAtUtc)
            .ToArrayAsync(cancellationToken);

        return candidates.FirstOrDefault(candidate => MatchesLogicalRequest(candidate, requestFingerprint) ||
            MatchesLegacyPurchaseRequest(candidate, logicalRequestJson));
    }

    private async Task<MobileOfflineSyncRequest?> FindRecentCompletedLogicalDuplicateAsync(
        string operationCode,
        Guid requestedByUserId,
        int warehouseNo,
        string normalizedClientRequestId,
        string requestFingerprint,
        TimeSpan completedDuplicateWindow,
        CancellationToken cancellationToken,
        string? logicalRequestJson = null)
    {
        var cutoff = clock.UtcNow - completedDuplicateWindow;
        var candidates = await authDbContext.MobileOfflineSyncRequests
            .AsNoTracking()
            .Where(item =>
                item.OperationCode == operationCode &&
                item.RequestedByUserId == requestedByUserId &&
                item.WarehouseNo == warehouseNo &&
                item.ClientRequestId != normalizedClientRequestId &&
                item.Status == MobileOfflineSyncRequestStatus.Completed &&
                item.CompletedAtUtc >= cutoff)
            .OrderByDescending(item => item.CompletedAtUtc)
            .Take(20)
            .ToArrayAsync(cancellationToken);

        return candidates.FirstOrDefault(candidate => MatchesLogicalRequest(candidate, requestFingerprint) ||
            MatchesLegacyPurchaseRequest(candidate, logicalRequestJson));
    }

    private static bool MatchesLegacyPurchaseRequest(MobileOfflineSyncRequest record, string? logicalRequestJson) =>
        logicalRequestJson is not null && !string.IsNullOrWhiteSpace(record.RequestPayload) &&
        string.Equals(record.RequestFingerprint, ComputeLogicalFingerprint(record.RequestPayload), StringComparison.Ordinal) &&
        PurchaseCreateRequestIdentity.MatchesLegacyRequest(record.OperationCode, record.RequestPayload, logicalRequestJson);

    private bool IsProcessingLeaseExpired(MobileOfflineSyncRequest record)
    {
        if (record.Status != MobileOfflineSyncRequestStatus.Processing)
        {
            return false;
        }

        var referenceTime = record.UpdatedAtUtc ?? record.CreatedAtUtc;
        return DateTime.SpecifyKind(referenceTime, DateTimeKind.Utc) + ProcessingLeaseTimeout <= clock.UtcNow;
    }

    private async Task MarkExpiredProcessingAsUnconfirmedAsync(MobileOfflineSyncRequest record)
    {
        if (!IsProcessingLeaseExpired(record))
        {
            return;
        }

        using var persistenceTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await MarkFailedAsync(
            record.OperationCode,
            record.RequestedByUserId,
            Guid.Parse(record.ClientRequestId),
            "The processing lease expired and recovery readback did not find a completed document. The write outcome remains unconfirmed.",
            persistenceTimeout.Token,
            OperationConflictErrorCodes.MikroWriteOutcomeUnconfirmed,
            retryable: true);
    }

    private static TResponse DeserializeResponse<TResponse>(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            throw new InvalidOperationException("Offline sync request result was not stored.");
        }

        var response = JsonSerializer.Deserialize<TResponse>(payload, JsonOptions);
        return response ?? throw new InvalidOperationException("Offline sync request result could not be deserialized.");
    }

    private static bool MatchesLogicalRequest(
        MobileOfflineSyncRequest record,
        string requestFingerprint) =>
        string.Equals(record.RequestFingerprint, requestFingerprint, StringComparison.Ordinal) ||
        (!string.IsNullOrWhiteSpace(record.RequestPayload) &&
         string.Equals(
             ComputeLogicalFingerprint(record.RequestPayload, record.OperationCode),
             requestFingerprint,
             StringComparison.Ordinal));

    private static string ComputeLogicalFingerprint(string payload, string? operationCode = null)
    {
        using var document = JsonDocument.Parse(payload);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                document.RootElement.WriteTo(writer);
            }
            else
            {
                writer.WriteStartObject();
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (property.Name.Equals("clientRequestId", StringComparison.OrdinalIgnoreCase) ||
                        property.Name.Equals("requestedByUserId", StringComparison.OrdinalIgnoreCase) ||
                        property.Name.Equals("createdByUserId", StringComparison.OrdinalIgnoreCase) ||
                        property.Name.Equals("forceCreateNew", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    // Older virman requests did not serialize their zero financial amount.
                    if (operationCode == "stok-islemleri.virmanlar.create" && property.NameEquals("lines") &&
                        property.Value.ValueKind == JsonValueKind.Array)
                    {
                        writer.WritePropertyName(property.Name);
                        writer.WriteStartArray();
                        foreach (var line in property.Value.EnumerateArray())
                        {
                            writer.WriteStartObject();
                            foreach (var field in line.EnumerateObject())
                            {
                                if (field.NameEquals("amount") && field.Value.ValueKind == JsonValueKind.Number &&
                                    field.Value.TryGetDouble(out var amount) && amount == 0d)
                                    continue;
                                field.WriteTo(writer);
                            }
                            writer.WriteEndObject();
                        }
                        writer.WriteEndArray();
                    }
                    else
                    {
                        property.WriteTo(writer);
                    }
                }
                writer.WriteEndObject();
            }
        }

        var bytes = SHA256.HashData(stream.ToArray());
        return Convert.ToHexString(bytes);
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}

internal enum MobileOfflineSyncAcquireState
{
    Proceed = 1,
    Completed = 2,
    Processing = 3
}

internal sealed record MobileOfflineSyncAcquireResult<TResponse>(
    MobileOfflineSyncAcquireState State,
    TResponse? Response)
{
    public static MobileOfflineSyncAcquireResult<TResponse> Proceed() =>
        new(MobileOfflineSyncAcquireState.Proceed, default);

    public static MobileOfflineSyncAcquireResult<TResponse> Completed(TResponse response) =>
        new(MobileOfflineSyncAcquireState.Completed, response);

    public static MobileOfflineSyncAcquireResult<TResponse> Processing() =>
        new(MobileOfflineSyncAcquireState.Processing, default);
}

internal static class MobileOfflineSyncRequestStatusExtensions
{
    public static string ToExternalValue(this MobileOfflineSyncRequestStatus status) =>
        status switch
        {
            MobileOfflineSyncRequestStatus.Processing => "Processing",
            MobileOfflineSyncRequestStatus.Completed => "Completed",
            MobileOfflineSyncRequestStatus.Failed => "Failed",
            MobileOfflineSyncRequestStatus.Cancelled => "Cancelled",
            _ => status.ToString()
        };
}
