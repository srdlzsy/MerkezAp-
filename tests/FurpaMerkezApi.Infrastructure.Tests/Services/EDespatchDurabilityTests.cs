using System.Text.Json;
using FurpaMerkezApi.Application.Abstractions.Services;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using FurpaMerkezApi.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using UyumsoftDespatch = FurpaMerkezApi.Infrastructure.Services.ServiceReferences.Uyumsoft.Despatch;

namespace FurpaMerkezApi.Infrastructure.Tests.Services;

public sealed class EDespatchDurabilityTests
{
    private const string Number = "FRM2026600132160";
    private const string Uuid = "0d594419-f940-4f7f-acaf-36ee7735bc21";
    private const string Key = "InterWarehouseShipment:56:F56:88015";
    private static readonly SendEDespatchRequest Request = new(
        EDespatchDocumentType.InterWarehouseShipment, 56, "F56", 88015, "16ABC123", "Test Driver", "11111111111");

    [Fact]
    public void PartialMetadata_WithMatchingIdentity_CanBeCompleted()
    {
        var first = Row();
        first.sth_belge_no = Number;
        first.sth_aciklama = Uuid;
        first.sth_kilitli = true;
        var second = Row();
        Assert.False(EDespatchService.HasMatchingSentMarker([first, second], Number, Uuid));
        second.sth_belge_no = Number;
        second.sth_aciklama = Uuid;
        second.sth_kilitli = true;
        Assert.True(EDespatchService.HasMatchingSentMarker([first, second], Number, Uuid));
    }

    [Fact]
    public void MatchingIdentity_WithoutMikroLock_IsNotComplete()
    {
        var row = Row();
        row.sth_belge_no = Number;
        row.sth_aciklama = Uuid;
        row.sth_kilitli = false;
        Assert.False(EDespatchService.HasMatchingSentMarker([row], Number, Uuid));
    }

    [Fact]
    public void DifferentIdentity_CannotBeOverwritten()
    {
        var row = Row();
        row.sth_belge_no = "FRM2026600132999";
        row.sth_aciklama = Guid.NewGuid().ToString();
        Assert.Throws<EDespatchMetadataConflictException>(() => EDespatchService.HasMatchingSentMarker([row], Number, Uuid));
    }

    [Theory]
    [InlineData("quantity")]
    [InlineData("stock")]
    [InlineData("unit")]
    [InlineData("warehouse")]
    [InlineData("cancelled")]
    public void Snapshot_RejectsChangedContentEvenWhenGuidIsUnchanged(string change)
    {
        var row = Row();
        var snapshot = EDespatchMovementSnapshot.From(row);
        switch (change)
        {
            case "quantity": row.sth_miktar = 27; break;
            case "stock": row.sth_stok_kod = "008369"; break;
            case "unit": row.sth_birim_pntr = 2; break;
            case "warehouse": row.sth_nakliyedeposu = 120; break;
            case "cancelled": row.sth_iptal = true; break;
        }
        Assert.Throws<EDespatchMetadataConflictException>(() => EDespatchService.EnsureSnapshotMatches([snapshot], [row]));
    }

    [Fact]
    public void Snapshot_RejectsNewLineButAllowsItsOwnMetadataUpdates()
    {
        var row = Row();
        var snapshot = EDespatchMovementSnapshot.From(row);
        Assert.Throws<EDespatchMetadataConflictException>(() => EDespatchService.EnsureSnapshotMatches([snapshot], [row, Row()]));
        row.sth_belge_no = Number;
        row.sth_aciklama = Uuid;
        row.sth_kilitli = true;
        EDespatchService.EnsureSnapshotMatches([snapshot], [row]);
    }

    [Fact]
    public void Snapshot_AllowsOnlyExpectedEDespatchDateChangeDuringMetadataRetry()
    {
        var row = Row();
        row.sth_tarih = new DateTime(2026, 10, 8);
        var snapshot = EDespatchMovementSnapshot.From(row);
        row.sth_tarih = new DateTime(2026, 11, 20);

        EDespatchService.EnsureSnapshotMatches(
            [snapshot],
            [row],
            EDespatchDocumentType.InterWarehouseShipment,
            new DateTime(2026, 11, 20));
        Assert.Throws<EDespatchMetadataConflictException>(() =>
            EDespatchService.EnsureSnapshotMatches(
                [snapshot],
                [row],
                EDespatchDocumentType.InterWarehouseShipment,
                new DateTime(2026, 11, 21)));
    }

