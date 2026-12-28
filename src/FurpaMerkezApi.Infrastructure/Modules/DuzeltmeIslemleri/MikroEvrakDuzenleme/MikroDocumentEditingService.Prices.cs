using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using FurpaMerkezApi.Application.Modules.DuzeltmeIslemleri.MikroEvrakDuzenleme;
using FurpaMerkezApi.Infrastructure.Modules.Common;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using Microsoft.EntityFrameworkCore;

namespace FurpaMerkezApi.Infrastructure.Modules.DuzeltmeIslemleri.MikroEvrakDuzenleme;

public sealed partial class MikroDocumentEditingService
{
    public async Task<PriceOptions> GetPriceOptionsAsync(int? warehouseNo, CancellationToken ct)
    {
        var warehouses = await mikroDbContext.DEPOLARs.AsNoTracking()
            .Where(d => d.dep_no > 0 && d.dep_hidden != true && d.dep_iptal != true &&
                        (warehouseNo == null || d.dep_no == warehouseNo))
            .OrderBy(d => d.dep_no)
            .Select(d => new PriceWarehouse(d.dep_no!.Value, d.dep_adi ?? "", d.dep_bolge_kodu ?? ""))
            .ToArrayAsync(ct);
        var lists = await mikroDbContext.STOK_SATIS_FIYAT_LISTE_TANIMLARIs.AsNoTracking()
            .Where(l => l.sfl_sirano > 0 && l.sfl_iptal != true && l.sfl_hidden != true)
            .OrderBy(l => l.sfl_sirano)
            .Select(l => new PriceListOption(l.sfl_sirano!.Value, l.sfl_aciklama ?? ""))
            .ToArrayAsync(ct);
        return new(warehouses, lists);
    }

    public Task<PriceHistoryItem[]> GetPriceHistoryAsync(string stockCode, int? warehouseNo,
        int? priceListNo, int take, CancellationToken ct)
    {
        var code = NormalizeRequiredText(stockCode, 25, nameof(stockCode));
        return mikroDbContext.STOK_FIYAT_DEGISIKLIKLERIs.AsNoTracking()
            .Where(f => f.fid_stok_kod == code && f.fid_hidden != true &&
                (warehouseNo == null || f.fid_depo_no == warehouseNo) &&
                (priceListNo == null || f.fid_fiyat_no == priceListNo))
            .OrderByDescending(f => f.fid_create_date).ThenByDescending(f => f.fid_evrak_sira_no)
            .ThenBy(f => f.fid_evrak_satir_no).Take(Math.Clamp(take, 1, 500))
            .Select(f => new PriceHistoryItem(f.fid_evrak_seri_no ?? "", f.fid_evrak_sira_no ?? 0,
                f.fid_evrak_satir_no ?? 0, f.fid_create_date, f.fid_depo_no ?? 0, f.fid_fiyat_no ?? 0,
                f.fid_yenifiy_opno ?? 0, f.fid_birim_pntr ?? 1, f.fid_eskifiy_tutar, f.fid_yenifiy_tutar,
                f.fid_eskifiy_doviz, f.fid_yenifiy_doviz, f.fid_fiyat_deg_neden, f.fid_yapildi_fl == 1, f.fid_iptal == true, f.fid_create_user))
            .ToArrayAsync(ct);
    }

    public async Task<PriceChangeResult> ChangePricesAsync(PriceChangeRequest request,
        int userWarehouse, bool preview, CancellationToken ct)
    {
        ValidateUpdateUser(userWarehouse);
        if (request.Products is not { Length: > 0 and <= 500 } ||
            request.WarehouseNos is not { Length: > 0 and <= 500 } ||
            request.WarehouseNos.Length * request.Products.Length > 5000 ||
            request.WarehouseNos.Any(no => no < 0) ||
            request.WarehouseNos.Distinct().Count() != request.WarehouseNos.Length)
            throw new ArgumentException("En fazla 500 ürün, 500 farklı depo ve toplam 5.000 fiyat satırı seçin.");
        if (request.PriceListNo <= 0 || request.PaymentPlanNo < 0 || request.Reason?.Length > 160)
            throw new ArgumentException("Fiyat listesi, ödeme planı veya açıklama geçersiz.");
        ValidateUnitPointer(request.UnitPointer, nameof(request.UnitPointer));
        var products = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in request.Products)
        {
            if (input is null || input.Price <= 0 || decimal.Round(input.Price, 6) != input.Price)
                throw new ArgumentException("Pozitif, en çok altı ondalık basamaklı fiyat girin.");
            if (string.IsNullOrWhiteSpace(input.StockCode) || input.StockCode.Trim().Length > 25)
                throw new ArgumentException("Stok kodu 1 ile 25 karakter arasında olmalı.");
            var code = NormalizeRequiredText(input.StockCode, 25, nameof(input.StockCode));
            if (code != input.StockCode.Trim() || !products.TryAdd(code, input.Price))
                throw new ArgumentException($"Geçersiz veya tekrarlanan stok kodu: {code}");
        }

