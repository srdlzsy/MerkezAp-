using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.FaturaIslemleri.FaturaGoruntuleme;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.FaturaIslemleri.FaturaGoruntuleme;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.FaturaIslemleri.FaturaGoruntuleme;

public sealed class InvoiceViewingQueryExecutorTests
{
    [Fact]
    public async Task ListAsync_WhenSearchTextIsBlank_AppliesDateRange()
    {
        await using var authDbContext = CreateAuthDbContext();
        var now = new DateTime(2026, 7, 29, 9, 0, 0, DateTimeKind.Utc);

        authDbContext.UyumsoftInboxInvoices.Add(CreateInvoice(
            "DOC-IN-DATE",
            "S902026000000001",
            new DateTime(2026, 7, 29),
            now));
        authDbContext.UyumsoftInboxInvoices.Add(CreateInvoice(
            "DOC-OUT-DATE",
            "S902026000236986",
            new DateTime(2026, 7, 20),
            now));
        await authDbContext.SaveChangesAsync();

        var executor = new InvoiceViewingQueryExecutor(authDbContext, new FixedClock(now));

        var result = await executor.ListAsync(
            CreateRequest(
                searchField: null,
                searchText: null),
            CancellationToken.None);

        Assert.Single(result.Items);
        Assert.Equal("S902026000000001", result.Items.Single().InvoiceId);
    }

    [Fact]
    public async Task ListAsync_WhenSearchTextIsProvided_SearchesOutsideSelectedDateRange()
    {
        await using var authDbContext = CreateAuthDbContext();
        var now = new DateTime(2026, 7, 29, 9, 0, 0, DateTimeKind.Utc);

        authDbContext.UyumsoftInboxInvoices.Add(CreateInvoice(
            "DOC-IN-DATE",
            "S902026000000001",
            new DateTime(2026, 7, 29),
            now));
        authDbContext.UyumsoftInboxInvoices.Add(CreateInvoice(
            "DOC-OUT-DATE",
            "S902026000236986",
            new DateTime(2026, 7, 20),
            now));
        await authDbContext.SaveChangesAsync();

        var executor = new InvoiceViewingQueryExecutor(authDbContext, new FixedClock(now));

        var result = await executor.ListAsync(
            CreateRequest(
                InvoiceViewingSearchField.InvoiceId,
                "S902026000236986"),
            CancellationToken.None);

        Assert.Single(result.Items);
        Assert.Equal("S902026000236986", result.Items.Single().InvoiceId);
    }

    [Fact]
    public async Task ListAsync_WhenSearchTextAndDateFilterFlagAreProvided_AppliesDateRange()
    {
        await using var authDbContext = CreateAuthDbContext();
        var now = new DateTime(2026, 7, 29, 9, 0, 0, DateTimeKind.Utc);

        authDbContext.UyumsoftInboxInvoices.Add(CreateInvoice(
            "DOC-IN-DATE",
            "S902026000236986",
            new DateTime(2026, 7, 29),
            now));
        authDbContext.UyumsoftInboxInvoices.Add(CreateInvoice(
            "DOC-OUT-DATE",
            "S902026000236986",
            new DateTime(2026, 7, 20),
            now));
        await authDbContext.SaveChangesAsync();

        var executor = new InvoiceViewingQueryExecutor(authDbContext, new FixedClock(now));

        var result = await executor.ListAsync(
            CreateRequest(
                InvoiceViewingSearchField.InvoiceId,
                "S902026000236986",
                applyDateFilterWithSearch: true),
            CancellationToken.None);

        Assert.Single(result.Items);
        Assert.Equal("DOC-IN-DATE", result.Items.Single().DocumentId);
    }

    [Fact]
    public async Task ListAsync_WhenMikroCheckIsEnabled_PreservesUyumsoftProcessedFilter()
    {
        await using var authDbContext = CreateAuthDbContext();
        var now = new DateTime(2026, 7, 29, 9, 0, 0, DateTimeKind.Utc);

        authDbContext.UyumsoftInboxInvoices.Add(CreateInvoice(
            "DOC-WAITING",
            "S902026000000001",
            new DateTime(2026, 7, 29),
            now));
        authDbContext.UyumsoftInboxInvoices.Add(CreateInvoice(
            "DOC-PROCESSED",
            "S902026000000002",
            new DateTime(2026, 7, 29),
            now,
            isProcessed: true));
        await authDbContext.SaveChangesAsync();

        var executor = new InvoiceViewingQueryExecutor(authDbContext, new FixedClock(now));
        var request = CreateRequest(searchField: null, searchText: null) with
        {
            IsProcessed = false,
            CheckMikroStatus = true
        };

        var result = await executor.ListAsync(request, CancellationToken.None);

        var item = Assert.Single(result.Items);
        Assert.Equal("DOC-WAITING", item.DocumentId);
        Assert.False(item.IsProcessed);
        Assert.Null(item.IsProcessedInMikro);
    }

