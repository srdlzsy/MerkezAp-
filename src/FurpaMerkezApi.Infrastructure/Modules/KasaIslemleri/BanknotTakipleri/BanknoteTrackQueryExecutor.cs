using System.Data;
using System.Data.Common;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.BanknotTakipleri;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;

namespace FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.BanknotTakipleri;

public sealed class BanknoteTrackQueryExecutor(MikroDbContext mikroDbContext)
{
    public async Task<IReadOnlyCollection<BanknoteTrackDto>> ListAsync(
        BanknoteTrackListRequest request,
        CancellationToken cancellationToken)
    {
        Validate(request);
        var (date, nextDate) = NormalizeDateRange(request.DateToGet, request.EndDate);
        var search = string.IsNullOrWhiteSpace(request.Search) ? null : request.Search.Trim();
        var searchPattern = search is null ? null : $"%{search}%";

        const string sql = """
            SELECT
                t.Id AS BanknoteTrackId,
                t.WarehouseNo,
                COALESCE(w.dep_adi, '') AS WarehouseName,
                t.BanknoteTrackDate,
                t.TotalAmount,
                t.DeliveryTotalAmount,
                t.Deliverer,
                t.Receiver,
                t.CreateDate
            FROM BanknoteTracks t
            LEFT JOIN DEPOLAR w ON t.WarehouseNo = w.dep_no
            WHERE t.BanknoteTrackDate >= @date
              AND t.BanknoteTrackDate < @nextDate
              AND (@warehouseNo IS NULL OR t.WarehouseNo = @warehouseNo)
              AND (
                  @searchPattern IS NULL
                  OR CONVERT(nvarchar(36), t.Id) LIKE @searchPattern
                  OR CONVERT(nvarchar(20), t.WarehouseNo) LIKE @searchPattern
                  OR COALESCE(w.dep_adi, '') LIKE @searchPattern
                  OR COALESCE(t.Deliverer, '') LIKE @searchPattern
                  OR COALESCE(t.Receiver, '') LIKE @searchPattern
              )
            ORDER BY
                t.BanknoteTrackDate,
                t.WarehouseNo,
                t.CreateDate;
            """;

        return await ExecuteReaderAsync(
            sql,
            command =>
            {
                AddParameter(command, "@date", date);
                AddParameter(command, "@nextDate", nextDate);
                AddParameter(command, "@warehouseNo", request.WarehouseNo);
                AddParameter(command, "@searchPattern", searchPattern);
            },
            Map,
            cancellationToken);
    }

    public async Task<BanknoteTrackDto?> GetAsync(
        BanknoteTrackDetailRequest request,
        CancellationToken cancellationToken)
    {
        Validate(request);

        const string sql = """
            SELECT
                t.Id AS BanknoteTrackId,
                t.WarehouseNo,
                COALESCE(w.dep_adi, '') AS WarehouseName,
                t.BanknoteTrackDate,
                t.TotalAmount,
                t.DeliveryTotalAmount,
                t.Deliverer,
                t.Receiver,
                t.CreateDate
            FROM BanknoteTracks t
            LEFT JOIN DEPOLAR w ON t.WarehouseNo = w.dep_no
            WHERE t.Id = @banknoteTrackId
              AND (@warehouseNo = 1 OR t.WarehouseNo = @warehouseNo);
            """;

        var items = await ExecuteReaderAsync(
            sql,
            command =>
            {
                AddParameter(command, "@banknoteTrackId", request.BanknoteTrackId);
                AddParameter(command, "@warehouseNo", request.WarehouseNo);
            },
            Map,
            cancellationToken);

        return items.FirstOrDefault();
    }

    public async Task<BanknoteTrackDailySummaryTotalDto> GetDailySummaryTotalAsync(
        BanknoteTrackDailySummaryTotalRequest request,
        CancellationToken cancellationToken)
    {
        Validate(request);
        var (date, nextDate) = NormalizeDateRange(request.DateToGet);

        const string sql = """
            SELECT
                COALESCE(SUM(bm.Total), 0) AS TotalAmount
            FROM BanknoteMovements bm
            WHERE bm.BranchNo = @warehouseNo
              AND EXISTS (
                  SELECT 1
                  FROM Summaries s
                  WHERE s.BranchNo = bm.BranchNo
                    AND s.DocumentSerie = bm.DocumentSerie
                    AND s.DocumentOrderNo = bm.DocumentOrderNo
                    AND s.SummaryDate >= @date
                    AND s.SummaryDate < @nextDate
              );
            """;

        var totals = await ExecuteReaderAsync(
            sql,
            command =>
            {
                AddParameter(command, "@date", date);
                AddParameter(command, "@nextDate", nextDate);
                AddParameter(command, "@warehouseNo", request.WarehouseNo);
            },
            reader => Round(ReadDouble(reader, "TotalAmount")),
            cancellationToken);

        return new BanknoteTrackDailySummaryTotalDto(
            date,
            request.WarehouseNo,
            totals.FirstOrDefault());
    }

