using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.Common.OfflineSync;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.OfflineSync;

public sealed class SafeWriteClientContractTests
{
    [Theory]
    [InlineData(OperationConflictErrorCodes.MikroDocumentIdentityConflict, "NotStarted", "EditAndRetry")]
    [InlineData(OperationConflictErrorCodes.SafeWriteValidationRejected, "NotStarted", "EditAndRetry")]
    [InlineData(OperationConflictErrorCodes.MikroPosDocumentSequenceConflict, "SequenceMismatch", "NeedsReview")]
    [InlineData(OperationConflictErrorCodes.MikroOfficialDocumentAlreadyReceived, "ExistingDocument", "RefreshList")]
    [InlineData(OperationConflictErrorCodes.SafeWriteUnwrittenExpired, "Cancelled", "ClearCancelled")]
    public void Resolve_MapsCorrectableDocumentConflictsWithoutRetry(
        string errorCode,
        string expectedRecoveryState,
        string expectedAction)
    {
        var result = SafeWriteClientContract.Resolve("Failed", errorCode, retryable: false);

        Assert.Equal(expectedRecoveryState, result.RecoveryState);
        Assert.Equal(expectedAction, result.RecommendedAction);
    }
}
