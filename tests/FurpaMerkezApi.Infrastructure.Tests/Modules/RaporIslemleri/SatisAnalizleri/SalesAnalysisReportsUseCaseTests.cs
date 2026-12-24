using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using FurpaMerkezApi.Application.Modules.RaporIslemleri.SatisAnalizleri;
using FurpaMerkezApi.Infrastructure.Modules.RaporIslemleri.SatisAnalizleri;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa.Models;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.RaporIslemleri.SatisAnalizleri;

public sealed class SalesAnalysisReportsUseCaseTests
{
    private static readonly SalesAnalysisDateRangeRequest Request = new(
        129, new DateTime(2026, 12, 1, 13, 0, 0), new DateTime(2026, 12, 2, 17, 0, 0));

    [Theory]
    [InlineData("movements")]
    [InlineData("branches")]
    [InlineData("payments")]
    [InlineData("merchants")]
    [InlineData("valor")]
    [InlineData("food")]
    [InlineData("zbank")]
    public async Task Reports_UseCanonicalFurpaCatalogAndParameterizedMikroMonetaryQuery(string report)
    {
        await using var furpa = CreateFurpa();
        await SeedCatalogAsync(furpa);
        await using var connection = new RecordingConnection();
        await using var mikro = CreateMikro(connection);

        await RunReportAsync(new SalesAnalysisReportsUseCase(mikro, furpa), report);

        var command = Assert.Single(connection.Commands);
        Assert.DoesNotMatch(@"(?i)\b(?:FROM|JOIN)\s+(?:dbo\.)?(?:PaymentTypes|CashRegisterDetails)\b", command.Sql);
        Assert.Contains("OPENJSON(@reportPaymentTypes)", command.Sql);
        Assert.Contains("OPENJSON(@reportTerminals)", command.Sql);
        Assert.Contains(report == "zbank" ? "FROM ZReportTotals" : "FROM Summaries", command.Sql);
        Assert.Contains("@warehouseNo IS NULL", command.Sql);
        Assert.Equal(129, command.Parameters["@warehouseNo"]);
        Assert.Equal(new DateTime(2026, 12, 1), command.Parameters["@startDate"]);
        Assert.Equal(new DateTime(2026, 12, 3), command.Parameters["@endDateExclusive"]);

        var payments = JsonSerializer.Deserialize<SalesAnalysisCatalog.PaymentType[]>(
            (string)command.Parameters["@reportPaymentTypes"]!)!;
        Assert.Equal("Canonical ' bank", Assert.Single(payments).PaymentName);
        Assert.DoesNotContain("Canonical ' bank", command.Sql);

        if (report is "movements" or "merchants" or "zbank")
        {
            var terminals = JsonSerializer.Deserialize<SalesAnalysisCatalog.Terminal[]>(
                (string)command.Parameters["@reportTerminals"]!)!;
            var terminal = Assert.Single(terminals);
            Assert.Equal(129, terminal.BranchNo);
            Assert.Equal(3, terminal.CashNo);
            Assert.Equal("PAV-129", terminal.CashRegisterNo);
            Assert.Equal("Canonical ' bank", terminal.Bank);
            Assert.Contains("HAVING COUNT(*) = 1", command.Sql);
            Assert.Contains("SELECT DISTINCT detail.", command.Sql);
            Assert.DoesNotContain("TOP (1)", command.Sql);
            Assert.Contains(report == "zbank" ? "detail.BranchNo = crb.BranchNo" : "detail.BranchNo = s.BranchNo AND detail.CashNo = s.CashNo", command.Sql);
        }
    }

    [Theory]
    [InlineData("movements")]
    [InlineData("branches")]
    [InlineData("payments")]
    [InlineData("merchants")]
    [InlineData("valor")]
    [InlineData("food")]
    [InlineData("zbank")]
    public async Task Reports_WhenFurpaCatalogFails_PropagateFailureWithoutMikroFallback(string report)
    {
        await using var furpaConnection = new RecordingConnection
        {
            ReaderFailure = new InvalidOperationException("Furpa catalog unavailable")
        };
        var options = new DbContextOptionsBuilder<FurpaDbContext>().UseSqlServer(furpaConnection).Options;
        await using var furpa = new FurpaDbContext(options);
        await using var connection = new RecordingConnection();
        await using var mikro = CreateMikro(connection);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunReportAsync(new SalesAnalysisReportsUseCase(mikro, furpa), report));

