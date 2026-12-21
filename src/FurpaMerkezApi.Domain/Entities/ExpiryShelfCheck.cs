namespace FurpaMerkezApi.Domain.Entities;

public sealed class ExpiryShelfCheck
{
    private readonly List<ExpiryShelfBatch> batches = [];
    private readonly List<ExpiryShelfAction> actions = [];

    private ExpiryShelfCheck()
    {
        ClientRequestId = string.Empty;
        StockCode = string.Empty;
        StockName = string.Empty;
        UnitName = string.Empty;
        CheckedByName = string.Empty;
    }

    public Guid Id { get; private set; }
    public string ClientRequestId { get; private set; }
    public int WarehouseNo { get; private set; }
    public string StockCode { get; private set; }
    public string StockName { get; private set; }
    public string UnitName { get; private set; }
    public bool RequiresIntegerQuantity { get; private set; }
    public string? Barcode { get; private set; }
    public string? Note { get; private set; }
    public Guid CheckedByUserId { get; private set; }
    public string CheckedByName { get; private set; }
    public DateTime CheckedAtUtc { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public IReadOnlyCollection<ExpiryShelfBatch> Batches => batches;
    public IReadOnlyCollection<ExpiryShelfAction> Actions => actions;

    public ExpiryShelfCheck(
        Guid id,
        string clientRequestId,
        int warehouseNo,
        string stockCode,
        string stockName,
        string unitName,
        bool requiresIntegerQuantity,
        string? barcode,
        string? note,
        Guid checkedByUserId,
        string checkedByName,
        DateTime checkedAtUtc,
        DateTime createdAtUtc)
    {
        if (id == Guid.Empty) throw new ArgumentException("Kontrol kimligi bos olamaz.", nameof(id));
        if (checkedByUserId == Guid.Empty) throw new ArgumentException("Kullanici kimligi bos olamaz.", nameof(checkedByUserId));
        if (warehouseNo <= 0) throw new ArgumentOutOfRangeException(nameof(warehouseNo), "Depo numarasi sifirdan buyuk olmalidir.");

        Id = id;
        ClientRequestId = NormalizeRequired(clientRequestId, nameof(clientRequestId), 100);
        WarehouseNo = warehouseNo;
        StockCode = NormalizeRequired(stockCode, nameof(stockCode), 50);
        StockName = NormalizeRequired(stockName, nameof(stockName), 200);
        UnitName = NormalizeRequired(unitName, nameof(unitName), 20).ToUpperInvariant();
        RequiresIntegerQuantity = requiresIntegerQuantity;
        Barcode = NormalizeOptional(barcode, 50);
        Note = NormalizeOptional(note, 500);
        CheckedByUserId = checkedByUserId;
        CheckedByName = NormalizeRequired(checkedByName, nameof(checkedByName), 160);
        CheckedAtUtc = NormalizeUtc(checkedAtUtc);
        CreatedAtUtc = NormalizeUtc(createdAtUtc);
    }

    public ExpiryShelfBatch AddBatch(Guid id, DateOnly expiryDate, decimal quantity)
    {
        if (expiryDate == default) throw new ArgumentException("Son kullanma tarihi zorunludur.", nameof(expiryDate));
        if (quantity <= 0) throw new ArgumentOutOfRangeException(nameof(quantity), "Raf miktari sifirdan buyuk olmalidir.");
        if (RequiresIntegerQuantity && decimal.Truncate(quantity) != quantity)
        {
            throw new ArgumentException($"{UnitName} birimli urunlerde kusuratli miktar girilemez.", nameof(quantity));
        }

        var batch = new ExpiryShelfBatch(id, Id, expiryDate, quantity);
        batches.Add(batch);
        return batch;
    }

    public ExpiryShelfAction AddAction(
        Guid id,
        Guid? batchId,
        ExpiryShelfActionType type,
        decimal? quantity,
        string? note,
        Guid performedByUserId,
        string performedByName,
        DateTime performedAtUtc)
    {
        if (!Enum.IsDefined(type))
        {
            throw new ArgumentOutOfRangeException(nameof(type), "Gecersiz SKT aksiyon turu.");
        }

        if (batchId.HasValue && batches.All(item => item.Id != batchId.Value))
        {
            throw new ArgumentException("Aksiyon icin secilen SKT satiri bu kontrole ait degil.", nameof(batchId));
        }

        if (type is ExpiryShelfActionType.TrackingClosed or ExpiryShelfActionType.RecordCancelled)
        {
            if (!batchId.HasValue) throw new ArgumentException("Kapatilacak SKT satiri secilmelidir.", nameof(batchId));
            if (quantity.HasValue) throw new ArgumentException("Takibi kapatma veya kayit iptalinde miktar girilmez.", nameof(quantity));
            if (string.IsNullOrWhiteSpace(note) || note.Trim().Length < 5)
                throw new ArgumentException("Kapatma veya iptal nedeni en az 5 karakter olmalidir.", nameof(note));
        }

        if (quantity is <= 0) throw new ArgumentOutOfRangeException(nameof(quantity), "Aksiyon miktari sifirdan buyuk olmalidir.");
        if (quantity.HasValue && RequiresIntegerQuantity && decimal.Truncate(quantity.Value) != quantity.Value)
        {
            throw new ArgumentException($"{UnitName} birimli urunlerde kusuratli aksiyon miktari girilemez.", nameof(quantity));
        }

        if (batchId.HasValue && quantity.HasValue)
        {
            var batch = batches.Single(item => item.Id == batchId.Value);
            if (quantity.Value > batch.Quantity)
            {
                throw new ArgumentException("Aksiyon miktari gozlenen raf miktarini asamaz.", nameof(quantity));
            }
        }

        var action = new ExpiryShelfAction(
            id,
            Id,
            batchId,
            type,
            quantity,
            note,
            performedByUserId,
            performedByName,
            performedAtUtc);
        actions.Add(action);
        return action;
    }

    private static DateTime NormalizeUtc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime();

    private static string NormalizeRequired(string value, string parameterName, int maxLength) =>
        NormalizeOptional(value, maxLength)
        ?? throw new ArgumentException($"{parameterName} zorunludur.", parameterName);

    private static string? NormalizeOptional(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var normalized = value.Trim();
        return normalized.Length <= maxLength ? normalized : normalized[..maxLength];
    }
}

public sealed class ExpiryShelfBatch
{
    private ExpiryShelfBatch() { }