    [Fact]
    public async Task ListAsync_PagingIsOptInAndUsesStableTies()
    {
        await using var db = CreateAuthDbContext();
        var now = new DateTime(2026, 7, 29, 9, 0, 0, DateTimeKind.Utc);
        foreach (var id in new[] { "A", "B", "C" })
            db.UyumsoftInboxInvoices.Add(CreateInvoice(id, "INV" + id, now.Date, now));
        await db.SaveChangesAsync();
        var executor = new InvoiceViewingQueryExecutor(db, new FixedClock(now));
        var request = CreateRequest(null, null) with { PageNumber = 2, PageSize = 2 };
        var legacy = await executor.ListAsync(request, default);
        Assert.Equal(3, legacy.Items.Count);
        var page = await executor.ListAsync(request with { Paginate = true, CheckMikroStatus = true }, default);
        Assert.Equal(3, page.TotalCount);
        Assert.Equal(2, page.PageNumber);
        Assert.Equal(2, page.PageSize);
        Assert.Equal("A", Assert.Single(page.Items).DocumentId);
        var empty = await executor.ListAsync(request with { Paginate = true, PageNumber = 3 }, default);
        Assert.Empty(empty.Items);
        Assert.Equal(3, empty.TotalCount);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            executor.ListAsync(request with { Paginate = true, PageNumber = int.MaxValue }, default));
    }

    [SqlServerFact]
    public async Task FilteredSqlPage_RetainsSearchScopeStableOrderAndEmptyPageTotals()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
            .UseSqlServer(database.ConnectionString).Options);
        await db.Database.ExecuteSqlRawAsync(db.Database.GenerateCreateScript()
            .Split("\nGO", StringSplitOptions.RemoveEmptyEntries)
            .Single(sql => sql.Contains("CREATE TABLE [uyumsoft_inbox_invoices]")));
        var now = new DateTime(2026, 7, 29);
        db.UyumsoftInboxInvoices.AddRange(
            CreateInvoice("A", "ABCD1", now.AddMonths(-3), now),
            CreateInvoice("B", "ABCD2", now, now),
            CreateInvoice("C", "ABCD3", now, now),
            CreateInvoice("X", "OTHER", now, now));
        await db.SaveChangesAsync();

        var executor = new InvoiceViewingQueryExecutor(db, new FixedClock(now));
        var request = CreateRequest(null, "abcd") with { Paginate = true, PageSize = 2 };
        var page = await executor.ListAsync(request, default);
        Assert.Equal(3, page.TotalCount);
        Assert.Equal(new[] { "C", "B" }, page.Items.Select(x => x.DocumentId));
        var second = await executor.ListAsync(request with { PageNumber = 2 }, default);
        Assert.Equal("A", Assert.Single(second.Items).DocumentId);
        var empty = await executor.ListAsync(request with { PageNumber = 3 }, default);
        Assert.Equal(3, empty.TotalCount);
        Assert.Empty(empty.Items);
        Assert.Empty((await executor.ListAsync(request with { SearchText = "XYZ" }, default)).Items);
        Assert.Equal(2, (await executor.ListAsync(request with { ApplyDateFilterWithSearch = true }, default)).TotalCount);
    }

    [SqlServerFact]
    public async Task MikroMatching_RetainsUuidDocumentAndOrderCandidatesWithoutMultiplyingTotals()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE CARI_HESAPLAR(cari_kod nvarchar(30),cari_vdaire_no nvarchar(20));
            INSERT CARI_HESAPLAR VALUES('A','1234567890'), ('B','9988776655');
            CREATE TABLE CARI_HESAP_HAREKETLERI(
                cha_evrakno_seri nvarchar(20), cha_evrakno_sira int, cha_belge_no nvarchar(50),
                cha_uuid nvarchar(40), cha_meblag float, cha_tarihi datetime, cha_kod nvarchar(30),
                cha_evrak_tip int, cha_iptal bit);
            INSERT CARI_HESAP_HAREKETLERI VALUES
                ('X',1,'','a',100,'20260729','A',0,0),
                ('X',2,' INV-B ','',30,'20260729','A',61,0),
                ('X',2,' INV-B ','',70,'20260729','A',61,NULL),
                ('X',2,' INV-B ','',90,NULL,'A',61,0),
                ('S9026',3,'','',100,'20260729','A',0,0),
                ('X',4,'AMB','',50,'20260729','A',0,0),
                ('X',5,'AMB','',60,'20260729','A',0,0),
                ('Y',6,'VKN','',100,'20260729','A',0,0),
                ('Y',7,'VKN','',300,'20260729','B',0,0),
                ('Y',8,'S902026000000008','G',60,'20260729','A',0,0),
                ('Y',8,'S902026000000008','G',40,'20260729','A',0,0),
                ('Y',8,'S902026000000008','G',20,'20260729','A',0,1),
                ('Y',8,'S902026000000008','G',20,'20260729','A',1,0),
                ('Y',8,'S902026000000008','G',20,'20260101','A',0,0);
            """;
        await cmd.ExecuteNonQueryAsync();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:MikroConnection"] = database.ConnectionString
        }).Build();
        await using var db = CreateAuthDbContext();
        var now = new DateTime(2026, 7, 29);
        foreach (var (id, invoice) in new[] { ("A", "NONE"), ("B", "INV-B"), ("C", "S902026000000003"),
            ("D", "inv-b"), ("E", "AMB"), ("F", "VKN"), ("G", "S902026000000008") })
            db.UyumsoftInboxInvoices.Add(CreateInvoice(id, invoice, now, now));
        await db.SaveChangesAsync();
        var executor = new InvoiceViewingQueryExecutor(db, new FixedClock(now), config);
        var result = await executor.ListAsync(CreateRequest(null, null) with { Paginate = true, CheckMikroStatus = true }, default);
        Assert.Equal(7, result.TotalCount);
        Assert.False(result.Items.Single(x => x.DocumentId == "E").IsProcessedInMikro);
        Assert.All(result.Items.Where(x => x.DocumentId != "E"), x => Assert.Equal(100m, x.MikroTotal));

        for (var n = 0; n < 500; n++)
            db.UyumsoftInboxInvoices.Add(CreateInvoice($"extra-{n}", $"extra-{n}", now, now));
        await db.SaveChangesAsync();
        var all = await executor.ListAsync(CreateRequest(null, null) with { Paginate = false, CheckMikroStatus = true }, default);
        Assert.Equal(507, all.Items.Count);
        Assert.Equal(6, all.Items.Count(x => x.IsProcessedInMikro == true));
        foreach (var row in result.Items)
            Assert.Equal(row.MikroTotal, all.Items.Single(x => x.DocumentId == row.DocumentId).MikroTotal);

        cmd.CommandText = "UPDATE CARI_HESAP_HAREKETLERI SET cha_meblag = 125 WHERE cha_uuid = 'a'";
        await cmd.ExecuteNonQueryAsync();
        var changed = await executor.ListAsync(CreateRequest(null, null) with { CheckMikroStatus = true }, default);
        Assert.Equal(125m, changed.Items.Single(x => x.DocumentId == "A").MikroTotal);
    }

    private static InvoiceViewingListRequest CreateRequest(
        InvoiceViewingSearchField? searchField,
        string? searchText,
        bool applyDateFilterWithSearch = false) =>
        new(
            new DateTime(2026, 7, 29),
            new DateTime(2026, 7, 29),
            IsProcessed: null,
            IsPrinted: null,
            InvoiceId: null,
            DespatchId: null,
            CustomerTitle: null,
            CustomerTcknVkn: null,
            DocumentId: null,
            OrderDocumentId: null,
            Status: null,
            InvoiceType: null,
            MinInvoiceTotal: null,
            MaxInvoiceTotal: null,
            HasDespatchId: null,
            searchField,
            searchText,
            PageNumber: 1,
            PageSize: 50,
            ApplyDateFilterWithSearch: applyDateFilterWithSearch);

    private static UyumsoftInboxInvoice CreateInvoice(
        string documentId,
        string invoiceId,
        DateTime invoiceDate,
        DateTime synchronizedAtUtc,
        bool isProcessed = false) =>
        new(
            Guid.NewGuid(),
            documentId,
            invoiceId,
            serviceDocumentId: null,
            localDocumentId: null,
            customerTitle: "Ornek Tedarikci",
            customerTcknVkn: "1234567890",
            createDate: invoiceDate.AddHours(9),
            invoiceDate,
            invoiceType: "SATIS",
            invoiceTotal: 100m,
            despatchId: string.Empty,
            isProcessed,
            isPrinted: false,
            isStandard: true,
            statusCode: "1000",
            status: "Onaylandi",
            envelopeStatusCode: null,
            envelopeIdentifier: string.Empty,
            message: string.Empty,
            taxTotal: 20m,
            taxExclusiveAmount: 80m,
            documentCurrencyCode: "TRY",
            exchangeRate: 1m,
            orderDocumentId: string.Empty,
            isArchived: false,
            invoiceTipType: "Temel",
            invoiceTipTypeCode: 0,
            isSeen: true,
            synchronizedAtUtc);

    private static AuthDbContext CreateAuthDbContext()
    {
        var options = new DbContextOptionsBuilder<AuthDbContext>()
            .UseInMemoryDatabase($"invoice-viewing-{Guid.NewGuid():N}")
            .Options;

        return new AuthDbContext(options);
    }

    private sealed class FixedClock(DateTime utcNow) : IClock
    {
        public DateTime UtcNow { get; } = utcNow;
    }
}