    [Fact]
    public void MatchingMetadata_RequiresEDespatchMovementAndDocumentDates()
    {
        var row = Row();
        var issuedAtLocal = new DateTime(2026, 11, 20, 14, 30, 0);
        row.sth_belge_no = Number;
        row.sth_aciklama = Uuid;
        row.sth_kilitli = true;
        row.sth_tarih = issuedAtLocal.Date;
        row.sth_belge_tarih = issuedAtLocal.Date.AddDays(-1);
        row.sth_lastup_date = issuedAtLocal;

        Assert.False(EDespatchService.HasMatchingSentMetadata([row], Number, Uuid, issuedAtLocal));
        row.sth_belge_tarih = issuedAtLocal.Date;
        Assert.True(EDespatchService.HasMatchingSentMetadata([row], Number, Uuid, issuedAtLocal));
        row.sth_lastup_date = issuedAtLocal.AddMinutes(-1);
        Assert.False(EDespatchService.HasMatchingSentMetadata([row], Number, Uuid, issuedAtLocal));
    }

    [Fact]
    public void RequiresMovementDateUpdate_ReturnsFalseOnlyWhenAllRowsAlreadyMatchIssuedDate()
    {
        var issuedDate = new DateTime(2026, 12, 4);
        var first = Row();
        first.sth_tarih = issuedDate;
        var second = Row();
        second.sth_tarih = issuedDate;

        Assert.False(EDespatchService.RequiresMovementDateUpdate([first, second], issuedDate));

        second.sth_tarih = issuedDate.AddDays(-1);
        Assert.True(EDespatchService.RequiresMovementDateUpdate([first, second], issuedDate));

        second.sth_tarih = issuedDate.AddHours(9);
        Assert.True(EDespatchService.RequiresMovementDateUpdate([first, second], issuedDate));

        second.sth_tarih = null;
        Assert.True(EDespatchService.RequiresMovementDateUpdate([first, second], issuedDate));
    }