        if (preview) return await ProcessPriceChangesAsync(request, products, userWarehouse, false, ct);
        EnsureMicroDocumentEditingDatabaseMode("Fiyat evrakı ve güncel fiyat birlikte kaydedilmelidir.");
        if (string.IsNullOrWhiteSpace(request.PreviewVersion))
            throw new ArgumentException("Kaydetmeden önce fiyatları önizleyin.");

        var db = mikroWriteDbContext;
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var sequence = await MikroDocumentSequenceLock.AcquireAsync(db, "PriceChange", PriceSerie(request.PriceListNo), ct);
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var result = await ProcessPriceChangesAsync(request, products, userWarehouse, true, ct);
            await tx.CommitAsync(ct);
            return result;
        });
    }

    private static string PriceSerie(int priceListNo) => priceListNo == 3 ? "ONL" : "FRP";

    private async Task<PriceChangeResult> ProcessPriceChangesAsync(PriceChangeRequest request,
        Dictionary<string, decimal> products, int userWarehouse, bool save, CancellationToken ct)
    {
        var db = mikroWriteDbContext;
        var nos = request.WarehouseNos.Order().ToArray();
        var codes = products.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var list = await db.STOK_SATIS_FIYAT_LISTE_TANIMLARIs.AsNoTracking()
            .Where(l => l.sfl_sirano == request.PriceListNo && l.sfl_hidden != true && l.sfl_iptal != true)
            .Select(l => l.sfl_aciklama ?? "").SingleOrDefaultAsync(ct)
            ?? throw new ArgumentException("Aktif fiyat listesi bulunamadı.");
        var warehouses = await db.DEPOLARs.AsNoTracking()
            .Where(d => d.dep_no > 0 && nos.Contains(d.dep_no!.Value) && d.dep_iptal != true && d.dep_hidden != true)
            .ToDictionaryAsync(d => d.dep_no!.Value, d => d.dep_adi ?? "", ct);
        if (nos.Contains(0)) warehouses[0] = "Genel fiyat";
        if (warehouses.Count != nos.Length) throw new ArgumentException("Pasif veya bulunamayan depo var.");
        var stocks = await db.STOKLARs.AsNoTracking().Where(s => codes.Contains(s.sto_kod!) && s.sto_pasif_fl != true &&
                s.sto_iptal != true && s.sto_hidden != true)
            .Select(s => new STOKLAR { sto_kod = s.sto_kod, sto_isim = s.sto_isim, sto_birim1_ad = s.sto_birim1_ad,
                sto_birim2_ad = s.sto_birim2_ad, sto_birim3_ad = s.sto_birim3_ad, sto_birim4_ad = s.sto_birim4_ad })
            .ToDictionaryAsync(s => s.sto_kod!, StringComparer.OrdinalIgnoreCase, ct);

        var query = db.STOK_SATIS_FIYAT_LISTELERIs.Where(p => codes.Contains(p.sfiyat_stokkod!) &&
            p.sfiyat_listesirano == request.PriceListNo && p.sfiyat_deposirano.HasValue &&
            (p.sfiyat_deposirano.Value == 0 || nos.Contains(p.sfiyat_deposirano.Value)) && p.sfiyat_odemeplan == request.PaymentPlanNo &&
            p.sfiyat_birim_pntr == request.UnitPointer);
        var rows = await (save ? query.AsTracking() : query.AsNoTracking()).ToArrayAsync(ct);
        var variants = await VariantPricesAsync(rows, ct);
        var existing = rows.ToLookup(p => (p.sfiyat_stokkod!.ToUpperInvariant(), p.sfiyat_deposirano!.Value));
        var names = new Dictionary<int, string> { [request.PriceListNo] = list };
        var lines = new List<PriceChangeLine>();
        var changes = new List<(STOK_SATIS_FIYAT_LISTELERI Row, PriceChangeLine Line)>();
        foreach (var code in codes)
        {
            if (!stocks.TryGetValue(code, out var stock))
                throw new ArgumentException($"Stok bulunamadı veya pasif: {code}");
            var unit = request.UnitPointer switch { 2 => stock.sto_birim2_ad, 3 => stock.sto_birim3_ad,
                4 => stock.sto_birim4_ad, _ => stock.sto_birim1_ad };
            if (string.IsNullOrWhiteSpace(unit)) throw new ArgumentException($"{code} için seçilen birim tanımsız.");
            var key = stock.sto_kod!.ToUpperInvariant();
            var general = existing[(key, 0)].ToArray();
            var inherited = BlockedPrice(general, variants) == null ? general.SingleOrDefault() : null;
            foreach (var no in nos)
            {
                var matches = existing[(key, no)].ToArray();
                var row = matches.FirstOrDefault();
                var error = BlockedPrice(matches, variants);
                // When a branch override is created, keep the pre-change general price for the document.
                var prior = row ?? inherited;
                var value = (double)products[code];
                var changed = error == null && (row == null || row.sfiyat_fiyati != value ||
                    row.sfiyat_doviz.GetValueOrDefault() != request.CurrencyType);
                var input = new UpsertStockSalesPriceRequest(stock.sto_kod, no, request.PriceListNo,
                    request.PaymentPlanNo, request.UnitPointer, value, request.CurrencyType, request.ChangeReason, userWarehouse);
                var target = row ?? CreateStockSalesPrice(input, stock.sto_kod, ResolveMikroUserNo(userWarehouse), DateTime.Now);
                var dto = MapStockSalesPrice(target, stock, warehouses, names);
                if (row == null) dto = dto with { PriceGuid = Guid.Empty, CreatedAt = default, LastUpdatedAt = null };
                var line = new PriceChangeLine(dto with { Price = value, CurrencyType = request.CurrencyType },
                    stock.sto_isim ?? "", prior?.sfiyat_fiyati, prior?.sfiyat_doviz, row == null, changed, error);
                lines.Add(line);
                if (changed) changes.Add((target, line));
            }
        }

        var version = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.ChangeReason, request.Reason, lines
        })));
        if (!save) return new(lines.ToArray(), version);
        if (version != request.PreviewVersion)
            throw new InvalidOperationException("Fiyat veya seçim değişti. Önizlemeyi yenileyin.");
        if (lines.Any(x => x.BlockedReason != null))
            throw new InvalidOperationException("Engelli satırlar var. Önizlemeyi kontrol edin.");
        if (changes.Count == 0) return new(lines.ToArray(), version);

        var serie = PriceSerie(request.PriceListNo);
        var order = checked((await db.STOK_FIYAT_DEGISIKLIKLERIs.Where(f => f.fid_evrak_seri_no == serie)
            .MaxAsync(f => f.fid_evrak_sira_no, ct) ?? 0) + 1);
        var now = DateTime.Now;
        var user = ResolveMikroUserNo(userWarehouse);
        var updated = new Dictionary<(string, int), StockSalesPriceDto>();
        var index = 0;
        foreach (var (row, line) in changes)
        {
            var price = line.SalesPrice;
            var old = line.PreviousPrice;
            if (line.Created)
            {
                row.sfiyat_create_date = now;
                db.STOK_SATIS_FIYAT_LISTELERIs.Add(row);
            }
            row.sfiyat_fiyati = price.Price;
            row.sfiyat_doviz = price.CurrencyType;
            row.sfiyat_deg_nedeni = request.ChangeReason;
            row.sfiyat_lastup_user = user;
            row.sfiyat_lastup_date = now;
            row.sfiyat_degisti = true;
            db.STOK_FIYAT_DEGISIKLIKLERIs.Add(new STOK_FIYAT_DEGISIKLIKLERI
            {
                fid_Guid = Guid.NewGuid(), fid_DBCno = 0, fid_SpecRecNo = 0, fid_fileid = 17,
                fid_iptal = false, fid_hidden = false, fid_kilitli = false, fid_degisti = false, fid_checksum = 0,
                fid_create_user = user, fid_lastup_user = user, fid_create_date = now, fid_lastup_date = now,
                fid_evrak_seri_no = serie, fid_evrak_sira_no = order, fid_evrak_satir_no = index++,
                fid_evrak_tarih = now.Date, fid_belge_tarih = now.Date, fid_tarih = now.Date, fid_saat = 0,
                fid_stok_kod = price.StockCode, fid_depo_no = price.WarehouseNo, fid_fiyat_no = price.PriceListNo,
                fid_birim_pntr = price.UnitPointer, fid_fiyat_deg_neden = request.ChangeReason,
                fid_eskifiy_tutar = old ?? 0, fid_yenifiy_tutar = price.Price,
                fid_eskifiy_doviz = line.PreviousCurrency ?? price.CurrencyType, fid_yenifiy_doviz = price.CurrencyType,
                fid_eskifiy_iskonto = row.sfiyat_iskontokod ?? "", fid_yenifiy_iskonto = row.sfiyat_iskontokod ?? "",
                fid_eskifiy_opno = price.PaymentPlanNo, fid_yenifiy_opno = price.PaymentPlanNo,
                fid_eski_karorani = 0, fid_yeni_karorani = 0, fid_yapildi_fl = 1, fid_prof_uid = Guid.Empty,
                fid_special1 = "", fid_special2 = "", fid_special3 = "", fid_belge_no = ""
            });
            updated[(price.StockCode, price.WarehouseNo)] = MapStockSalesPrice(row, stocks[price.StockCode], warehouses, names);
        }
        await db.SaveChangesAsync(ct);
        return new(lines.Select(l => l.Changed
            ? l with { SalesPrice = updated[(l.SalesPrice.StockCode, l.SalesPrice.WarehouseNo)] } : l).ToArray(),
            version, serie, order);
    }

    private static string? BlockedPrice(STOK_SATIS_FIYAT_LISTELERI[] rows, HashSet<Guid> variants)
    {
        if (rows.Length > 1) return "Birden fazla fiyat kaydı var. Mikro'da kontrol edin.";
        if (rows.Length == 0) return null;
        var row = rows[0];
        if (variants.Contains(row.sfiyat_Guid)) return "Varyantlı fiyat Mikro'dan düzenlenmeli.";
        if (row.sfiyat_iptal == true || row.sfiyat_hidden == true) return "Fiyat pasif veya gizli.";
        return row.sfiyat_kilitli == true ? "Fiyat kilitli." : null;
    }

    // V17 adds variant columns to the unique key. V16 databases do not necessarily have them.
    private async Task<HashSet<Guid>> VariantPricesAsync(STOK_SATIS_FIYAT_LISTELERI[] rows, CancellationToken ct)
    {
        var db = mikroWriteDbContext.Database;
        if (rows.Length == 0 || !db.IsSqlServer()) return [];
        var hasVariants = await db.SqlQueryRaw<int>(
            "SELECT CONVERT(int, ISNULL(COL_LENGTH('dbo.STOK_SATIS_FIYAT_LISTELERI', 'sfiyat_VarBaglantiUId1'),0)) AS [Value]")
            .SingleAsync(ct);
        if (hasVariants == 0) return [];
        var ids = rows.Select(x => x.sfiyat_Guid).ToArray();
        return (await db.SqlQueryRaw<Guid>("""
            SELECT sfiyat_Guid AS [Value] FROM dbo.STOK_SATIS_FIYAT_LISTELERI
            WHERE sfiyat_VarBaglantiUId1 <> '00000000-0000-0000-0000-000000000000'
               OR sfiyat_VarBaglantiUId2 <> '00000000-0000-0000-0000-000000000000'
               OR sfiyat_VarBaglantiUId3 <> '00000000-0000-0000-0000-000000000000'
               OR sfiyat_VarBaglantiUId4 <> '00000000-0000-0000-0000-000000000000'
               OR sfiyat_VarBaglantiUId5 <> '00000000-0000-0000-0000-000000000000'
            """).Where(id => ids.Contains(id)).ToArrayAsync(ct)).ToHashSet();
    }

    public async Task<StockSalesPriceUpsertResponse> UpsertStockSalesPriceAsync(UpsertStockSalesPriceRequest request, CancellationToken ct)
    {
        var result = await ChangePricesAsync(new([new(request.StockCode, (decimal)request.Price)],
            [request.WarehouseNo], request.PriceListNo, request.PaymentPlanNo, request.UnitPointer,
            request.CurrencyType, request.ChangeReason, request.PreviewVersion), request.CurrentUserWarehouseNo, false, ct);
        var line = result.Items.Single();
        var dto = line.SalesPrice;
        return new(new($"stok-kartlari/{dto.StockCode}/satis-fiyatlari/{dto.WarehouseNo}",
            result.ChangedCount, dto.LastUpdatedAt ?? dto.CreatedAt, ResolveMikroUserNo(request.CurrentUserWarehouseNo)),
            line.Created, line.PreviousPrice, dto, result.Serie, result.OrderNo);
    }

    public async Task<StockSalesPriceBulkUpsertResponse> BulkUpsertStockSalesPriceAsync(
        BulkUpsertStockSalesPriceRequest request, CancellationToken ct)
    {
        var targets = await ResolveBulkWarehouseTargetsAsync(request.WarehouseNos, request.ApplyToAllActiveWarehouses, ct);
        var result = await ChangePricesAsync(new([new(request.StockCode, (decimal)request.Price)],
            targets.Select(t => t.WarehouseNo).ToArray(), request.PriceListNo, request.PaymentPlanNo,
            request.UnitPointer, request.CurrencyType, request.ChangeReason, request.PreviewVersion),
            request.CurrentUserWarehouseNo, false, ct);
        var items = result.Items.Select(l => new StockSalesPriceBulkUpsertItemDto(l.SalesPrice.WarehouseNo,
            l.SalesPrice.WarehouseName, true, null, l.SalesPrice)).ToArray();
        return new(items.Length, items.Length, 0, items, result.Serie, result.OrderNo);
    }

    public async Task<MikroDocumentDeleteResponse> DeleteStockSalesPriceAsync(DeleteStockSalesPriceRequest request, CancellationToken ct)
    {
        EnsureMicroDocumentEditingDatabaseMode("Fiyat pasifleştirme veritabanı modunu gerektirir.");
        ValidateUpdateUser(request.CurrentUserWarehouseNo);
        var code = NormalizeRequiredText(request.StockCode, 25, nameof(request.StockCode));
        if (request.ExpectedGuid is null || request.ExpectedUpdatedAt is null)
            throw new ArgumentException("Pasifleştirmeden önce fiyatları yeniden yükleyin.");
        var db = mikroWriteDbContext;
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var rows = await db.STOK_SATIS_FIYAT_LISTELERIs.AsTracking().Where(p => p.sfiyat_stokkod == code &&
                p.sfiyat_deposirano == request.WarehouseNo && p.sfiyat_listesirano == request.PriceListNo &&
                p.sfiyat_odemeplan == request.PaymentPlanNo && p.sfiyat_birim_pntr == request.UnitPointer).ToArrayAsync(ct);
            var blocked = BlockedPrice(rows, await VariantPricesAsync(rows, ct));
            if (blocked != null) throw new InvalidOperationException(blocked);
            var row = rows.SingleOrDefault() ?? throw new KeyNotFoundException("Fiyat bulunamadı.");
            if (row.sfiyat_Guid != request.ExpectedGuid || (row.sfiyat_lastup_date ?? row.sfiyat_create_date) != request.ExpectedUpdatedAt)
                throw new InvalidOperationException("Fiyat değişti. Yeniden yükleyin.");
            var now = DateTime.Now;
            var user = ResolveMikroUserNo(request.CurrentUserWarehouseNo);
            row.sfiyat_iptal = row.sfiyat_hidden = row.sfiyat_kilitli = row.sfiyat_degisti = true;
            row.sfiyat_lastup_user = user;
            row.sfiyat_lastup_date = now;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return new MikroDocumentDeleteResponse($"stok-kartlari/{code}/satis-fiyatlari/{request.WarehouseNo}", 1, now, user, "soft-delete");
        });
    }
}
