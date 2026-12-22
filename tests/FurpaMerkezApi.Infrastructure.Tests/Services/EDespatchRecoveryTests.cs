using System.Text.Json;
using System.Xml.Linq;
using FurpaMerkezApi.Application.Abstractions.Services;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using FurpaMerkezApi.Infrastructure.Services;
using Xunit;
using UyumsoftDespatch = FurpaMerkezApi.Infrastructure.Services.ServiceReferences.Uyumsoft.Despatch;

namespace FurpaMerkezApi.Infrastructure.Tests.Services;

public sealed class EDespatchRecoveryTests
{
    private const string Number = "FRM2026600132160";
    private const string Uuid = "0d594419-f940-4f7f-acaf-36ee7735bc21";
    private const string Key = "InterWarehouseShipment:56:F56:88015";
    private static readonly DateTime Now = new(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);
    private static readonly EDespatchOptions Config = new(
        "https://example.test/despatch", "test-user", "not-a-secret", "supplier", "TEMELIRSALIYE",
        "SEVK", "TR", "Turkiye", 30);
    private static readonly SendEDespatchRequest Request = new(
        EDespatchDocumentType.InterWarehouseShipment, 56, "F56", 88015, "16ABC123", "Test", "11111111111");

    [Fact]
    public void SixFastNotFoundResponses_DoNotAuthorizeRetry()
    {
        var submission = Submission();
        for (var i = 0; i < 6; i++) Failure(submission, Missing(), Now.AddSeconds(i));
        Assert.False(EDespatchService.HasSufficientNotFoundEvidence(submission, Now.AddSeconds(6)));
    }

    [Fact]
    public void TransientFailure_ResetsConsecutiveCountAndObservationWindow()
    {
        var submission = Submission();
        for (var i = 0; i < 5; i++) Failure(submission, Missing(), Now.AddMinutes(i * 2));
        Failure(submission, new TimeoutException("Timeout"), Now.AddMinutes(10));
        Failure(submission, Missing(), Now.AddMinutes(12));
        var recovery = EDespatchService.ReadRecoveryWork(submission).Recovery!;
        Assert.Equal(1, recovery.ConsecutiveNotFoundCount);
        Assert.Equal(Now.AddMinutes(12), recovery.FirstNotFoundAtUtc);
        Assert.False(EDespatchService.HasSufficientNotFoundEvidence(submission, Now.AddHours(1)));
    }

    [Fact]
    public void LocalExceptionWithNotFoundText_IsNotUpstreamEvidence()
    {
        var submission = Submission();
        for (var i = 0; i < 10; i++) Failure(submission, new InvalidOperationException(Missing().Message), Now.AddMinutes(i * 2));
        Assert.False(EDespatchService.HasSufficientNotFoundEvidence(submission, Now.AddHours(1)));
    }

    [Fact]
    public void MissingProof_SurvivesSerializationAndRequiresSixConsecutiveResponses()
    {
        var submission = Submission();
        for (var i = 0; i < 5; i++) Failure(submission, Missing(), Now.AddMinutes(i * 2));
        Assert.False(EDespatchService.HasSufficientNotFoundEvidence(submission, Now.AddMinutes(10)));
        submission.UpdateRecoveryPayload(JsonSerializer.Serialize(EDespatchService.ReadRecoveryWork(submission)));
        Failure(submission, Missing(), Now.AddMinutes(10));
        Assert.True(EDespatchService.HasSufficientNotFoundEvidence(submission, Now.AddMinutes(10)));
    }

    [Fact]
    public void MetadataConflict_DoesNotAuthorizeRetryOrClaimUnconfirmedDocumentWasSent()
    {
        var submission = Submission();
        Failure(submission, new EDespatchMetadataConflictException("Line mismatch"), Now);
        Assert.Equal(1, submission.AttemptCount);
        Assert.False(EDespatchService.IsConfirmedSubmission(submission));
        Assert.False(EDespatchService.HasSufficientNotFoundEvidence(submission, Now.AddHours(1)));
        Assert.DoesNotContain("Uyumsoft'a gonderildi", EDespatchService.BuildSubmissionStatusMessage(submission, false)!);
    }