    [Fact]
    public void BuildSentMetadataUpdateSetters_OmitsMovementDateWhenUnchangedAndIncludesWhenChanged()
    {
        var issuedAtLocal = new DateTime(2026, 12, 4, 9, 43, 57);
        var issuedDate = issuedAtLocal.Date;

        var sameDaySetters = EDespatchService.BuildSentMetadataUpdateSetters(
            includeMovementDate: false,
            issuedAtLocal,
            issuedDate,
            Number,
            Uuid,
            "16DEP16",
            "TESLIM EDEN",
            "TESLIM ALAN",
            "11111111111");
        var crossDaySetters = EDespatchService.BuildSentMetadataUpdateSetters(
            includeMovementDate: true,
            issuedAtLocal,
            issuedDate,
            Number,
            Uuid,
            "16DEP16",
            "TESLIM EDEN",
            "TESLIM ALAN",
            "11111111111");

        Assert.DoesNotContain(nameof(STOK_HAREKETLERI.sth_tarih), sameDaySetters.ToString(), StringComparison.Ordinal);
        Assert.Contains(nameof(STOK_HAREKETLERI.sth_belge_tarih), sameDaySetters.ToString(), StringComparison.Ordinal);
        Assert.Contains(nameof(STOK_HAREKETLERI.sth_belge_no), sameDaySetters.ToString(), StringComparison.Ordinal);
        Assert.Contains(nameof(STOK_HAREKETLERI.sth_aciklama), sameDaySetters.ToString(), StringComparison.Ordinal);
        Assert.Contains(nameof(STOK_HAREKETLERI.sth_tarih), crossDaySetters.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void CompanyReturnSnapshot_AllowsMikroTechnicalTargetWarehouseNormalization()
    {
        var row = Row();
        row.sth_giris_depo_no = 0;
        var snapshot = EDespatchMovementSnapshot.From(row);
        row.sth_giris_depo_no = 1;

        EDespatchService.EnsureSnapshotMatches([snapshot], [row], EDespatchDocumentType.CompanyReturn);
    }

    [Fact]
    public void CompanyReturnSnapshot_RejectsUnexpectedTargetWarehouse()
    {
        var row = Row();
        row.sth_giris_depo_no = 0;
        var snapshot = EDespatchMovementSnapshot.From(row);
        row.sth_giris_depo_no = 2;

        Assert.Throws<EDespatchMetadataConflictException>(() =>
            EDespatchService.EnsureSnapshotMatches([snapshot], [row], EDespatchDocumentType.CompanyReturn));
    }

    [Fact]
    public void InterWarehouseSnapshot_AllowsCompletedWarehouseAcceptanceTransition()
    {
        var row = Row();
        row.sth_cikis_depo_no = 135;
        row.sth_giris_depo_no = 60;
        row.sth_nakliyedeposu = 57;
        row.sth_nakliyedurumu = 0;
        var snapshot = EDespatchMovementSnapshot.From(row, EDespatchDocumentType.InterWarehouseShipment);

        row.sth_giris_depo_no = 57;
        row.sth_nakliyedeposu = 60;
        row.sth_nakliyedurumu = 1;

        EDespatchService.EnsureSnapshotMatches(
            [snapshot],
            [row],
            EDespatchDocumentType.InterWarehouseShipment);
    }

    [Fact]
    public void InterWarehouseSnapshot_RejectsWarehouseSwapWithoutCompletedAcceptance()
    {
        var row = Row();
        row.sth_cikis_depo_no = 135;
        row.sth_giris_depo_no = 60;
        row.sth_nakliyedeposu = 57;
        row.sth_nakliyedurumu = 0;
        var snapshot = EDespatchMovementSnapshot.From(row, EDespatchDocumentType.InterWarehouseShipment);

        row.sth_giris_depo_no = 57;
        row.sth_nakliyedeposu = 60;

        Assert.Throws<EDespatchMetadataConflictException>(() =>
            EDespatchService.EnsureSnapshotMatches(
                [snapshot],
                [row],
                EDespatchDocumentType.InterWarehouseShipment));
    }

    [Fact]
    public void Snapshot_AllowsEquivalentBinaryDecimalAmount()
    {
        var row = Row();
        row.sth_tutar = 239.4;
        var snapshot = EDespatchMovementSnapshot.From(row);
        row.sth_tutar = 239.39999999999998;

        EDespatchService.EnsureSnapshotMatches([snapshot], [row]);
    }

    [Fact]
    public void Snapshot_RejectsMeaningfulAmountChange()
    {
        var row = Row();
        row.sth_tutar = 239.4;
        var snapshot = EDespatchMovementSnapshot.From(row);
        row.sth_tutar = 239.41;

        Assert.Throws<EDespatchMetadataConflictException>(() =>
            EDespatchService.EnsureSnapshotMatches([snapshot], [row]));
    }

    [Fact]
    public void NeedsReview_CanBeReopenedOnlyOnceForMetadataRecovery()
    {
        var submission = Submission();
        submission.ConfirmSubmission(DateTime.UtcNow);
        submission.RequireReview("Legacy target warehouse normalization conflict.");

        submission.ReopenMetadataReview(DateTime.UtcNow);

        Assert.Equal(EDespatchSubmissionStatus.PendingMetadata, submission.Status);
        Assert.Equal(1, submission.AttemptCount);
        Assert.Null(submission.LastError);
    }

    [Fact]
    public async Task PdfLookup_WorksBeforeMikroMetadataAndAfterRestart()
    {
        var options = Options();
        await using (var writer = new AuthDbContext(options))
        {
            var submission = Submission();
            submission.ConfirmSubmission(DateTime.UtcNow);
            writer.EDespatchSubmissions.Add(submission);
            await writer.SaveChangesAsync();
        }
        await using var reader = new AuthDbContext(options);
        var result = await EDespatchService.FindConfirmedSubmissionAsync(reader, Request, CancellationToken.None);
        Assert.Equal(Number, result?.DocumentNo);
        Assert.Equal(Uuid, result?.Uuid);
        Assert.Empty(reader.DocumentFlows);
    }

    [Theory]
    [InlineData("008368", 29, true)]
    [InlineData("008369", 29, false)]
    [InlineData("008368", 27, false)]
    public void PreparedUbl_MustMatchSnapshotStockAndQuantity(string stockCode, double quantity, bool matches)
    {
        var xml = EDespatchService.BuildDespatchLineElement(1, stockCode, "Test stock", "8690000000000", "ADET", quantity);
        var line = UyumsoftWcfClientHelper.DeserializeUbl<UyumsoftDespatch.DespatchLineType>(xml.ToString(),
            "DespatchLine", "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2");
        var snapshot = EDespatchMovementSnapshot.From(Row());
        if (matches) EDespatchService.EnsureUyumsoftLinesMatch([line], [snapshot]);
        else Assert.Throws<EDespatchMetadataConflictException>(() => EDespatchService.EnsureUyumsoftLinesMatch([line], [snapshot]));
    }

    [Fact]
    public void OutboxLine_CanMatchWhenUyumsoftOmitsSellerStockCode()
    {
        var xml = EDespatchService.BuildDespatchLineElement(1, "008368", "Test stock", "8690000000000", "ADET", 29);
        var line = UyumsoftWcfClientHelper.DeserializeUbl<UyumsoftDespatch.DespatchLineType>(xml.ToString(),
            "DespatchLine", "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2");
        line.Item!.SellersItemIdentification = null;

        EDespatchService.EnsureUyumsoftLinesMatch([line], [EDespatchMovementSnapshot.From(Row())]);
    }

    [Fact]
    public void UnknownConflict_RequiresReviewInsteadOfRetryingForever()
    {
        var submission = Submission();

        EDespatchService.ApplyMetadataProcessingFailure(
            submission,
            new EDespatchMetadataConflictException("Uyumsoft line count differs."),
            DateTime.UtcNow);

        Assert.Equal(EDespatchSubmissionStatus.NeedsReview, submission.Status);
        Assert.Equal("Uyumsoft line count differs.", submission.LastError);
        Assert.Equal(1, submission.AttemptCount);
    }

    [Fact]
    public void TrackedLineCountMismatch_RequiresReviewInsteadOfRetryingForever()
    {
        var submission = Submission();
        var exception = Assert.Throws<EDespatchMetadataConflictException>(() =>
            EDespatchService.EnsureTrackedSubmissionMatchesDocument(
                Number,
                Uuid,
                21,
                Number,
                Uuid,
                26));

        EDespatchService.ApplyMetadataProcessingFailure(submission, exception, DateTime.UtcNow);

        Assert.Equal(EDespatchSubmissionStatus.NeedsReview, submission.Status);
        Assert.Equal(1, submission.AttemptCount);
        Assert.True(EDespatchService.IsUyumsoftLineMismatch(submission.LastError));
    }

    [Theory]
    [InlineData("E-despatch line identities/count do not match Mikro.")]
    [InlineData("E-despatch line 2 differs from Mikro.")]
    [InlineData("Tracked Uyumsoft e-despatch does not match the complete Mikro document. Expected 26 lines, Uyumsoft returned 21.")]
    public void UyumsoftLineMismatch_IsExcludedFromLegacyCompanyReturnReopen(string error)
    {
        Assert.True(EDespatchService.IsUyumsoftLineMismatch(error));
    }

    [Fact]
    public void UnknownTransientFailure_RemainsRetryable()
    {
        var submission = Submission();
        var now = DateTime.UtcNow;

        EDespatchService.ApplyMetadataProcessingFailure(
            submission,
            new TimeoutException("Uyumsoft timeout."),
            now);

        Assert.Equal(EDespatchSubmissionStatus.Unknown, submission.Status);
        Assert.Equal(1, submission.AttemptCount);
        Assert.True(submission.NextAttemptAtUtc > now);
    }

    [Fact]
    public void RepeatedTrackedDocumentNotFound_PreservesIdentityAndRequiresElapsedVerificationWindow()
    {
        var submission = Submission();
        var now = DateTime.UtcNow;
        var notFoundMessage = "Verilen musteriye ait ilgili irsaliye bulunamadi, Irsaliye Id: test-id";
        for (var attempt = 0; attempt < 6; attempt++)
        {
            EDespatchService.ApplyMetadataProcessingFailure(submission,
                new EDespatchService.UyumsoftServiceRejectionException(notFoundMessage), now.AddMinutes(attempt * 2));
        }
        Assert.True(EDespatchService.HasSufficientNotFoundEvidence(submission, now.AddMinutes(10)));
        Assert.Equal(Key, submission.DocumentKey);
        Assert.Equal(Number, submission.DocumentNo);
        Assert.Equal(Uuid, submission.Uuid);
        Assert.Equal(EDespatchSubmissionStatus.Unknown, submission.Status);
    }

    [Fact]
    public void TrackedDocumentNotFound_AfterTransientErrors_DoesNotCountTransientFailuresAsMissing()
    {
        var submission = Submission();
        var now = DateTime.UtcNow;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            submission.ScheduleRetry("Uyumsoft gecici olarak kullanilamiyor.", now);
        }

        var exception = new EDespatchService.UyumsoftServiceRejectionException(
            "Verilen musteriye ait ilgili irsaliye bulunamadi, Irsaliye Id: test-id");

        Assert.False(EDespatchService.HasSufficientNotFoundEvidence(submission, now));
        EDespatchService.ApplyMetadataProcessingFailure(submission, exception, now);
        Assert.Equal(EDespatchSubmissionStatus.Unknown, submission.Status);
        Assert.Equal(6, submission.AttemptCount);

        EDespatchService.ApplyMetadataProcessingFailure(submission, exception, now.AddMinutes(2));
        Assert.False(EDespatchService.HasSufficientNotFoundEvidence(submission, now.AddMinutes(20)));
        Assert.Equal(2, EDespatchService.ReadRecoveryWork(submission).Recovery!.ConsecutiveNotFoundCount);
    }

    [Fact]
    public void TrackedDocumentNotFound_NeverOffersRetryForConfirmedSubmissions()
    {
        var notFoundMessage = "Verilen musteriye ait ilgili irsaliye bulunamadi, Irsaliye Id: test-id";
        var now = DateTime.UtcNow;

        var pending = Submission();
        for (var attempt = 0; attempt < 6; attempt++)
        {
            pending.ScheduleRetry(notFoundMessage, now);
        }
        pending.ConfirmSubmission(now);
        Assert.False(EDespatchService.HasSufficientNotFoundEvidence(pending, now.AddMinutes(20)));

        var completed = Submission();
        completed.Complete(now);
        Assert.False(EDespatchService.HasSufficientNotFoundEvidence(completed, now.AddMinutes(20)));
    }

    [Fact]
    public void FirstTrackedDocumentNotFound_RemainsRetryable()
    {
        var submission = Submission();
        var now = DateTime.UtcNow;
        var exception = new InvalidOperationException(
            "Verilen musteriye ait ilgili irsaliye bulunamadi, Irsaliye Id: test-id");

        Assert.False(EDespatchService.HasSufficientNotFoundEvidence(submission, now));
        EDespatchService.ApplyMetadataProcessingFailure(submission, exception, now);

        Assert.Equal(EDespatchSubmissionStatus.Unknown, submission.Status);
        Assert.Equal(1, submission.AttemptCount);
        Assert.True(submission.NextAttemptAtUtc > now);
    }

    [Fact]
    public async Task NeedsReviewWithNotFoundError_IsNotPresentedAsConfirmedPdf()
    {
        await using var db = new AuthDbContext(Options());
        var notFoundReview = Submission();
        notFoundReview.RequireReview("Verilen müşteriye ait ilgili irsaliye bulunamadı, İrsaliye Id: test-id");
        db.EDespatchSubmissions.Add(notFoundReview);
        await db.SaveChangesAsync();

        Assert.Null(await EDespatchService.FindConfirmedSubmissionAsync(db, Request, CancellationToken.None));

        await using var dbConflict = new AuthDbContext(Options());
        var conflictReview = Submission();
        conflictReview.RequireReview("Mikro document content differs from the submitted e-despatch.");
        dbConflict.EDespatchSubmissions.Add(conflictReview);
        var flow = new DocumentFlow(Guid.NewGuid(), Key, DocumentFlowType.InterWarehouseShipment,
            56, 132, "F56", 88015, DateTime.UtcNow);
        flow.Record(DocumentFlowStep.EDespatchSubmission, DocumentFlowStatus.Succeeded, "Sent", null, null,
            DateTime.UtcNow, externalDocumentNo: Number, externalUuid: Uuid);
        dbConflict.DocumentFlows.Add(flow);
        await dbConflict.SaveChangesAsync();

        var confirmed = await EDespatchService.FindConfirmedSubmissionAsync(dbConflict, Request, CancellationToken.None);
        Assert.Equal(Number, confirmed?.DocumentNo);
    }

    [Fact]
    public async Task PdfLookup_UsesLegacySuccessWhenMikroIsUnmarked()
    {
        await using var db = new AuthDbContext(Options());
        var flow = new DocumentFlow(Guid.NewGuid(), Key, DocumentFlowType.InterWarehouseShipment,
            56, 132, "F56", 88015, DateTime.UtcNow);
        flow.Record(DocumentFlowStep.EDespatchSubmission, DocumentFlowStatus.Succeeded, "Sent", null, null,
            DateTime.UtcNow, externalDocumentNo: Number, externalUuid: Uuid);
        db.DocumentFlows.Add(flow);
        await db.SaveChangesAsync();
        var result = await EDespatchService.FindConfirmedSubmissionAsync(db, Request, CancellationToken.None);
        Assert.Equal(Number, result?.DocumentNo);
    }

    [Fact]
    public async Task UnknownSubmission_IsNotPresentedAsSuccessfulPdf()
    {
        await using var db = new AuthDbContext(Options());
        db.EDespatchSubmissions.Add(Submission());
        await db.SaveChangesAsync();
        Assert.Null(await EDespatchService.FindConfirmedSubmissionAsync(db, Request, CancellationToken.None));
    }

    [Fact]
    public async Task PdfLookup_DoesNotCrossWarehouseBoundary()
    {
        await using var db = new AuthDbContext(Options());
        var submission = Submission();
        submission.ConfirmSubmission(DateTime.UtcNow);
        db.EDespatchSubmissions.Add(submission);
        await db.SaveChangesAsync();
        Assert.Null(await EDespatchService.FindConfirmedSubmissionAsync(db, Request with { WarehouseNo = 57 }, CancellationToken.None));
    }

    [Fact]
    public void Retry_PreservesUnknownStateAndNeverDropsWorkAfterFiveAttempts()
    {
        var submission = Submission();
        var now = DateTime.UtcNow;
        for (var i = 0; i < 12; i++) submission.ScheduleRetry("Connection lost", now);
        Assert.Equal(EDespatchSubmissionStatus.Unknown, submission.Status);
        Assert.Equal(12, submission.AttemptCount);
        Assert.InRange(submission.NextAttemptAtUtc, now.AddSeconds(1), now.AddMinutes(15));
        submission.ConfirmSubmission(now);
        submission.ScheduleRetry("Mikro unavailable", now);
        Assert.Equal(EDespatchSubmissionStatus.PendingMetadata, submission.Status);
    }

    [Fact]
    public void DurablePayload_PreservesDriverContactsAndSnapshot()
    {
        var issuedAtLocal = new DateTime(2026, 12, 2, 10, 45, 12, DateTimeKind.Local);
        var work = new EDespatchMetadataUpdateWorkItem(Request with { Deliverer = "Sender", Receiver = "Receiver" },
            Number, Uuid, [EDespatchMovementSnapshot.From(Row())], issuedAtLocal);
        var restored = JsonSerializer.Deserialize<EDespatchMetadataUpdateWorkItem>(JsonSerializer.Serialize(work))!;
        Assert.Equal(work.Request, restored.Request);
        Assert.Equal(work.Movements, restored.Movements);
        Assert.Equal(issuedAtLocal, restored.EDespatchIssuedAtLocal);
    }

    [Fact]
    public void DurablePayload_OlderJsonWithoutIssuedTimeRemainsCompatible()
    {
        var work = new EDespatchMetadataUpdateWorkItem(
            Request,
            Number,
            Uuid,
            [EDespatchMovementSnapshot.From(Row())]);
        var json = JsonSerializer.Serialize(work);
        using var document = JsonDocument.Parse(json);
        var legacyJson = JsonSerializer.Serialize(document.RootElement.EnumerateObject()
            .Where(x => x.Name != nameof(EDespatchMetadataUpdateWorkItem.EDespatchIssuedAtLocal))
            .ToDictionary(x => x.Name, x => x.Value));

        var restored = JsonSerializer.Deserialize<EDespatchMetadataUpdateWorkItem>(legacyJson)!;

        Assert.Null(restored.EDespatchIssuedAtLocal);
        Assert.Equal(work.Request, restored.Request);
    }

    [Fact]
    public void MissingIssuedTime_FallsBackToSubmissionUtcInLocalTime()
    {
        var createdAtUtc = new DateTime(2026, 12, 2, 8, 45, 12, DateTimeKind.Utc);

        var result = EDespatchService.ResolveIssuedAtLocal(null, createdAtUtc);

        Assert.Equal(createdAtUtc.ToLocalTime(), result);
    }

    [Fact]
    public async Task Worker_ProcessesOldPersistedWorkAndDrainsBeyondOneBatch()
    {
        var databaseName = Guid.NewGuid().ToString();
        var processed = new HashSet<Guid>();
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = new ServiceCollection();
        services.AddDbContext<AuthDbContext>(o => o.UseInMemoryDatabase(databaseName));
        services.AddScoped<IEDespatchMetadataUpdateProcessor>(sp => new CompletingProcessor(
            sp.GetRequiredService<AuthDbContext>(), processed, finished));
        await using var provider = services.BuildServiceProvider();
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            for (var i = 0; i < 27; i++)
            {
                var entry = new EDespatchSubmission($"doc-{i}", $"FRM2026{i:D9}", Guid.NewGuid().ToString(), "{}", DateTime.UtcNow.AddDays(-10));
                entry.ConfirmSubmission(DateTime.UtcNow.AddDays(-10));
                db.EDespatchSubmissions.Add(entry);
            }
            var completed = new EDespatchSubmission("completed", "FRM2026999999999", Guid.NewGuid().ToString(), "{}", DateTime.UtcNow);
            completed.Complete(DateTime.UtcNow);
            db.EDespatchSubmissions.Add(completed);
            await db.SaveChangesAsync();
        }
        using var worker = new EDespatchMetadataUpdateWorker(provider.GetRequiredService<IServiceScopeFactory>(),
            new FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.VeritabaniIzleme.WorkerRuntimeMonitor(
                new FurpaMerkezApi.Infrastructure.Services.SystemClock()),
            NullLogger<EDespatchMetadataUpdateWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);
        try { await finished.Task.WaitAsync(TimeSpan.FromSeconds(15)); }
        finally { await worker.StopAsync(CancellationToken.None); }
        Assert.Equal(27, processed.Count);
    }

