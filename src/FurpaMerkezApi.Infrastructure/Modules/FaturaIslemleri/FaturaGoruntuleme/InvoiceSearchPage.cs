using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FurpaMerkezApi.Infrastructure.Modules.FaturaIslemleri.FaturaGoruntuleme;

// Run the expensive search once, using EF's bound parameters. Only the page keys cross the wire.
// Row one carries the totals even when the requested page is past the end.
internal sealed record InvoiceSearchPage(List<Guid> Ids, int Count, DateTime? First, DateTime? Last)
{
    internal static Task<InvoiceSearchPage> LoadAsync(
        AuthDbContext db, IQueryable<UyumsoftInboxInvoice> filtered, int number, int size, CancellationToken token)
        => db.Database.CreateExecutionStrategy().ExecuteAsync(async ct =>
        {
            var offset = (long)(number - 1) * size;
            await using var command = filtered.Select(x => new
            {
                SearchKey = x.Id,
                EffectiveDate = x.InvoiceDate ?? x.CreateDate,
                CreatedAt = x.CreateDate,
                DocumentKey = x.DocumentId
            }).CreateDbCommand();
            command.CommandText = $"""
                WITH Matching AS (
                    {command.CommandText}
                ), Ranked AS (
                    SELECT SearchKey, COUNT(*) OVER () AS TotalRows,
                        MIN(EffectiveDate) OVER () AS FirstDate, MAX(EffectiveDate) OVER () AS LastDate,
                        ROW_NUMBER() OVER (ORDER BY EffectiveDate DESC, CreatedAt DESC, DocumentKey DESC, SearchKey DESC) AS RowNo
                    FROM Matching
                )
                SELECT SearchKey, TotalRows, FirstDate, LastDate, RowNo FROM Ranked
                WHERE RowNo = 1 OR RowNo BETWEEN @pageStart AND @pageEnd
                """;
            foreach (var (name, value) in new[] { ("@pageStart", offset + 1), ("@pageEnd", offset + size) })
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = name;
                parameter.Value = value;
                command.Parameters.Add(parameter);
            }

            await db.Database.OpenConnectionAsync(ct);
            try
            {
                await using var reader = await command.ExecuteReaderAsync(ct);
                var ids = new List<Guid>();
                int count = 0;
                DateTime? first = null, last = null;
                while (await reader.ReadAsync(ct))
                {
                    if (count == 0)
                    {
                        count = reader.GetInt32(1);
                        first = reader.IsDBNull(2) ? null : reader.GetDateTime(2);
                        last = reader.IsDBNull(3) ? null : reader.GetDateTime(3);
                    }
                    if (reader.GetInt64(4) > offset)
                        ids.Add(reader.GetGuid(0));
                }
                return new InvoiceSearchPage(ids, count, first, last);
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }
        }, token);
}