    internal ExpiryShelfBatch(Guid id, Guid checkId, DateOnly expiryDate, decimal quantity)
    {
        if (id == Guid.Empty) throw new ArgumentException("SKT satir kimligi bos olamaz.", nameof(id));
        Id = id;
        ExpiryShelfCheckId = checkId;
        ExpiryDate = expiryDate;
        Quantity = decimal.Round(quantity, 3, MidpointRounding.AwayFromZero);
    }

    public Guid Id { get; private set; }
    public Guid ExpiryShelfCheckId { get; private set; }
    public DateOnly ExpiryDate { get; private set; }
    public decimal Quantity { get; private set; }
}

public sealed class ExpiryShelfAction
{
    private ExpiryShelfAction()
    {
        PerformedByName = string.Empty;
    }

    internal ExpiryShelfAction(
        Guid id,
        Guid checkId,
        Guid? batchId,
        ExpiryShelfActionType type,
        decimal? quantity,
        string? note,
        Guid performedByUserId,
        string performedByName,
        DateTime performedAtUtc)
    {
        if (id == Guid.Empty) throw new ArgumentException("Aksiyon kimligi bos olamaz.", nameof(id));
        if (performedByUserId == Guid.Empty) throw new ArgumentException("Kullanici kimligi bos olamaz.", nameof(performedByUserId));
        Id = id;
        ExpiryShelfCheckId = checkId;
        ExpiryShelfBatchId = batchId;
        Type = type;
        Quantity = quantity.HasValue ? decimal.Round(quantity.Value, 3, MidpointRounding.AwayFromZero) : null;
        Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim()[..Math.Min(note.Trim().Length, 500)];
        PerformedByUserId = performedByUserId;
        PerformedByName = string.IsNullOrWhiteSpace(performedByName) ? "Bilinmeyen kullanici" : performedByName.Trim()[..Math.Min(performedByName.Trim().Length, 160)];
        PerformedAtUtc = performedAtUtc.Kind == DateTimeKind.Utc ? performedAtUtc : performedAtUtc.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public Guid ExpiryShelfCheckId { get; private set; }
    public Guid? ExpiryShelfBatchId { get; private set; }
    public ExpiryShelfActionType Type { get; private set; }
    public decimal? Quantity { get; private set; }
    public string? Note { get; private set; }
    public Guid PerformedByUserId { get; private set; }
    public string PerformedByName { get; private set; }
    public DateTime PerformedAtUtc { get; private set; }
}

public enum ExpiryShelfActionType
{
    CheckedNoIssue = 1,
    BroughtForward = 2,
    Discounted = 3,
    SupplierReturn = 4,
    RemovedFromShelf = 5,
    Disposed = 6,
    TrackingClosed = 7,
    RecordCancelled = 8
}