    [Fact]
    public void ConfirmedMetadataConflict_RemainsSentAndCannotAuthorizeRetry()
    {
        var submission = Submission();
        submission.ConfirmSubmission(Now);
        Failure(submission, new EDespatchMetadataConflictException("Line mismatch"), Now);
        Assert.True(EDespatchService.IsConfirmedSubmission(submission));
        Assert.False(EDespatchService.HasSufficientNotFoundEvidence(submission, Now.AddHours(1)));
        Assert.Contains("Uyumsoft'a gonderildi", EDespatchService.BuildSubmissionStatusMessage(submission, true)!);
    }

    [Fact]
    public void LegacyReviewWithoutProof_DoesNotClaimSuccessfulSubmission()
    {
        var submission = Submission();
        submission.RequireReview("Uyumsoft line count differs.");
        Assert.False(EDespatchService.IsConfirmedSubmission(submission));
        Assert.Contains("dogrulanamadi", EDespatchService.BuildSubmissionStatusMessage(submission, false)!);
    }

    [Fact]
    public void InvalidStoredWork_CanStillBeQuarantinedWithoutRetryingForever()
    {
        var submission = new EDespatchSubmission(Key, Number, Uuid, "invalid-json", Now);
        Failure(submission, new EDespatchMetadataConflictException("Invalid work"), Now);
        Assert.Equal(EDespatchSubmissionStatus.NeedsReview, submission.Status);
        Assert.False(EDespatchService.IsConfirmedSubmission(submission));
    }

    [Fact]
    public void OriginalSoapPayload_PreservesIdentityDateRecipientAndDriverWithoutCredentials()
    {
        var row = Row();
        var work = Work(row);
        var despatch = Despatch(row);
        var recovery = EDespatchRecoveryState.Create(Config, despatch);
        work = work with { Recovery = recovery };
        var submission = new EDespatchSubmission(Key, Number, Uuid, JsonSerializer.Serialize(work), Now);
        var restored = EDespatchService.RestoreRecoveryDespatch(submission, EDespatchService.ReadRecoveryWork(submission));
        Assert.Equal(Number, restored.DespatchAdvice.ID.Value);
        Assert.Equal(Uuid, restored.DespatchAdvice.UUID.Value);
        Assert.Equal(despatch.DespatchAdvice.IssueDate.Value, restored.DespatchAdvice.IssueDate.Value);
        Assert.Equal(despatch.LocalDocumentId, restored.LocalDocumentId);
        Assert.Equal("urn:mail:test", restored.TargetCustomer.Alias);
        Assert.Equal("1234567890", restored.TargetCustomer.VknTckn);
        Assert.DoesNotContain(Config.Password, submission.PayloadJson);
        Assert.Equal(work.Request.DriverTckn, EDespatchService.ReadRecoveryWork(submission).Request.DriverTckn);
    }

    [Fact]
    public void OriginalSoapPayload_RejectsChangedUuid()
    {
        var row = Row();
        var despatch = Despatch(row);
        despatch.DespatchAdvice.UUID.Value = Guid.NewGuid().ToString();
        var work = Work(row) with { Recovery = EDespatchRecoveryState.Create(Config, despatch) };
        Assert.Throws<EDespatchMetadataConflictException>(() => EDespatchService.RestoreRecoveryDespatch(Submission(), work));
    }

    [Fact]
    public void Recovery_BlocksMissingChangedOrMarkedMikroRows()
    {
        var row = Row();
        var work = Work(row);
        EDespatchService.EnsureRecoveryMovementsAreUnsent(work, [row]);
        Assert.Throws<EDespatchMetadataConflictException>(() => EDespatchService.EnsureRecoveryMovementsAreUnsent(work, []));
        row.sth_belge_no = Number;
        Assert.Throws<EDespatchMetadataConflictException>(() => EDespatchService.EnsureRecoveryMovementsAreUnsent(work, [row]));
        row.sth_belge_no = null;
        row.sth_aciklama = Uuid;
        Assert.Throws<EDespatchMetadataConflictException>(() => EDespatchService.EnsureRecoveryMovementsAreUnsent(work, [row]));
        row.sth_aciklama = null;
        row.sth_miktar = 30;
        Assert.Throws<EDespatchMetadataConflictException>(() => EDespatchService.EnsureRecoveryMovementsAreUnsent(work, [row]));
    }

