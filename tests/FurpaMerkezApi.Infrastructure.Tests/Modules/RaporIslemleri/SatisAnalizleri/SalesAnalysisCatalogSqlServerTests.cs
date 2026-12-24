using FurpaMerkezApi.Application.Modules.RaporIslemleri.SatisAnalizleri;
using FurpaMerkezApi.Infrastructure.Modules.RaporIslemleri.SatisAnalizleri;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa.Models;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using SummaryEntity = FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models.SummaryEntity;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.RaporIslemleri.SatisAnalizleri;

public sealed class SalesAnalysisCatalogSqlServerTests
{
    [SqlServerFact]
    public async Task CanonicalFurpaCatalog_EnrichesMikroAmounts_WithoutMultiplyingSharedCashRows()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var mikro = new MikroDbContext(new DbContextOptionsBuilder<MikroDbContext>()
            .UseSqlServer(database.ConnectionString).Options);
        await mikro.Database.EnsureCreatedAsync();
        await using var furpa = new FurpaDbContext(new DbContextOptionsBuilder<FurpaDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        furpa.PaymentTypes.Add(new PaymentTypeDefinitionEntity
            { PaymentTypeNo = 3, PaymentName = "Furpa Bankasi", PaymentGenus = 1, AccountCode = "0004" });
        furpa.CashRegistryDetails.AddRange(
            new CashRegistryDetailEntity { DetailId = 1, BranchNo = 116, CashRegisterNo = 1, CashFinanceNumber = "PAV116" },
            new CashRegistryDetailEntity { DetailId = 2, BranchNo = 117, CashRegisterNo = 1, CashFinanceNumber = "PAV117" });
        furpa.CashRegisterDetails.AddRange(
            new CashRegisterDetailEntity { Id = 1, CashNo = 1, CashRegisterNo = "PAV116", Bank = "Old label", PaymentTypeNo = 3, TerminalId = "TERM", MerchantNo = "MERCHANT116" },
            new CashRegisterDetailEntity { Id = 2, CashNo = 1, CashRegisterNo = "PAV116", Bank = "Old label", PaymentTypeNo = 3, TerminalId = "TERM", MerchantNo = "MERCHANT116" },
            new CashRegisterDetailEntity { Id = 3, CashNo = 1, CashRegisterNo = "PAV117", PaymentTypeNo = 3, TerminalId = "TERM", MerchantNo = "MERCHANT117" });
        await furpa.SaveChangesAsync();
        var date = new DateTime(2026, 12, 24);
        mikro.Summaries.Add(new SummaryEntity
        {
            Id = Guid.NewGuid(), WarehouseNo = 116, CashNo = 1, DocumentSerie = "F116.1", DocumentOrderNo = 1,
            ZReportNo = 0, ReportNo = "X4XYT0Q9X004", SummaryDate = date, PaymentTypeId = 3,
            TerminalId = "TERM", Amount = 150.25, SlipNumber = 2, CreateDate = date, UpdateDate = date
        });
        await mikro.SaveChangesAsync();
        var service = new SalesAnalysisReportsUseCase(mikro, furpa);
        var range = new SalesAnalysisDateRangeRequest(116, date, date);

        var bankRow = Assert.Single(await service.GetBankMovementsAsync(range, CancellationToken.None));
        Assert.Equal("Furpa Bankasi", bankRow.Bank);
        Assert.Equal("PAV116", bankRow.CashRegisterNo);
        Assert.Equal("X4XYT0Q9X004", bankRow.ReportNo);
        Assert.Equal(150.25, bankRow.BankAmount);
        var summary = await service.GetMerchantPaymentSummaryAsync(range, CancellationToken.None);
        var merchant = Assert.Single(summary.Items);
        Assert.Equal("MERCHANT116", merchant.MerchantNo);
        Assert.Equal(150.25, summary.TotalAmount);
        Assert.Equal(2, summary.TotalSlipNumber);

        // A genuinely ambiguous mapping must not guess an owner or duplicate the monetary row.
        furpa.CashRegisterDetails.Add(new CashRegisterDetailEntity
            { Id = 4, CashNo = 1, CashRegisterNo = "PAV116", PaymentTypeNo = 3, TerminalId = "TERM", MerchantNo = "OTHER" });
        await furpa.SaveChangesAsync();
        var ambiguous = await service.GetMerchantPaymentSummaryAsync(range, CancellationToken.None);
        Assert.Equal(string.Empty, Assert.Single(ambiguous.Items).MerchantNo);
        Assert.Equal(150.25, ambiguous.TotalAmount);
        Assert.Equal(2, ambiguous.TotalSlipNumber);
    }
}