        Assert.Equal("Furpa catalog unavailable", exception.Message);
        Assert.Contains("[PaymentTypes]", Assert.Single(furpaConnection.Commands).Sql);
        Assert.Empty(connection.Commands);
    }

    [Theory]
    [InlineData("branches", "s.PaymentTypeID BETWEEN 1 AND 10", "COALESCE(w.dep_adi, '')")]
    [InlineData("payments", "s.PaymentTypeID < 50", "GROUP BY COALESCE(pt.PaymentName, '')")]
    [InlineData("merchants", "s.PaymentTypeID < 50", "COALESCE(crd.MerchantNo, '')")]
    [InlineData("valor", "s.PaymentTypeID < 50", "ISNULL(valor.ValorDay, 0)")]
    public async Task Aggregates_PreserveSqlGroupingMonetaryAndSlipSums(string report, string filter, string grouping)
    {
        await using var furpa = CreateFurpa();
        await using var connection = new RecordingConnection();
        await using var mikro = CreateMikro(connection);

        await RunReportAsync(new SalesAnalysisReportsUseCase(mikro, furpa), report);

        var sql = Assert.Single(connection.Commands).Sql;
        Assert.Contains("SUM(s.Amount)", sql);
        Assert.Contains("SUM(s.SlipNumber)", sql);
        Assert.Contains("GROUP BY", sql);
        Assert.Contains(grouping, sql);
        Assert.Contains(filter, sql);
        if (report == "valor")
        {
            Assert.Contains("INNER JOIN ZReportValors", sql);
            Assert.Contains("DATEADD(DAY, -ISNULL(valor.ValorDay, 0), @startDate)", sql);
            Assert.Contains("DATEADD(DAY, -ISNULL(valor.ValorDay, 0), @endDateExclusive)", sql);
        }
    }

    [Theory]
    [InlineData("000012345678901234567890-ABC")]
    [InlineData(null)]
    public async Task BankMovements_PreserveFullOptionalReportNoAndNumericZNo(string? reportNo)
    {
        await using var furpa = CreateFurpa();
        var table = new DataTable();
        foreach (var name in new[] { "BranchNo", "BranchName", "ZNo", "Date", "CashRegisterNo", "Bank", "BankAmount", "BankingNumber", "TerminalId", "ReportNo" })
        {
            table.Columns.Add(name, name is "BranchNo" or "ZNo" or "BankingNumber" ? typeof(int)
                : name == "Date" ? typeof(DateTime) : name == "BankAmount" ? typeof(double) : typeof(string));
        }
        table.Rows.Add(129, "Branch", 42, Request.StartDate, "PAV-129", "Bank", 123.456, 7, "T1", (object?)reportNo ?? DBNull.Value);
        await using var connection = new RecordingConnection { Result = table };
        await using var mikro = CreateMikro(connection);

        var rows = await new SalesAnalysisReportsUseCase(mikro, furpa).GetBankMovementsAsync(Request, CancellationToken.None);

        var row = Assert.Single(rows);
        Assert.Equal(reportNo, row.ReportNo);
        Assert.Equal(42, row.ZNo);
        Assert.Equal(123.46, row.BankAmount);
        Assert.Equal(7, row.BankingNumber);
        var sql = Assert.Single(connection.Commands).Sql;
        Assert.Contains("s.ReportNo,", sql);
        Assert.Contains("s.ZReportNo AS ZNo", sql);
    }

    [Fact]
    public async Task FoodChecks_UseCanonicalDefinitionsGenusAccountAndDynamicTotals()
    {
        await using var furpa = CreateFurpa();
        furpa.PaymentTypes.AddRange(
            new PaymentTypeDefinitionEntity { Id = 1, PaymentTypeNo = 17, PaymentName = "Canonical food", PaymentGenus = 2, AccountCode = " 120.17 " },
            new PaymentTypeDefinitionEntity { Id = 2, PaymentTypeNo = 1, PaymentName = "Bank", PaymentGenus = 1 });
        await furpa.SaveChangesAsync();
        var table = new DataTable();
        table.Columns.Add("BranchNo", typeof(int));
        table.Columns.Add("BranchName", typeof(string));
        table.Columns.Add("PaymentTypeID", typeof(int));
        table.Columns.Add("Amount", typeof(double));
        table.Rows.Add(129, "Branch", 17, 75.25);
        await using var connection = new RecordingConnection { Result = table };
        await using var mikro = CreateMikro(connection);

        var report = await new SalesAnalysisReportsUseCase(mikro, furpa).GetFoodCheckReportAsync(Request, CancellationToken.None);

        var payment = Assert.Single(report.PaymentTypes);
        Assert.Equal(17, payment.PaymentTypeNo);
        Assert.Equal("Canonical food", payment.Name);
        Assert.Equal("120.17", payment.AccountCode);
        Assert.Equal(75.25, payment.Total);
        Assert.Equal(75.25, Assert.Single(report.Items).Total);
        var sql = Assert.Single(connection.Commands).Sql;
        Assert.Contains("pt.PaymentGenus = 2", sql);
        Assert.Contains("s.PaymentTypeID", sql);
        Assert.Contains("SUM(s.Amount)", sql);
    }

    [Fact]
    public async Task MerchantSummary_PreservesReturnedGroupsRoundingAndReportTotals()
    {
        await using var furpa = CreateFurpa();
        var table = new DataTable();
        table.Columns.Add("Bank", typeof(string));
        table.Columns.Add("MerchantNo", typeof(string));
        table.Columns.Add("Amount", typeof(double));
        table.Columns.Add("SlipNumber", typeof(int));
        table.Rows.Add("Bank", "Merchant", 100.005, 3);
        table.Rows.Add("Bank", "", 25.25, 2);
        await using var connection = new RecordingConnection { Result = table };
        await using var mikro = CreateMikro(connection);

        var report = await new SalesAnalysisReportsUseCase(mikro, furpa).GetMerchantPaymentSummaryAsync(Request, CancellationToken.None);

        Assert.Equal(2, report.Items.Count);
        Assert.Equal(125.26, report.TotalAmount);
        Assert.Equal(5, report.TotalSlipNumber);
        Assert.Equal(100.01, report.Items.First().Amount);
    }

    [Fact]
    public void TerminalOwnership_UsesBranchPhysicalCashAndPavAndCollapsesDuplicateDefinitions()
    {
        var details = new[]
        {
            Detail(1, 3, "PAV-129", "T1", "M1"),
            Detail(2, 3, "PAV-129", "T1", "M1"),
            Detail(3, 3, "PAV-130", "T1", "M2")
        };
        var owners = new[] { Owner(1, 129, 3, "PAV-129"), Owner(2, 130, 3, "PAV-130") };

        var terminals = SalesAnalysisCatalog.ResolveTerminals([], details, owners);

        Assert.Equal(2, terminals.Length);
        Assert.Equal("M1", Assert.Single(terminals, item => item.BranchNo == 129).MerchantNo);
        Assert.Equal("M2", Assert.Single(terminals, item => item.BranchNo == 130).MerchantNo);
    }

    [Fact]
    public void TerminalOwnership_RejectsMissingConflictingAndCrossBranchAmbiguousOwners()
    {
        var details = new[]
        {
            Detail(1, 3, "PAV-OTHER", "T1", "M1"),
            Detail(2, null, "PAV-SHARED", "T2", "M2"),
            Detail(3, 9, "PAV-NO-OWNER", "T3", "M3")
        };
        var owners = new[]
        {
            Owner(1, 129, 3, "PAV-129"),
            Owner(2, 129, 4, "PAV-SHARED"), Owner(3, 130, 5, "PAV-SHARED")
        };

        Assert.Empty(SalesAnalysisCatalog.ResolveTerminals([], details, owners));
        Assert.Empty(SalesAnalysisCatalog.ResolveTerminals([], [Detail(4, 3, "PAV", "T", "M")],
            [Owner(4, 129, 3, null), Owner(5, 130, 3, null)]));
    }

    [Fact]
    public void TerminalOwnership_AllowsUnambiguousLegacyCashAndPavOnlyMappings()
    {
        var terminals = SalesAnalysisCatalog.ResolveTerminals([],
            [Detail(1, 3, "PAV-129", "T1", "M1"), Detail(2, null, "PAV-130", "T2", "M2")],
            [Owner(1, 129, 3, null), Owner(2, 130, 4, "PAV-130")]);

        Assert.Equal(2, terminals.Length);
        Assert.Contains(terminals, item => item.BranchNo == 130 && item.CashNo == 4);
    }

    [Fact]
    public void TerminalOwnership_PreservesConflictingCandidatesForSqlAmbiguityGuard()
    {
        var terminals = SalesAnalysisCatalog.ResolveTerminals([],
            [Detail(1, 3, "PAV", "T", "M1"), Detail(2, 3, "PAV", "T", "M2")],
            [Owner(1, 129, 3, "PAV")]);

        Assert.Equal(2, terminals.Length);
    }

    private static FurpaDbContext CreateFurpa() => new(new DbContextOptionsBuilder<FurpaDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static MikroDbContext CreateMikro(DbConnection connection) => new(new DbContextOptionsBuilder<MikroDbContext>()
        .UseSqlServer(connection).Options);

    private static async Task SeedCatalogAsync(FurpaDbContext furpa)
    {
        furpa.PaymentTypes.Add(new PaymentTypeDefinitionEntity
        {
            Id = 1, PaymentTypeNo = 1, PaymentName = "Canonical ' bank", PaymentGenus = 2, AccountCode = "120.01"
        });
        var detail = Detail(1, 3, "PAV-129", "FURPA-T1", "FURPA-M1");
        detail.PaymentTypeNo = 1;
        furpa.CashRegisterDetails.Add(detail);
        furpa.CashRegistryDetails.Add(Owner(1, 129, 3, "PAV-129"));
        await furpa.SaveChangesAsync();
    }

    private static CashRegisterDetailEntity Detail(int id, int? cashNo, string registerNo, string terminalId, string merchantNo) => new()
    {
        Id = id, CashNo = cashNo, CashRegisterNo = registerNo, Bank = "Legacy bank", TerminalId = terminalId, MerchantNo = merchantNo
    };

    private static CashRegistryDetailEntity Owner(int id, int branchNo, int cashNo, string? pav) => new()
    {
        DetailId = id, BranchNo = branchNo, CashRegisterNo = cashNo, CashFinanceNumber = pav
    };

    private static async Task RunReportAsync(SalesAnalysisReportsUseCase useCase, string report)
    {
        switch (report)
        {
            case "movements": await useCase.GetBankMovementsAsync(Request, CancellationToken.None); break;
            case "branches": await useCase.GetBankMovementsByBranchAsync(Request, CancellationToken.None); break;
            case "payments": await useCase.GetBankPaymentSummaryAsync(Request, CancellationToken.None); break;
            case "merchants": await useCase.GetMerchantPaymentSummaryAsync(Request, CancellationToken.None); break;
            case "valor": await useCase.GetValorPaymentSummaryAsync(Request, CancellationToken.None); break;
            case "food": await useCase.GetFoodCheckReportAsync(Request, CancellationToken.None); break;
            case "zbank": await useCase.GetZReportBankAnalysisAsync(Request, CancellationToken.None); break;
            default: throw new ArgumentOutOfRangeException(nameof(report));
        }
    }

    private sealed class RecordingConnection : DbConnection
    {
        private ConnectionState state;
        internal List<(string Sql, Dictionary<string, object> Parameters)> Commands { get; } = [];
        internal DataTable Result { get; init; } = new();
        internal Exception? ReaderFailure { get; init; }
        [AllowNull] public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => "MikroMonetaryOnly";
        public override string DataSource => "Test";
        public override string ServerVersion => "16.0";
        public override ConnectionState State => state;
        public override void Open() => state = ConnectionState.Open;
        public override void Close() => state = ConnectionState.Closed;
        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => new RecordingCommand(this);

        private sealed class RecordingCommand(RecordingConnection connection) : DbCommand
        {
            private readonly SqlCommand inner = new();
            [AllowNull] public override string CommandText { get => inner.CommandText; set => inner.CommandText = value; }
            public override int CommandTimeout { get => inner.CommandTimeout; set => inner.CommandTimeout = value; }
            public override CommandType CommandType { get => inner.CommandType; set => inner.CommandType = value; }
            public override bool DesignTimeVisible { get; set; }
            public override UpdateRowSource UpdatedRowSource { get; set; }
            protected override DbConnection? DbConnection { get; set; } = connection;
            protected override DbTransaction? DbTransaction { get; set; }
            protected override DbParameterCollection DbParameterCollection => inner.Parameters;
            protected override DbParameter CreateDbParameter() => new SqlParameter();
            public override void Cancel() => throw new NotSupportedException();
            public override void Prepare() => throw new NotSupportedException();
            public override int ExecuteNonQuery() => throw new NotSupportedException();
            public override object? ExecuteScalar() => throw new NotSupportedException();
            protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
            {
                connection.Commands.Add((CommandText, inner.Parameters.Cast<SqlParameter>()
                    .ToDictionary(parameter => parameter.ParameterName, parameter => parameter.Value)));
                if (connection.ReaderFailure is { } failure) throw failure;
                return connection.Result.CreateDataReader();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) inner.Dispose();
                base.Dispose(disposing);
            }
        }
    }
}
