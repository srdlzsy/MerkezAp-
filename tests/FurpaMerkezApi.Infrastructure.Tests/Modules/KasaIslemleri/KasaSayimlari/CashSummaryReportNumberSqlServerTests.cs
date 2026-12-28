using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaSayimlari;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaSayimlari.Files;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KasaSayimlari.Commands;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KasaSayimlari.Queries;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa.Models;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.KasaIslemleri.KasaSayimlari;

public sealed class CashSummaryReportNumberSqlServerTests
{
    [SqlServerFact]
    public async Task ReportReferences_SurviveCreateAndEdits_WithoutChangingLegacyCashOrAccountingLink()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var mikro = new MikroWriteDbContext(new DbContextOptionsBuilder<MikroWriteDbContext>()
            .UseSqlServer(database.ConnectionString).Options);
        await mikro.Database.EnsureCreatedAsync();
        await using var furpa = new FurpaDbContext(new DbContextOptionsBuilder<FurpaDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        furpa.CashRegisterDetails.AddRange(
            new CashRegisterDetailEntity { Id = 1, CashNo = 1, CashRegisterNo = "PAV210011185" },
            new CashRegisterDetailEntity { Id = 2, CashNo = 2, CashRegisterNo = "UB0016027537" });
        await furpa.SaveChangesAsync();
        var zReader = new UnexpectedLegacyZReader();
        var service = new CashSummaryCommandsUseCase(mikro, furpa,
            Options.Create(new MikroWriteOptions(database.ConnectionString, "Test", "0032")), zReader);
        var date = new DateTime(2026, 12, 24);
        var request = new CreateCashSummaryRequest(116, 1, "PAV210011185", 0, 1001, 1002, 0, 100, date,
            [], [], [new("Nakit", 500, "", "", 1, 100)], [], "X4XYT0Q9X004");

        var first = await service.CreateAsync(request, CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(request, CancellationToken.None));
        var second = await service.CreateAsync(request with { ReportNo = "X4XYT0Q9X005" }, CancellationToken.None);
        Assert.NotEqual(first.DocumentOrderNo, second.DocumentOrderNo);

        var queries = new CashSummaryQueriesUseCase(mikro, furpa);
        var document = new CashSummaryDocumentRequest(116, first.DocumentSerie, first.DocumentOrderNo);
        Assert.Empty(await queries.GetDetailsAsync(document, CancellationToken.None));
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            queries.GetDetailsAsync(document with { WarehouseNo = 117 }, CancellationToken.None));

        await service.UpdateDetailsAsync(new UpdateCashSummaryDetailsRequest(116, first.DocumentSerie,
            first.DocumentOrderNo, [new("Nakit", 500, "", 1, 125, "", "")]), CancellationToken.None);
        var rows = await mikro.Summaries.AsNoTracking().Where(s => s.DocumentOrderNo == first.DocumentOrderNo).ToArrayAsync();
        Assert.All(rows, row => { Assert.Equal(0, row.ZReportNo); Assert.Equal(request.ReportNo, row.ReportNo); });

        // Older callers omit reportNo: editing totals must not erase the stored reference.
        var edited = await service.UpdateHeaderAsync(new UpdateCashSummaryHeaderRequest(116, first.DocumentSerie,
            first.DocumentOrderNo, 0, 125, date), CancellationToken.None);
        Assert.Equal(request.ReportNo, edited.ReportNo);
        var blankReferenceEdit = await service.UpdateHeaderAsync(new UpdateCashSummaryHeaderRequest(116, first.DocumentSerie,
            first.DocumentOrderNo, 0, 125, date, " "), CancellationToken.None);
        Assert.Equal(request.ReportNo, blankReferenceEdit.ReportNo);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateHeaderAsync(
            new UpdateCashSummaryHeaderRequest(116, first.DocumentSerie, first.DocumentOrderNo,
                0, 125, date, "X4XYT0Q9X005"), CancellationToken.None));

        var link = $"{first.DocumentSerie}.{first.DocumentOrderNo}";
        var movements = await mikro.CARI_HESAP_HAREKETLERIs.AsNoTracking().Where(m => m.cha_aciklama == link).ToArrayAsync();
        Assert.NotEmpty(movements);
        Assert.All(movements, movement =>
        {
            Assert.Equal("1", movement.cha_special1);
            Assert.Equal(link, movement.cha_aciklama);
            Assert.Equal("X", movement.cha_evrakno_seri);
            Assert.Equal(string.Empty, movement.cha_belge_no);
        });

        var movedDate = date.AddDays(-90);
        await service.UpdateHeaderAsync(new UpdateCashSummaryHeaderRequest(116, first.DocumentSerie,
            first.DocumentOrderNo, 0, 125, movedDate), CancellationToken.None);
        var moved = await mikro.CARI_HESAP_HAREKETLERIs.AsNoTracking()
            .Where(m => m.cha_aciklama == link).ToArrayAsync();
        Assert.Equal(movements.Length, moved.Length);
        Assert.All(moved, row =>
        {
            Assert.Equal(movedDate, row.cha_tarihi);
            Assert.Equal(movements[0].cha_evrakno_sira, row.cha_evrakno_sira);
        });

        await service.CreateAsync(request with { ZReportNo = 123, ReportNo = null }, CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(
            request with { ZReportNo = 123, ReportNo = "000123" }, CancellationToken.None));
        var legacy = request with { CashNo = 2, CashRegisterNo = "UB0016027537", ZReportNo = 5275, ReportNo = null };
        var legacyResponse = await service.CreateAsync(legacy, CancellationToken.None);
        var legacyRow = await mikro.Summaries.AsNoTracking().SingleAsync(s => s.CashNo == 2);
        Assert.Equal(5275, legacyRow.ZReportNo);
        Assert.Null(legacyRow.ReportNo);
        var legacyLink = $"{legacyResponse.DocumentSerie}.{legacyResponse.DocumentOrderNo}";
        Assert.All(await mikro.CARI_HESAP_HAREKETLERIs.AsNoTracking().Where(m => m.cha_aciklama == legacyLink).ToArrayAsync(),
            movement => Assert.NotEqual("1", movement.cha_special1));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(legacy with { ReportNo = "ABC123" }, CancellationToken.None));
        Assert.Equal(0, zReader.Calls);
    }

    private sealed class UnexpectedLegacyZReader : IGetCashSummaryZReportTotalUseCase
    {
        public int Calls { get; private set; }
        public Task<double> ExecuteAsync(ZReportValueRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            throw new InvalidOperationException("PAV references must never be read as legacy Z files.");
        }
    }
}