    [Fact]
    public void AccountChange_CannotAuthorizeRecoveryAgainstDifferentProviderOrAccount()
    {
        var recovery = EDespatchRecoveryState.Create(Config, Despatch(Row()));
        Assert.True(recovery.MatchesAccount(Config));
        Assert.True(recovery.MatchesAccount(Config with { Password = "rotated-password" }));
        Assert.False(recovery.MatchesAccount(Config with { Username = "another-user" }));
        Assert.False(recovery.MatchesAccount(Config with { EndpointUrl = "https://another.test/despatch" }));
        Assert.False(new EDespatchRecoveryState().MatchesAccount(Config));
    }

    [Fact]
    public void ResumeVerification_PreservesReservationAndCannotStartFromConfirmedState()
    {
        var submission = Submission();
        submission.RequireReview("Retry allowed");
        submission.ResumeVerification(Now);
        Assert.Equal(EDespatchSubmissionStatus.Unknown, submission.Status);
        Assert.Equal(Key, submission.DocumentKey);
        Assert.Equal(Number, submission.DocumentNo);
        Assert.Equal(Uuid, submission.Uuid);
        Assert.Throws<InvalidOperationException>(() => submission.ResumeVerification(Now));
        submission.ConfirmSubmission(Now);
        Assert.Throws<InvalidOperationException>(() => submission.ResumeVerification(Now));
    }

