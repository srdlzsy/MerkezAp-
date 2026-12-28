using FurpaMerkezApi.Application.Modules.Common.OfflineSync;
using System.Text.Json.Serialization;

namespace FurpaMerkezApi.Application.Modules.StokIslemleri.Virmanlar;

public sealed record CreateVirmanRequest(
    int WarehouseNo,
    DateTime? MovementDate,
    DateTime? DocumentDate,
    string? DocumentNo,
    string? Description,
    IReadOnlyCollection<CreateVirmanLineRequest> Lines,
    Guid? ClientRequestId = null,
    Guid? RequestedByUserId = null,
    bool ForceCreateNew = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CalculationContext = null) : IExplicitNewCreateRequest;

public sealed record CreateVirmanLineRequest(
    string StockCode,
    byte MovementType,
    double Quantity,
    int UnitPointer = 1,
    string? Description = null,
    string? PartyCode = null,
    int LotNo = 0,
    string? ProjectCode = null,
    double Amount = 0d,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MovementGroupCode1 = null);