    private static BanknoteTrackDto Map(DbDataReader reader)
    {
        var totalAmount = Round(ReadDouble(reader, "TotalAmount"));
        var deliveryTotalAmount = Round(ReadDouble(reader, "DeliveryTotalAmount"));

        return new BanknoteTrackDto(
            ReadGuid(reader, "BanknoteTrackId"),
            ReadInt(reader, "WarehouseNo"),
            ReadString(reader, "WarehouseName"),
            ReadDateTime(reader, "BanknoteTrackDate"),
            totalAmount,
            deliveryTotalAmount,
            Round(deliveryTotalAmount - totalAmount),
            ReadString(reader, "Deliverer"),
            ReadString(reader, "Receiver"),
            ReadDateTime(reader, "CreateDate"));
    }

    private async Task<IReadOnlyCollection<T>> ExecuteReaderAsync<T>(
        string sql,
        Action<DbCommand> configureCommand,
        Func<DbDataReader, T> map,
        CancellationToken cancellationToken)
    {
        var items = new List<T>();
        var connection = mikroDbContext.Database.GetDbConnection();
        var closeConnection = connection.State == ConnectionState.Closed;

        if (closeConnection)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandType = CommandType.Text;
            command.CommandTimeout = 300;
            configureCommand(command);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);

            while (await reader.ReadAsync(cancellationToken))
            {
                items.Add(map(reader));
            }
        }
        finally
        {
            if (closeConnection)
            {
                await connection.CloseAsync();
            }
        }

        return items;
    }

    private const int MaxDateRangeDays = 366;

    internal static (DateTime Date, DateTime NextDate) NormalizeDateRange(DateTime dateToGet, DateTime? endDate = null)
    {
        var startDate = dateToGet.Date;
        var resolvedEndDate = (endDate ?? dateToGet).Date;

        if (resolvedEndDate < startDate)
        {
            throw new ArgumentException("End date cannot be earlier than start date.", nameof(endDate));
        }

        var inclusiveDayCount = (resolvedEndDate - startDate).Days + 1;
        if (inclusiveDayCount > MaxDateRangeDays)
        {
            throw new ArgumentException($"Date range cannot exceed {MaxDateRangeDays} days.", nameof(endDate));
        }

        return (startDate, resolvedEndDate.AddDays(1));
    }

    internal static void Validate(BanknoteTrackListRequest request)
    {
        if (request.DateToGet == default)
        {
            throw new ArgumentException("Banknote track date is required.", nameof(request.DateToGet));
        }

        if (request.EndDate.HasValue && request.EndDate.Value == default)
        {
            throw new ArgumentException("Banknote track end date is invalid.", nameof(request.EndDate));
        }

        NormalizeDateRange(request.DateToGet, request.EndDate);

        if (request.WarehouseNo is <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }
    }

    private static void Validate(BanknoteTrackDetailRequest request)
    {
        if (request.BanknoteTrackId == Guid.Empty)
        {
            throw new ArgumentException("Banknote track id is required.", nameof(request.BanknoteTrackId));
        }

        if (request.WarehouseNo <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }
    }

    private static void Validate(BanknoteTrackDailySummaryTotalRequest request)
    {
        if (request.DateToGet == default)
        {
            throw new ArgumentException("Banknote summary date is required.", nameof(request.DateToGet));
        }

        if (request.WarehouseNo <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }
    }

    private static void AddParameter(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    private static int ReadInt(DbDataReader reader, string name) =>
        reader[name] is DBNull ? 0 : Convert.ToInt32(reader[name]);

    private static Guid ReadGuid(DbDataReader reader, string name) =>
        reader[name] is DBNull ? Guid.Empty : (Guid)reader[name];

    private static double ReadDouble(DbDataReader reader, string name) =>
        reader[name] is DBNull ? 0d : Convert.ToDouble(reader[name]);

    private static DateTime ReadDateTime(DbDataReader reader, string name) =>
        reader[name] is DBNull ? DateTime.MinValue : Convert.ToDateTime(reader[name]);

    private static string ReadString(DbDataReader reader, string name) =>
        reader[name] is DBNull ? string.Empty : Convert.ToString(reader[name]) ?? string.Empty;

    private static double Round(double value) =>
        Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
