using System.Globalization;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;

namespace FurpaMerkezApi.Infrastructure.Services;

internal static class EDespatchNumberQuery
{
    internal static Task<string?> LatestAsync(
        MikroDbContext context, string prefix, int year, CancellationToken token)
    {
        var start = prefix + year.ToString(CultureInfo.InvariantCulture);
        var length = start.Length + 9;
        if (!context.Database.IsSqlServer() || year == 9999)
        {
            return context.STOK_HAREKETLERIs.AsNoTracking()
                .Where(row => row.sth_belge_no != null && row.sth_belge_no.StartsWith(start)
                    && row.sth_belge_no.Length == length)
                .OrderByDescending(row => row.sth_belge_no)
                .Select(row => row.sth_belge_no)
                .FirstOrDefaultAsync(token);
        }

        // Use the existing document-number index even when the LIKE pattern is a parameter.
        // The prefix is the fixed FRM series. Movement dates may differ from the numbering year.
        var end = prefix + (year + 1).ToString(CultureInfo.InvariantCulture);
        return context.Database.SqlQuery<string>($"""
            SELECT TOP (1) sth_belge_no AS [Value]
            FROM dbo.STOK_HAREKETLERI
            WHERE sth_belge_no >= {start} AND sth_belge_no < {end}
              AND sth_belge_no LIKE {start + "%"} AND LEN(sth_belge_no) = {length}
            ORDER BY sth_belge_no DESC
            """).SingleOrDefaultAsync(token);
    }
}