    private sealed class CompletingProcessor(AuthDbContext db, HashSet<Guid> processed, TaskCompletionSource finished)
        : IEDespatchMetadataUpdateProcessor
    {
        public async Task ProcessPendingAsync(Guid id, CancellationToken cancellationToken)
        {
            var entry = await db.EDespatchSubmissions.SingleAsync(x => x.Id == id, cancellationToken);
            entry.Complete(DateTime.UtcNow);
            await db.SaveChangesAsync(cancellationToken);
            processed.Add(id);
            if (processed.Count == 27) finished.TrySetResult();
        }
        public Task ImportLegacyAsync(Guid id, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [Fact]
    public void UyumsoftRejectionClassification_DistinguishesDeadlockAndValidationFromAmbiguousOrDuplicateErrors()
    {
        var deadlock = new EDespatchService.UyumsoftServiceRejectionException(
            "10003: İrsaliye veritabanına kaydedilemedi. Hata: Transaction (Process ID 790) was deadlocked on lock resources with another process and has been chosen as the deadlock victim. Rerun the transaction.");
        var validationRejection = new EDespatchService.UyumsoftServiceRejectionException(
            "Alıcı VKN bilgisi geçersiz.");
        var duplicateRejection = new EDespatchService.UyumsoftServiceRejectionException(
            "Bu irsaliye numarası sistemde zaten kayıtlı.");
        var timeout = new TimeoutException("The HTTP request timed out after 00:02:00.");

        Assert.True(EDespatchService.IsTransientUyumsoftDeadlock(deadlock));
        Assert.True(EDespatchService.IsDefinitiveNonPersistenceRejection(deadlock));

        Assert.False(EDespatchService.IsTransientUyumsoftDeadlock(validationRejection));
        Assert.True(EDespatchService.IsDefinitiveNonPersistenceRejection(validationRejection));

        Assert.False(EDespatchService.IsDefinitiveNonPersistenceRejection(duplicateRejection));
        Assert.False(EDespatchService.IsDefinitiveNonPersistenceRejection(timeout));
        Assert.False(EDespatchService.IsTransientUyumsoftDeadlock(timeout));
    }

    [Fact]
    public void SupersededCheck_ReturnsTrueOnlyWhenCompletedSubmissionIsReplacedByDifferentUnmarkedMikroRows()
    {
        var originalRow = Row();
        var submission = new EDespatchSubmission(
            "CompanyReturn:126:F126:4718",
            "FRM2026600167388",
            Uuid,
            JsonSerializer.Serialize(new EDespatchMetadataUpdateWorkItem(
                new SendEDespatchRequest(EDespatchDocumentType.CompanyReturn, 126, "F126", 4718, "16ANN345", "Test", "11111111111"),
                "FRM2026600167388",
                Uuid,
                [EDespatchMovementSnapshot.From(originalRow)])),
            DateTime.UtcNow.AddDays(-2));

        var replacedRowGuid = Guid.NewGuid();
        var replacedUnmarked = new[]
        {
            new EDespatchService.CurrentMovementFingerprint(replacedRowGuid, string.Empty, string.Empty)
        };

        // Never supersede while submission is Unknown, PendingMetadata, or NeedsReview.
        Assert.False(EDespatchService.IsSubmissionSupersededByReplacedDocument(submission, replacedUnmarked));
        submission.ConfirmSubmission(DateTime.UtcNow.AddDays(-2));
        Assert.False(EDespatchService.IsSubmissionSupersededByReplacedDocument(submission, replacedUnmarked));
        submission.RequireReview("test");
        Assert.False(EDespatchService.IsSubmissionSupersededByReplacedDocument(submission, replacedUnmarked));

        // Once Completed, completely different unmarked GUIDs ARE detected as a replaced document.
        submission.Complete(DateTime.UtcNow.AddDays(-2));
        Assert.True(EDespatchService.IsSubmissionSupersededByReplacedDocument(submission, replacedUnmarked));

        // Same GUID (even if unmarked) is NEVER treated as superseded (double-send guard preserved).
        Assert.False(EDespatchService.IsSubmissionSupersededByReplacedDocument(
            submission,
            [new EDespatchService.CurrentMovementFingerprint(originalRow.sth_Guid, string.Empty, string.Empty)]));

        // Partial overlap (one original GUID + one new GUID) is NEVER treated as superseded.
        Assert.False(EDespatchService.IsSubmissionSupersededByReplacedDocument(
            submission,
            [
                new EDespatchService.CurrentMovementFingerprint(originalRow.sth_Guid, string.Empty, string.Empty),
                new EDespatchService.CurrentMovementFingerprint(replacedRowGuid, string.Empty, string.Empty)
            ]));

        // Different GUID that already carries an FRM document number or UUID is NEVER treated as superseded.
        Assert.False(EDespatchService.IsSubmissionSupersededByReplacedDocument(
            submission,
            [new EDespatchService.CurrentMovementFingerprint(replacedRowGuid, "FRM2026600199999", string.Empty)]));
        Assert.False(EDespatchService.IsSubmissionSupersededByReplacedDocument(
            submission,
            [new EDespatchService.CurrentMovementFingerprint(replacedRowGuid, string.Empty, Guid.NewGuid().ToString())]));

        // Empty Mikro rows (deleted, not yet replaced) or invalid payload are NEVER treated as superseded.
        Assert.False(EDespatchService.IsSubmissionSupersededByReplacedDocument(submission, []));
        var invalidPayloadSubmission = new EDespatchSubmission(Key, Number, Uuid, "{}", DateTime.UtcNow);
        invalidPayloadSubmission.Complete(DateTime.UtcNow);
        Assert.False(EDespatchService.IsSubmissionSupersededByReplacedDocument(invalidPayloadSubmission, replacedUnmarked));
    }

    [Fact]
    public void ArchiveReplacedKeys_UpdatesCompletedSubmissionAndFlowWithinMaxLength()
    {
        var submission = Submission();
        Assert.Throws<InvalidOperationException>(() => submission.ArchiveReplacedDocumentKey("key:ARCHIVED"));

        submission.Complete(DateTime.UtcNow);
        var archivedKey = EDespatchService.BuildArchivedDocumentKey(submission.DocumentKey, submission.Id);
        Assert.True(archivedKey.Length <= 180);
        Assert.Contains(":ARCHIVED:", archivedKey, StringComparison.Ordinal);

        submission.ArchiveReplacedDocumentKey(archivedKey);
        Assert.Equal(archivedKey, submission.DocumentKey);

        var flow = new DocumentFlow(
            Guid.NewGuid(),
            Key,
            DocumentFlowType.InterWarehouseShipment,
            56,
            132,
            "F56",
            88015,
            DateTime.UtcNow);
        flow.ArchiveReplacedFlowKey(archivedKey);
        Assert.Equal(archivedKey, flow.FlowKey);
    }

    private static EDespatchSubmission Submission() => new(Key, Number, Uuid,
        JsonSerializer.Serialize(new EDespatchMetadataUpdateWorkItem(Request, Number, Uuid, [EDespatchMovementSnapshot.From(Row())])), DateTime.UtcNow);
    private static DbContextOptions<AuthDbContext> Options() => new DbContextOptionsBuilder<AuthDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
    private static STOK_HAREKETLERI Row() => new()
    {
        sth_Guid = Guid.NewGuid(),
        sth_satirno = 0,
        sth_stok_kod = "008368",
        sth_miktar = 29,
        sth_birim_pntr = 1,
        sth_cikis_depo_no = 56,
        sth_nakliyedeposu = 132
    };
}