    [Fact]
    public async Task RemoteUuidExists_NoNumberLookupOrResubmissionIsNeeded()
    {
        var numberLookups = 0;
        var present = await EDespatchService.VerifyOriginalSubmissionAsync(() => Task.CompletedTask,
            () => { numberLookups++; return Task.FromResult(false); });
        Assert.True(present);
        Assert.Equal(0, numberLookups);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemoteUuidMissing_RequiresSuccessfulDocumentNumberLookup(bool numberExists)
    {
        var numberLookups = 0;
        Task<bool> Verify() => EDespatchService.VerifyOriginalSubmissionAsync(() => Task.FromException(Missing()),
            () => { numberLookups++; return Task.FromResult(numberExists); });
        if (numberExists) await Assert.ThrowsAsync<EDespatchMetadataConflictException>(Verify);
        else Assert.False(await Verify());
        Assert.Equal(1, numberLookups);
    }

    [Fact]
    public async Task LookupTimeout_DoesNotBecomeEvidenceOfAbsence()
    {
        var numberLookups = 0;
        await Assert.ThrowsAsync<TimeoutException>(() => EDespatchService.VerifyOriginalSubmissionAsync(
            () => Task.FromException(new TimeoutException()),
            () => { numberLookups++; return Task.FromResult(false); }));
        Assert.Equal(0, numberLookups);
        await Assert.ThrowsAsync<TimeoutException>(() => EDespatchService.VerifyOriginalSubmissionAsync(
            () => Task.FromException(Missing()), () => Task.FromException<bool>(new TimeoutException())));
    }

    [Fact]
    public void MissingOrInconsistentOutboxPage_IsNotEvidenceOfAbsence()
    {
        var response = new UyumsoftDespatch.OutboxDespatchListResponse { IsSucceded = true };
        Assert.Throws<InvalidOperationException>(() => EDespatchService.ReadRecoveryDocumentNumberResult(response, Number));
        response.Value = new UyumsoftDespatch.PagedResponseOfOutboxDespatchListItem { TotalCount = 1, Items = [] };
        Assert.Throws<InvalidOperationException>(() => EDespatchService.ReadRecoveryDocumentNumberResult(response, Number));
        response.Value = new UyumsoftDespatch.PagedResponseOfOutboxDespatchListItem
        {
            Items = [new UyumsoftDespatch.OutboxDespatchListItem { DespatchNumber = "another-number" }]
        };
        Assert.Throws<InvalidOperationException>(() => EDespatchService.ReadRecoveryDocumentNumberResult(response, Number));
    }

    [Fact]
    public void SuccessfulOutboxPage_RequiresExactNumberOrExplicitEmptyResult()
    {
        var response = new UyumsoftDespatch.OutboxDespatchListResponse
        {
            IsSucceded = true,
            Value = new UyumsoftDespatch.PagedResponseOfOutboxDespatchListItem { TotalCount = 0, Items = [] }
        };
        Assert.False(EDespatchService.ReadRecoveryDocumentNumberResult(response, Number));
        response.Value.Items = [new UyumsoftDespatch.OutboxDespatchListItem { DespatchNumber = Number }];
        Assert.True(EDespatchService.ReadRecoveryDocumentNumberResult(response, Number));
        response.IsSucceded = false;
        Assert.Throws<EDespatchService.UyumsoftServiceRejectionException>(() => EDespatchService.ReadRecoveryDocumentNumberResult(response, Number));
    }

    [Fact]
    public void IncompleteWork_IsRejectedAndAnUnverifiedReviewCannotBecomeSuccessful()
    {
        var submission = new EDespatchSubmission(Key, Number, Uuid, "{}", Now);
        Assert.Throws<EDespatchMetadataConflictException>(() => EDespatchService.ReadRecoveryWork(submission));
        submission.RequireReview("Invalid stored work");
        Assert.False(EDespatchService.IsConfirmedSubmission(submission));
    }

    [Fact]
    public void ConfirmedFlow_RequiresSameCompleteIdentityAndBlocksConflictingOrPartialMetadata()
    {
        var submission = Submission();
        Assert.False(EDespatchService.ConfirmedFlowMatchesRecovery(submission, null, null));
        Assert.True(EDespatchService.ConfirmedFlowMatchesRecovery(submission, Number, Uuid.ToUpperInvariant()));
        Assert.Throws<EDespatchMetadataConflictException>(() => EDespatchService.ConfirmedFlowMatchesRecovery(submission, Number, null));
        Assert.Throws<EDespatchMetadataConflictException>(() => EDespatchService.ConfirmedFlowMatchesRecovery(submission, null, Uuid));
        Assert.Throws<EDespatchMetadataConflictException>(() => EDespatchService.ConfirmedFlowMatchesRecovery(submission, "another-number", Uuid));
        Assert.Throws<EDespatchMetadataConflictException>(() => EDespatchService.ConfirmedFlowMatchesRecovery(submission, Number, Guid.NewGuid().ToString()));
    }

    private static void Failure(EDespatchSubmission submission, Exception exception, DateTime now) =>
        EDespatchService.ApplyMetadataProcessingFailure(submission, exception, now);
    private static Exception Missing() => new EDespatchService.UyumsoftServiceRejectionException("Ilgili irsaliye bulunamadi.");
    private static EDespatchSubmission Submission() => new(Key, Number, Uuid, JsonSerializer.Serialize(Work(Row())), Now);
    private static EDespatchMetadataUpdateWorkItem Work(STOK_HAREKETLERI row) =>
        new(Request, Number, Uuid, [EDespatchMovementSnapshot.From(row)], Now);
    private static STOK_HAREKETLERI Row() => new()
    {
        sth_Guid = Guid.NewGuid(), sth_satirno = 0, sth_stok_kod = "008368", sth_miktar = 29,
        sth_birim_pntr = 1, sth_cikis_depo_no = 56, sth_nakliyedeposu = 132
    };
    private static UyumsoftDespatch.DespatchInfo Despatch(STOK_HAREKETLERI row)
    {
        XNamespace basic = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";
        XNamespace despatchNs = "urn:oasis:names:specification:ubl:schema:xsd:DespatchAdvice-2";
        var xml = new XElement(despatchNs + "DespatchAdvice", new XElement(basic + "ID", Number),
            new XElement(basic + "UUID", Uuid), new XElement(basic + "IssueDate", "2026-12-22"),
            EDespatchService.BuildDespatchLineElement(1, row.sth_stok_kod!, "Product", "8690000000000", "ADET", 29));
        return new UyumsoftDespatch.DespatchInfo
        {
            DespatchAdvice = UyumsoftWcfClientHelper.DeserializeUbl<UyumsoftDespatch.DespatchAdviceType>(xml.ToString(), "DespatchAdvice", despatchNs.NamespaceName),
            LocalDocumentId = "F56/88015",
            TargetCustomer = new UyumsoftDespatch.CustomerInfo { Alias = "urn:mail:test", VknTckn = "1234567890" }
        };
    }
}
