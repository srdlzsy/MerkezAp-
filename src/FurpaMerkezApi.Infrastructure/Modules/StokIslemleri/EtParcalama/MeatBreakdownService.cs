using System.Text.Json;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.StokIslemleri.EtParcalama;
using FurpaMerkezApi.Application.Modules.StokIslemleri.Virmanlar;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.Virmanlar;
using FurpaMerkezApi.Infrastructure.OfflineSync;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;

namespace FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.EtParcalama;

public sealed class MeatBreakdownService(
    AuthDbContext authDbContext,
    MikroDbContext mikroDbContext,
    VirmanWriteService virmanWriteService) : IMeatBreakdownService
{
    private const byte VirmanDocumentType = 6;
    private const byte VirmanMovementGenre = 3;
    private const byte IncomingMovementType = 0;
    private const byte OutgoingMovementType = 1;
    private const byte NormalMovement = 0;
    private const byte PurchaseInvoiceDocumentType = 3;
    private const byte PurchaseReceiptDocumentType = 13;
    private const decimal DefaultMinYieldPercent = 88m;
    private const decimal DefaultMaxYieldPercent = 100m;
    private const string VirmanOperationCode = "stok-islemleri.virmanlar.create";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<IReadOnlyCollection<MeatBreakdownTemplateDto>> ListTemplatesAsync(
        int? warehouseNo,
        bool includeInactive,
        CancellationToken cancellationToken)
    {
        var templates = await LoadStoredTemplatesAsync(cancellationToken);
        var filtered = includeInactive
            ? templates
            : templates.Where(t => t.IsActive).ToList();

        if (filtered.Count == 0)
        {
            return [];
        }

        var sourceCodes = filtered
            .Select(t => t.SourceStockCode)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var allStockCodes = sourceCodes
            .Concat(filtered.SelectMany(t => t.Lines.Select(l => l.OutputStockCode)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var stockNames = await LoadStockNamesAsync(allStockCodes, cancellationToken);
        var salesPrices = await LoadSalesPricesAsync(allStockCodes, warehouseNo, cancellationToken);
        var latestCosts = await LoadLatestPurchaseCostsAsync(sourceCodes, cancellationToken);
        var stockBalances = warehouseNo.HasValue
            ? await LoadWarehouseStockBalancesAsync(warehouseNo.Value, sourceCodes, cancellationToken)
            : new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

        return filtered
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .Select(t => MapTemplateDto(t, stockNames, salesPrices, latestCosts, stockBalances, warehouseNo.HasValue))
            .ToArray();
    }

    public async Task<MeatBreakdownTemplateDto> SaveTemplateAsync(
        SaveMeatBreakdownTemplateRequest request,
        string updatedBy,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var name = request.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Sablon adi zorunludur.", nameof(request));
        }

        var sourceCode = NormalizeStockCode(request.SourceStockCode);
        if (string.IsNullOrWhiteSpace(sourceCode))
        {
            throw new ArgumentException("Kaynak karkas stok kodu zorunludur.", nameof(request));
        }

        if (request.MinExpectedYieldPercent < 0m || request.MinExpectedYieldPercent > 100m)
        {
            throw new ArgumentException("Minimum randiman yuzdesi 0 ile 100 arasinda olmalidir.", nameof(request));
        }

        if (request.MaxExpectedYieldPercent <= 0m ||
            request.MaxExpectedYieldPercent > 100m ||
            request.MaxExpectedYieldPercent < request.MinExpectedYieldPercent)
        {
            throw new ArgumentException("Maksimum randiman yuzdesi gecerli aralikta olmalidir.", nameof(request));
        }

        var inputLines = request.Lines?.ToArray() ?? [];
        if (inputLines.Length == 0)
        {
            throw new ArgumentException("Sablonda en az bir cikti urun satiri olmalidir.", nameof(request));
        }

        var normalizedLines = new List<StoredTemplateLine>(inputLines.Length);
        var seenCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < inputLines.Length; i++)
        {
            var line = inputLines[i];
            var outputCode = NormalizeStockCode(line.OutputStockCode);
            if (string.IsNullOrWhiteSpace(outputCode))
            {
                throw new ArgumentException("Cikti urun stok kodu bos olamaz.", nameof(request));
            }

            if (string.Equals(outputCode, sourceCode, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException($"Cikti stogu ({outputCode}) kaynak karkas stogu ile ayni olamaz.", nameof(request));
            }

            if (!seenCodes.Add(outputCode))
            {
                throw new ArgumentException($"Cikti stogu ({outputCode}) sablonda birden fazla kez eklenemez.", nameof(request));
            }

            normalizedLines.Add(new StoredTemplateLine(
                outputCode,
                MeatBreakdownConstants.NormalizeCategory(line.LineCategory),
                line.ExpectedRatioPercent.HasValue
                    ? Math.Round(Math.Clamp(line.ExpectedRatioPercent.Value, 0m, 100m), 2, MidpointRounding.AwayFromZero)
                    : null,
                line.SortOrder > 0 ? line.SortOrder : (i + 1) * 10,
                line.IsActive));
        }

        var allStockCodes = normalizedLines
            .Select(l => l.OutputStockCode)
            .Append(sourceCode)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var stockNames = await LoadStockNamesAsync(allStockCodes, cancellationToken);
        var missingCodes = allStockCodes.Where(c => !stockNames.ContainsKey(c)).ToArray();
        if (missingCodes.Length > 0)
        {
            throw new ArgumentException($"Mikro'da bulunamayan stok kodlari: {string.Join(", ", missingCodes)}");
        }

        var templates = await LoadStoredTemplatesAsync(cancellationToken);
        var requestedId = string.IsNullOrWhiteSpace(request.TemplateId) ? null : request.TemplateId.Trim();
        var existingIndex = requestedId is not null
            ? templates.FindIndex(t => string.Equals(t.TemplateId, requestedId, StringComparison.OrdinalIgnoreCase))
            : templates.FindIndex(t => string.Equals(t.SourceStockCode, sourceCode, StringComparison.OrdinalIgnoreCase));

        var conflictingIndex = templates.FindIndex(t =>
            string.Equals(t.SourceStockCode, sourceCode, StringComparison.OrdinalIgnoreCase));
        if (conflictingIndex >= 0 && conflictingIndex != existingIndex)
        {
            throw new InvalidOperationException($"'{sourceCode}' kaynak karkas stogu icin zaten bir parcalama sablonu mevcut.");
        }

        var saved = new StoredTemplate(
            existingIndex >= 0 ? templates[existingIndex].TemplateId : (requestedId ?? Guid.NewGuid().ToString("N")),
            name.Length <= 120 ? name : name[..120],
            sourceCode,
            Math.Round(request.MinExpectedYieldPercent, 2, MidpointRounding.AwayFromZero),
            Math.Round(request.MaxExpectedYieldPercent, 2, MidpointRounding.AwayFromZero),
            request.IsActive,
            string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim()[..Math.Min(request.Notes.Trim().Length, 500)],
            normalizedLines.OrderBy(l => l.SortOrder).ToArray());

        if (existingIndex >= 0)
        {
            templates[existingIndex] = saved;
        }
        else
        {
            templates.Add(saved);
        }

        await PersistStoredTemplatesAsync(templates, updatedBy, $"Et parcalama sablonu guncellendi: {saved.SourceStockCode}", cancellationToken);

        var salesPrices = await LoadSalesPricesAsync(allStockCodes, null, cancellationToken);
        var latestCosts = await LoadLatestPurchaseCostsAsync([sourceCode], cancellationToken);
        return MapTemplateDto(
            saved,
            stockNames,
            salesPrices,
            latestCosts,
            new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase),
            includeBalance: false);
    }

    public async Task<MeatBreakdownSourceSummaryDto> GetSourceSummaryAsync(
        int warehouseNo,
        string sourceStockCode,
        CancellationToken cancellationToken)
    {
        if (warehouseNo <= 0)
        {
            throw new ArgumentException("Depo numarasi sifirdan buyuk olmalidir.", nameof(warehouseNo));
        }

        var normalizedCode = NormalizeStockCode(sourceStockCode);
        if (string.IsNullOrWhiteSpace(normalizedCode))
        {
            throw new ArgumentException("Kaynak karkas stok kodu zorunludur.", nameof(sourceStockCode));
        }

        var templates = await LoadStoredTemplatesAsync(cancellationToken);
        var template = templates.FirstOrDefault(t =>
            string.Equals(t.SourceStockCode, normalizedCode, StringComparison.OrdinalIgnoreCase));

        var allStockCodes = template is not null
            ? template.Lines.Select(l => l.OutputStockCode).Append(normalizedCode).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            : [normalizedCode];

        var stockNames = await LoadStockNamesAsync(allStockCodes, cancellationToken);
        if (!stockNames.TryGetValue(normalizedCode, out var sourceStockName))
        {
            throw new KeyNotFoundException($"Kaynak stok kodu Mikro'da bulunamadi: {normalizedCode}");
        }

        var warehouseNames = await LoadWarehouseNamesAsync([warehouseNo], cancellationToken);
        var warehouseName = warehouseNames.GetValueOrDefault(warehouseNo, $"Depo {warehouseNo}");
        var balances = await LoadWarehouseStockBalancesAsync(warehouseNo, [normalizedCode], cancellationToken);
        var stockOnHand = balances.GetValueOrDefault(normalizedCode, 0m);
        var latestCosts = await LoadLatestPurchaseCostsAsync([normalizedCode], cancellationToken);
        var hasLatestCost = latestCosts.TryGetValue(normalizedCode, out var costInfo) && costInfo.UnitCost > 0m;

        MeatBreakdownTemplateDto? templateDto = null;
        if (template is not null)
        {
            var salesPrices = await LoadSalesPricesAsync(allStockCodes, warehouseNo, cancellationToken);
            templateDto = MapTemplateDto(template, stockNames, salesPrices, latestCosts, balances, includeBalance: true);
        }

        return new MeatBreakdownSourceSummaryDto(
            warehouseNo,
            warehouseName,
            normalizedCode,
            sourceStockName,
            stockOnHand,
            hasLatestCost ? costInfo!.UnitCost : 0m,
            hasLatestCost ? costInfo!.PurchaseDate : null,
            hasLatestCost ? MeatBreakdownConstants.CostSourceLastPurchase : MeatBreakdownConstants.CostSourceZeroFallback,
            templateDto);
    }

    public async Task<MeatBreakdownPreviewDto> PreviewAsync(
        MeatBreakdownPreviewRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var context = await BuildCalculationContextAsync(
            request.WarehouseNo,
            request.SourceStockCode,
            request.SourceQuantityKg,
            request.SourceUnitCostOverride,
            request.OutputLines,
            cancellationToken);

        return context.Preview;
    }

    public async Task<MeatBreakdownDocumentDetailDto> CreateAsync(
        CreateMeatBreakdownRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.RequestedByUserId is null || request.RequestedByUserId == Guid.Empty)
            throw new ArgumentException("Et parcalama kaydi icin kullanici bilgisi gereklidir.");
        request = request with { ClientRequestId = request.ClientRequestId ?? Guid.NewGuid() };
        var storedPayload = await FindStoredPayloadAsync(request.RequestedByUserId.Value, request.ClientRequestId.Value, cancellationToken);
        if (storedPayload is not null)
        {
            var stored = MobileOfflineSyncService.DeserializeRequest<CreateVirmanRequest>(storedPayload);
            if (stored.CalculationContext is null)
                return await ReplayLegacyAsync(request, stored, cancellationToken);
            var prepared = JsonSerializer.Deserialize<PreparedCalculation>(stored.CalculationContext, JsonOptions)
                ?? throw new InvalidOperationException("Kayitli et parcalama maliyet plani okunamadi.");
            if (!SameLogicalRequest(prepared.Request, request))
                throw PayloadMismatch();
            return await ExecutePreparedAsync(stored with { ClientRequestId = request.ClientRequestId }, cancellationToken);
        }

        var context = await BuildCalculationContextAsync(
            request.WarehouseNo,
            request.SourceStockCode,
            request.SourceQuantityKg,
            request.SourceUnitCostOverride,
            request.OutputLines,
            cancellationToken);

        var preview = context.Preview;
        var description = NormalizeDescription(request.Description);
        if (preview.RequiresDescriptionForLowYield && string.IsNullOrWhiteSpace(description))
        {
            throw new ArgumentException(
                $"Randiman ({preview.YieldPercent:0.##}%) beklenen alt sinirin ({preview.MinExpectedYieldPercent:0.##}%) altinda. Kaydetmek icin aciklama girmeniz zorunludur.");
        }

        var documentNo = string.IsNullOrWhiteSpace(request.DocumentNo)
            ? MeatBreakdownConstants.ProjectCodeMarker
            : request.DocumentNo.Trim()[..Math.Min(request.DocumentNo.Trim().Length, 50)];
        var effectiveDescription = string.IsNullOrWhiteSpace(description)
            ? $"ET PARCALAMA {preview.SourceStockCode} (%{preview.YieldPercent:0.#})"
            : description;

        var virmanLines = new List<CreateVirmanLineRequest>(preview.Lines.Count + 1)
        {
            new(
                preview.SourceStockCode,
                OutgoingMovementType,
                (double)preview.SourceQuantityKg,
                1,
                effectiveDescription,
                null,
                0,
                MeatBreakdownConstants.ProjectCodeMarker,
                (double)preview.SourceTotalCost)
        };

        foreach (var line in preview.Lines)
        {
            virmanLines.Add(new CreateVirmanLineRequest(
                line.OutputStockCode,
                IncomingMovementType,
                (double)line.QuantityKg,
                1,
                effectiveDescription,
                null,
                0,
                MeatBreakdownConstants.ProjectCodeMarker,
                (double)line.AllocatedTotalCost,
                line.LineCategory));
        }

        var movementDate = request.MovementDate?.Date ?? DateTime.Today;
        var preparedRequest = new CreateVirmanRequest(
            request.WarehouseNo,
            movementDate,
            request.DocumentDate?.Date ?? movementDate,
            documentNo,
            effectiveDescription,
            virmanLines,
            request.ClientRequestId,
            request.RequestedByUserId,
            request.ForceCreateNew,
            JsonSerializer.Serialize(new PreparedCalculation(
                request with { ClientRequestId = null, RequestedByUserId = null, ForceCreateNew = false }, preview), JsonOptions));
        return await ExecutePreparedAsync(preparedRequest, cancellationToken);
    }

    private async Task<MeatBreakdownDocumentDetailDto> ExecutePreparedAsync(
        CreateVirmanRequest request, CancellationToken cancellationToken)
    {
        var logicalRequest = JsonSerializer.Deserialize<PreparedCalculation>(request.CalculationContext!, JsonOptions)!.Request;
        var virmanResponse = await virmanWriteService.ExecuteAsync(request, cancellationToken, logicalRequest);
        // A recent identical request may have joined another prepared document.
        var storedPayload = await FindStoredPayloadAsync(request.RequestedByUserId!.Value, request.ClientRequestId!.Value, cancellationToken)
            ?? throw new InvalidOperationException("Kayitli et parcalama maliyet plani bulunamadi.");
        request = MobileOfflineSyncService.DeserializeRequest<CreateVirmanRequest>(storedPayload);
        var preview = JsonSerializer.Deserialize<PreparedCalculation>(request.CalculationContext!, JsonOptions)!.Preview;
        var effectiveDescription = request.Description ?? string.Empty;

        var detailLines = preview.Lines
            .Select((line, index) => new MeatBreakdownDocumentLineDto(
                index + 1,
                line.OutputStockCode,
                line.OutputStockName,
                line.LineCategory,
                line.QuantityKg,
                line.RatioPercent,
                line.AllocatedUnitCost,
                line.AllocatedTotalCost,
                effectiveDescription))
            .ToArray();

        return new MeatBreakdownDocumentDetailDto(
            virmanResponse.DocumentSerie,
            virmanResponse.DocumentOrderNo,
            virmanResponse.WarehouseNo,
            preview.WarehouseName,
            virmanResponse.MovementDate,
            virmanResponse.DocumentDate,
            virmanResponse.DocumentNo,
            effectiveDescription,
            preview.SourceStockCode,
            preview.SourceStockName,
            preview.SourceQuantityKg,
            preview.SourceUnitCost,
            preview.SourceTotalCost,
            preview.TotalOutputKg,
            preview.MainMeatOutputKg,
            preview.ByProductOutputKg,
            preview.CuttingLossKg,
            preview.YieldPercent,
            preview.MainMeatYieldPercent,
            preview.ByProductYieldPercent,
            preview.CuttingLossPercent,
            preview.IsLowYieldWarning,
            virmanResponse.WriteConnectionName,
            detailLines);
    }

    public async Task<MeatBreakdownReportDto> GetReportAsync(
        MeatBreakdownListRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var startDate = request.StartDate.Date;
        var endDate = request.EndDate.Date;
        if (endDate < startDate)
        {
            throw new ArgumentException("Bitis tarihi baslangic tarihinden once olamaz.");
        }

        var endDateExclusive = endDate.AddDays(1);
        var normalizedSourceFilter = string.IsNullOrWhiteSpace(request.SourceStockCode)
            ? null
            : NormalizeStockCode(request.SourceStockCode);

        var query = mikroDbContext.STOK_HAREKETLERIs
            .AsNoTracking()
            .Where(m =>
                m.sth_evraktip == VirmanDocumentType &&
                m.sth_cins == VirmanMovementGenre &&
                m.sth_normal_iade == NormalMovement &&
                m.sth_iptal != true &&
                m.sth_proje_kodu == MeatBreakdownConstants.ProjectCodeMarker &&
                m.sth_tarih.HasValue &&
                m.sth_tarih.Value >= startDate &&
                m.sth_tarih.Value < endDateExclusive);

        if (request.WarehouseNo.HasValue)
        {
            var wh = request.WarehouseNo.Value;
            query = query.Where(m => m.sth_cikis_depo_no == wh || m.sth_giris_depo_no == wh);
        }

        var rows = await query
            .Select(m => new MikroBreakdownMovementRow(
                m.sth_evrakno_seri ?? string.Empty,
                m.sth_evrakno_sira ?? 0,
                m.sth_satirno ?? 0,
                m.sth_tip ?? 0,
                m.sth_tarih ?? startDate,
                m.sth_belge_tarih ?? m.sth_tarih ?? startDate,
                m.sth_belge_no ?? string.Empty,
                m.sth_aciklama ?? string.Empty,
                m.sth_cikis_depo_no ?? m.sth_giris_depo_no ?? 0,
                m.sth_stok_kod ?? string.Empty,
                m.sth_miktar ?? 0d,
                m.sth_tutar ?? 0d,
                m.sth_HareketGrupKodu1))
            .ToArrayAsync(cancellationToken);

        if (rows.Length == 0)
        {
            return new MeatBreakdownReportDto(
                startDate,
                endDate,
                request.WarehouseNo,
                0, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0,
                [], [], []);
        }

        var templates = await LoadStoredTemplatesAsync(cancellationToken);
        var templateBySource = templates.ToDictionary(t => t.SourceStockCode, StringComparer.OrdinalIgnoreCase);

        var warehouseNos = rows.Select(r => r.WarehouseNo).Distinct().ToArray();
        var stockCodes = rows.Select(r => r.StockCode).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var warehouseNames = await LoadWarehouseNamesAsync(warehouseNos, cancellationToken);
        var stockNames = await LoadStockNamesAsync(stockCodes, cancellationToken);

        var items = new List<MeatBreakdownListItemDto>();
        foreach (var group in rows.GroupBy(r => new { r.DocumentSerie, r.DocumentOrderNo }))
        {
            var ordered = group.OrderBy(r => r.RowNo).ToArray();
            var outgoing = ordered.Where(r => r.MovementType == OutgoingMovementType).ToArray();
            var incoming = ordered.Where(r => r.MovementType == IncomingMovementType).ToArray();
            if (outgoing.Length == 0)
            {
                continue;
            }

            var primaryOut = outgoing[0];
            var sourceCode = NormalizeStockCode(primaryOut.StockCode);
            if (normalizedSourceFilter is not null &&
                !string.Equals(sourceCode, normalizedSourceFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var sourceQty = Math.Round((decimal)outgoing.Sum(x => x.Quantity), 3, MidpointRounding.AwayFromZero);
            var sourceTotalCost = Math.Round((decimal)outgoing.Sum(x => x.Amount), 2, MidpointRounding.AwayFromZero);
            if (sourceQty <= 0m)
            {
                continue;
            }

            var sourceUnitCost = Math.Round(sourceTotalCost / sourceQty, 4, MidpointRounding.AwayFromZero);
            templateBySource.TryGetValue(sourceCode, out var template);
            var minYield = template?.MinExpectedYieldPercent ?? DefaultMinYieldPercent;

            decimal mainMeatKg = 0m;
            decimal byProductKg = 0m;
            foreach (var inRow in incoming)
            {
                var qty = Math.Round((decimal)inRow.Quantity, 3, MidpointRounding.AwayFromZero);
                var code = NormalizeStockCode(inRow.StockCode);
                var name = stockNames.GetValueOrDefault(code, code);
                var category = ResolveStoredLineCategory(inRow.LineCategory, template, code, name);
                if (category == MeatBreakdownConstants.CategoryByProduct)
                {
                    byProductKg += qty;
                }
                else
                {
                    mainMeatKg += qty;
                }
            }

            var totalOutputKg = mainMeatKg + byProductKg;
            var cuttingLossKg = Math.Max(0m, Math.Round(sourceQty - totalOutputKg, 3, MidpointRounding.AwayFromZero));
            var yieldPercent = Math.Round((totalOutputKg / sourceQty) * 100m, 2, MidpointRounding.AwayFromZero);
            var mainMeatYieldPercent = Math.Round((mainMeatKg / sourceQty) * 100m, 2, MidpointRounding.AwayFromZero);
            var cuttingLossPercent = Math.Round((cuttingLossKg / sourceQty) * 100m, 2, MidpointRounding.AwayFromZero);

            items.Add(new MeatBreakdownListItemDto(
                primaryOut.DocumentSerie.Trim(),
                primaryOut.DocumentOrderNo,
                primaryOut.WarehouseNo,
                warehouseNames.GetValueOrDefault(primaryOut.WarehouseNo, $"Depo {primaryOut.WarehouseNo}"),
                primaryOut.MovementDate.Date,
                primaryOut.DocumentNo.Trim(),
                primaryOut.Description.Trim(),
                sourceCode,
                stockNames.GetValueOrDefault(sourceCode, sourceCode),
                sourceQty,
                sourceUnitCost,
                sourceTotalCost,
                totalOutputKg,
                mainMeatKg,
                byProductKg,
                cuttingLossKg,
                yieldPercent,
                mainMeatYieldPercent,
                cuttingLossPercent,
                incoming.Length,
                yieldPercent < minYield));
        }

        items = items
            .OrderByDescending(i => i.MovementDate)
            .ThenByDescending(i => i.DocumentOrderNo)
            .ToList();

        var totalSourceKg = items.Sum(i => i.SourceQuantityKg);
        var totalOutputKgAll = items.Sum(i => i.TotalOutputKg);
        var totalMainMeatAll = items.Sum(i => i.MainMeatOutputKg);
        var totalByProductAll = items.Sum(i => i.ByProductOutputKg);
        var totalCuttingLossAll = items.Sum(i => i.CuttingLossKg);
        var totalSourceCostAll = items.Sum(i => i.SourceTotalCost);

        var byWarehouse = items
            .GroupBy(i => new { i.WarehouseNo, i.WarehouseName })
            .Select(g =>
            {
                var whSource = g.Sum(x => x.SourceQuantityKg);
                var whOutput = g.Sum(x => x.TotalOutputKg);
                var whMain = g.Sum(x => x.MainMeatOutputKg);
                var whByProduct = g.Sum(x => x.ByProductOutputKg);
                var whLoss = g.Sum(x => x.CuttingLossKg);
                return new MeatBreakdownWarehouseYieldSummaryDto(
                    g.Key.WarehouseNo,
                    g.Key.WarehouseName,
                    g.Count(),
                    whSource,
                    whOutput,
                    whMain,
                    whByProduct,
                    whLoss,
                    whSource > 0m ? Math.Round((whOutput / whSource) * 100m, 2, MidpointRounding.AwayFromZero) : 0m,
                    whSource > 0m ? Math.Round((whMain / whSource) * 100m, 2, MidpointRounding.AwayFromZero) : 0m,
                    whSource > 0m ? Math.Round((whLoss / whSource) * 100m, 2, MidpointRounding.AwayFromZero) : 0m,
                    g.Sum(x => x.SourceTotalCost),
                    g.Count(x => x.IsLowYieldWarning));
            })
            .OrderByDescending(w => w.TotalSourceKg)
            .ToArray();

        var bySource = items
            .GroupBy(i => new { i.SourceStockCode, i.SourceStockName })
            .Select(g =>
            {
                var srcKg = g.Sum(x => x.SourceQuantityKg);
                var outKg = g.Sum(x => x.TotalOutputKg);
                var lossKg = g.Sum(x => x.CuttingLossKg);
                return new MeatBreakdownSourceYieldSummaryDto(
                    g.Key.SourceStockCode,
                    g.Key.SourceStockName,
                    g.Count(),
                    srcKg,
                    outKg,
                    lossKg,
                    srcKg > 0m ? Math.Round((outKg / srcKg) * 100m, 2, MidpointRounding.AwayFromZero) : 0m,
                    srcKg > 0m ? Math.Round((lossKg / srcKg) * 100m, 2, MidpointRounding.AwayFromZero) : 0m,
                    g.Sum(x => x.SourceTotalCost));
            })
            .OrderByDescending(s => s.TotalSourceKg)
            .ToArray();

        return new MeatBreakdownReportDto(
            startDate,
            endDate,
            request.WarehouseNo,
            items.Count,
            totalSourceKg,
            totalOutputKgAll,
            totalMainMeatAll,
            totalByProductAll,
            totalCuttingLossAll,
            totalSourceKg > 0m ? Math.Round((totalOutputKgAll / totalSourceKg) * 100m, 2, MidpointRounding.AwayFromZero) : 0m,
            totalSourceKg > 0m ? Math.Round((totalMainMeatAll / totalSourceKg) * 100m, 2, MidpointRounding.AwayFromZero) : 0m,
            totalSourceKg > 0m ? Math.Round((totalCuttingLossAll / totalSourceKg) * 100m, 2, MidpointRounding.AwayFromZero) : 0m,
            totalSourceCostAll,
            items.Count(i => i.IsLowYieldWarning),
            byWarehouse,
            bySource,
            items);
    }

    public async Task<MeatBreakdownDocumentDetailDto> GetDetailAsync(
        int warehouseNo,
        string documentSerie,
        int documentOrderNo,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(documentSerie))
        {
            throw new ArgumentException("Evrak serisi zorunludur.", nameof(documentSerie));
        }

        var normalizedSerie = documentSerie.Trim().ToUpperInvariant();
        var query = mikroDbContext.STOK_HAREKETLERIs
            .AsNoTracking()
            .Where(m =>
                m.sth_evraktip == VirmanDocumentType &&
                m.sth_cins == VirmanMovementGenre &&
                m.sth_normal_iade == NormalMovement &&
                m.sth_iptal != true &&
                m.sth_proje_kodu == MeatBreakdownConstants.ProjectCodeMarker &&
                m.sth_evrakno_seri == normalizedSerie &&
                m.sth_evrakno_sira == documentOrderNo);

        if (warehouseNo > 0)
        {
            query = query.Where(m => m.sth_cikis_depo_no == warehouseNo || m.sth_giris_depo_no == warehouseNo);
        }

        var rows = await query
            .OrderBy(m => m.sth_satirno)
            .Select(m => new MikroBreakdownMovementRow(
                m.sth_evrakno_seri ?? string.Empty,
                m.sth_evrakno_sira ?? 0,
                m.sth_satirno ?? 0,
                m.sth_tip ?? 0,
                m.sth_tarih ?? DateTime.Today,
                m.sth_belge_tarih ?? m.sth_tarih ?? DateTime.Today,
                m.sth_belge_no ?? string.Empty,
                m.sth_aciklama ?? string.Empty,
                m.sth_cikis_depo_no ?? m.sth_giris_depo_no ?? 0,
                m.sth_stok_kod ?? string.Empty,
                m.sth_miktar ?? 0d,
                m.sth_tutar ?? 0d,
                m.sth_HareketGrupKodu1))
            .ToArrayAsync(cancellationToken);

        var outgoing = rows.Where(r => r.MovementType == OutgoingMovementType).ToArray();
        if (outgoing.Length == 0)
        {
            throw new KeyNotFoundException($"Et parcalama fisi bulunamadi: {normalizedSerie}/{documentOrderNo}");
        }

        var incoming = rows.Where(r => r.MovementType == IncomingMovementType).ToArray();
        var primaryOut = outgoing[0];
        var sourceCode = NormalizeStockCode(primaryOut.StockCode);

        var templates = await LoadStoredTemplatesAsync(cancellationToken);
        var template = templates.FirstOrDefault(t => string.Equals(t.SourceStockCode, sourceCode, StringComparison.OrdinalIgnoreCase));
        var minYield = template?.MinExpectedYieldPercent ?? DefaultMinYieldPercent;

        var stockCodes = rows.Select(r => r.StockCode).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var stockNames = await LoadStockNamesAsync(stockCodes, cancellationToken);
        var warehouseNames = await LoadWarehouseNamesAsync([primaryOut.WarehouseNo], cancellationToken);

        var sourceQty = Math.Round((decimal)outgoing.Sum(x => x.Quantity), 3, MidpointRounding.AwayFromZero);
        var sourceTotalCost = Math.Round((decimal)outgoing.Sum(x => x.Amount), 2, MidpointRounding.AwayFromZero);
        var sourceUnitCost = sourceQty > 0m ? Math.Round(sourceTotalCost / sourceQty, 4, MidpointRounding.AwayFromZero) : 0m;

        decimal mainMeatKg = 0m;
        decimal byProductKg = 0m;
        var detailLines = new List<MeatBreakdownDocumentLineDto>(incoming.Length);
        foreach (var inRow in incoming)
        {
            var code = NormalizeStockCode(inRow.StockCode);
            var name = stockNames.GetValueOrDefault(code, code);
            var qty = Math.Round((decimal)inRow.Quantity, 3, MidpointRounding.AwayFromZero);
            var amount = Math.Round((decimal)inRow.Amount, 2, MidpointRounding.AwayFromZero);
            var unitCost = qty > 0m ? Math.Round(amount / qty, 4, MidpointRounding.AwayFromZero) : 0m;
            var ratio = sourceQty > 0m ? Math.Round((qty / sourceQty) * 100m, 2, MidpointRounding.AwayFromZero) : 0m;
            var category = ResolveStoredLineCategory(inRow.LineCategory, template, code, name);
            if (category == MeatBreakdownConstants.CategoryByProduct)
            {
                byProductKg += qty;
            }
            else
            {
                mainMeatKg += qty;
            }

            detailLines.Add(new MeatBreakdownDocumentLineDto(
                inRow.RowNo,
                code,
                name,
                category,
                qty,
                ratio,
                unitCost,
                amount,
                inRow.Description.Trim()));
        }

        var totalOutputKg = mainMeatKg + byProductKg;
        var cuttingLossKg = Math.Max(0m, Math.Round(sourceQty - totalOutputKg, 3, MidpointRounding.AwayFromZero));
        var yieldPercent = sourceQty > 0m ? Math.Round((totalOutputKg / sourceQty) * 100m, 2, MidpointRounding.AwayFromZero) : 0m;
        var mainMeatYieldPercent = sourceQty > 0m ? Math.Round((mainMeatKg / sourceQty) * 100m, 2, MidpointRounding.AwayFromZero) : 0m;
        var byProductYieldPercent = sourceQty > 0m ? Math.Round((byProductKg / sourceQty) * 100m, 2, MidpointRounding.AwayFromZero) : 0m;
        var cuttingLossPercent = sourceQty > 0m ? Math.Round((cuttingLossKg / sourceQty) * 100m, 2, MidpointRounding.AwayFromZero) : 0m;

        return new MeatBreakdownDocumentDetailDto(
            primaryOut.DocumentSerie.Trim(),
            primaryOut.DocumentOrderNo,
            primaryOut.WarehouseNo,
            warehouseNames.GetValueOrDefault(primaryOut.WarehouseNo, $"Depo {primaryOut.WarehouseNo}"),
            primaryOut.MovementDate.Date,
            primaryOut.DocumentDate.Date,
            primaryOut.DocumentNo.Trim(),
            primaryOut.Description.Trim(),
            sourceCode,
            stockNames.GetValueOrDefault(sourceCode, sourceCode),
            sourceQty,
            sourceUnitCost,
            sourceTotalCost,
            totalOutputKg,
            mainMeatKg,
            byProductKg,
            cuttingLossKg,
            yieldPercent,
            mainMeatYieldPercent,
            byProductYieldPercent,
            cuttingLossPercent,
            yieldPercent < minYield,
            "Mikro",
            detailLines);
    }

    private async Task<CalculationContext> BuildCalculationContextAsync(
        int warehouseNo,
        string sourceStockCode,
        decimal sourceQuantityKg,
        decimal? sourceUnitCostOverride,
        IReadOnlyCollection<MeatBreakdownInputLine> outputLines,
        CancellationToken cancellationToken)
    {
        if (warehouseNo <= 0)
        {
            throw new ArgumentException("Depo numarasi sifirdan buyuk olmalidir.", nameof(warehouseNo));
        }

        var normalizedSourceCode = NormalizeStockCode(sourceStockCode);
        if (string.IsNullOrWhiteSpace(normalizedSourceCode))
        {
            throw new ArgumentException("Kaynak karkas stok kodu zorunludur.", nameof(sourceStockCode));
        }

        var positiveLines = (outputLines ?? [])
            .Where(l => l.QuantityKg > 0m)
            .ToArray();
        if (positiveLines.Length == 0)
        {
            throw new ArgumentException("En az bir cikti urun icin sifirdan buyuk miktar girilmelidir.", nameof(outputLines));
        }

        var seenOutputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in positiveLines)
        {
            var code = NormalizeStockCode(line.OutputStockCode);
            if (string.IsNullOrWhiteSpace(code))
            {
                throw new ArgumentException("Cikti urun stok kodu bos olamaz.", nameof(outputLines));
            }

            if (string.Equals(code, normalizedSourceCode, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException($"Cikti urunu ({code}) kaynak karkas stogu ile ayni olamaz.", nameof(outputLines));
            }

            if (!seenOutputs.Add(code))
            {
                throw new ArgumentException($"'{code}' cikti urunu ayni fiste birden fazla kez girilemez.", nameof(outputLines));
            }
        }

        var templates = await LoadStoredTemplatesAsync(cancellationToken);
        var template = templates.FirstOrDefault(t =>
            string.Equals(t.SourceStockCode, normalizedSourceCode, StringComparison.OrdinalIgnoreCase));

        var allStockCodes = positiveLines
            .Select(l => NormalizeStockCode(l.OutputStockCode))
            .Append(normalizedSourceCode)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var stockNames = await LoadStockNamesAsync(allStockCodes, cancellationToken);
        var missingCodes = allStockCodes.Where(c => !stockNames.ContainsKey(c)).ToArray();
        if (missingCodes.Length > 0)
        {
            throw new ArgumentException($"Mikro'da bulunamayan stok kodlari: {string.Join(", ", missingCodes)}");
        }

        var warehouseNames = await LoadWarehouseNamesAsync([warehouseNo], cancellationToken);
        var warehouseName = warehouseNames.GetValueOrDefault(warehouseNo, $"Depo {warehouseNo}");
        var balances = await LoadWarehouseStockBalancesAsync(warehouseNo, [normalizedSourceCode], cancellationToken);
        var stockOnHand = balances.GetValueOrDefault(normalizedSourceCode, 0m);
        var salesPrices = await LoadSalesPricesAsync(allStockCodes, warehouseNo, cancellationToken);

        decimal unitCost;
        string costSource;
        if (sourceUnitCostOverride.HasValue && sourceUnitCostOverride.Value >= 0m)
        {
            unitCost = sourceUnitCostOverride.Value;
            costSource = MeatBreakdownConstants.CostSourceManualOverride;
        }
        else
        {
            var latestCosts = await LoadLatestPurchaseCostsAsync([normalizedSourceCode], cancellationToken);
            if (latestCosts.TryGetValue(normalizedSourceCode, out var costInfo) && costInfo.UnitCost > 0m)
            {
                unitCost = costInfo.UnitCost;
                costSource = MeatBreakdownConstants.CostSourceLastPurchase;
            }
            else
            {
                unitCost = 0m;
                costSource = MeatBreakdownConstants.CostSourceZeroFallback;
            }
        }

        var allocationInputs = positiveLines
            .Select(line =>
            {
                var code = NormalizeStockCode(line.OutputStockCode);
                var name = stockNames[code];
                var category = !string.IsNullOrWhiteSpace(line.LineCategory)
                    ? MeatBreakdownConstants.NormalizeCategory(line.LineCategory)
                    : ResolveLineCategory(template, code, name);
                var salesPrice = line.SalesUnitPriceOverride.HasValue && line.SalesUnitPriceOverride.Value >= 0m
                    ? line.SalesUnitPriceOverride.Value
                    : salesPrices.GetValueOrDefault(code, 0m);
                return new MeatBreakdownAllocationInputLine(code, name, category, line.QuantityKg, salesPrice);
            })
            .ToArray();

        var allocation = MeatBreakdownCostAllocator.Calculate(sourceQuantityKg, unitCost, allocationInputs);
        var minExpectedYield = template?.MinExpectedYieldPercent ?? DefaultMinYieldPercent;
        var isLowYieldWarning = allocation.YieldPercent < minExpectedYield;
        var isInsufficientStock = stockOnHand < allocation.SourceQuantityKg;

        var preview = new MeatBreakdownPreviewDto(
            warehouseNo,
            warehouseName,
            normalizedSourceCode,
            stockNames[normalizedSourceCode],
            stockOnHand,
            allocation.SourceQuantityKg,
            allocation.SourceUnitCost,
            costSource,
            allocation.AllocationMethod,
            allocation.SourceTotalCost,
            allocation.TotalOutputKg,
            allocation.MainMeatOutputKg,
            allocation.ByProductOutputKg,
            allocation.CuttingLossKg,
            allocation.YieldPercent,
            allocation.MainMeatYieldPercent,
            allocation.ByProductYieldPercent,
            allocation.CuttingLossPercent,
            allocation.TotalSalesValue,
            allocation.EstimatedGrossProfit,
            allocation.EstimatedGrossMarginPercent,
            minExpectedYield,
            isLowYieldWarning,
            isLowYieldWarning,
            isInsufficientStock,
            allocation.Lines);

        return new CalculationContext(preview);
    }

    private async Task<List<StoredTemplate>> LoadStoredTemplatesAsync(CancellationToken cancellationToken)
    {
        var setting = await authDbContext.ApiRuntimeSettings
            .AsNoTracking()
            .SingleOrDefaultAsync(
                s => s.SectionName == MeatBreakdownConstants.RuntimeSettingSectionName && s.IsActive,
                cancellationToken);

        if (setting is not null && !string.IsNullOrWhiteSpace(setting.ValueJson))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<List<StoredTemplate>>(setting.ValueJson, JsonOptions);
                if (parsed is { Count: > 0 })
                {
                    return parsed;
                }
            }
            catch (JsonException)
            {
                // Fall back to default starter templates if JSON is corrupted.
            }
        }

        return CreateDefaultStarterTemplates();
    }

    private async Task PersistStoredTemplatesAsync(
        IReadOnlyCollection<StoredTemplate> templates,
        string updatedBy,
        string changeReason,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(templates, JsonOptions);
        var nowUtc = DateTime.UtcNow;
        var existing = await authDbContext.ApiRuntimeSettings
            .SingleOrDefaultAsync(
                s => s.SectionName == MeatBreakdownConstants.RuntimeSettingSectionName,
                cancellationToken);

        if (existing is null)
        {
            authDbContext.ApiRuntimeSettings.Add(new ApiRuntimeSetting(
                MeatBreakdownConstants.RuntimeSettingSectionName,
                json,
                updatedBy,
                changeReason,
                nowUtc));
        }
        else
        {
            existing.Update(json, updatedBy, changeReason, nowUtc, expectedVersion: null);
        }

        await authDbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<Dictionary<string, string>> LoadStockNamesAsync(
        IReadOnlyCollection<string> stockCodes,
        CancellationToken cancellationToken)
    {
        if (stockCodes.Count == 0)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        var rows = await mikroDbContext.STOKLARs
            .AsNoTracking()
            .Where(s => s.sto_kod != null && stockCodes.Contains(s.sto_kod))
            .Select(s => new { Code = s.sto_kod!, Name = s.sto_isim ?? s.sto_kod! })
            .ToArrayAsync(cancellationToken);

        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            var code = NormalizeStockCode(row.Code);
            dict[code] = row.Name.Trim();
        }

        return dict;
    }

    private async Task<Dictionary<int, string>> LoadWarehouseNamesAsync(
        IReadOnlyCollection<int> warehouseNos,
        CancellationToken cancellationToken)
    {
        if (warehouseNos.Count == 0)
        {
            return [];
        }

        var rows = await mikroDbContext.DEPOLARs
            .AsNoTracking()
            .Where(d => d.dep_no.HasValue && warehouseNos.Contains(d.dep_no.Value))
            .Select(d => new { No = d.dep_no!.Value, Name = d.dep_adi ?? string.Empty })
            .ToArrayAsync(cancellationToken);

        return rows.ToDictionary(r => r.No, r => string.IsNullOrWhiteSpace(r.Name) ? $"Depo {r.No}" : r.Name.Trim());
    }

    private async Task<Dictionary<string, decimal>> LoadSalesPricesAsync(
        IReadOnlyCollection<string> stockCodes,
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        if (stockCodes.Count == 0)
        {
            return new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        }

        var rows = await mikroDbContext.STOK_SATIS_FIYAT_LISTELERIs
            .AsNoTracking()
            .Where(f =>
                f.sfiyat_stokkod != null &&
                stockCodes.Contains(f.sfiyat_stokkod) &&
                f.sfiyat_listesirano == 1 &&
                f.sfiyat_birim_pntr == 1 &&
                (f.sfiyat_odemeplan ?? 0) == 0 &&
                ((f.sfiyat_deposirano ?? 0) == 0 || (warehouseNo.HasValue && f.sfiyat_deposirano == warehouseNo.Value)) &&
                f.sfiyat_iptal != true &&
                f.sfiyat_fiyati.HasValue &&
                f.sfiyat_fiyati.Value > 0d)
            .Select(f => new
            {
                Code = f.sfiyat_stokkod!,
                Price = f.sfiyat_fiyati!.Value,
                WarehouseNo = f.sfiyat_deposirano ?? 0,
                Updated = f.sfiyat_lastup_date ?? f.sfiyat_create_date,
                Id = f.sfiyat_Guid
            })
            .ToArrayAsync(cancellationToken);

        var dict = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in rows.GroupBy(r => NormalizeStockCode(r.Code), StringComparer.OrdinalIgnoreCase))
        {
            var latest = group.OrderByDescending(x => warehouseNo.HasValue && x.WarehouseNo == warehouseNo.Value)
                .ThenByDescending(x => x.Updated).ThenByDescending(x => x.Id).First();
            dict[group.Key] = Math.Round((decimal)latest.Price, 4, MidpointRounding.AwayFromZero);
        }

        return dict;
    }

    private async Task<Dictionary<string, LatestPurchaseCostInfo>> LoadLatestPurchaseCostsAsync(
        IReadOnlyCollection<string> stockCodes,
        CancellationToken cancellationToken)
    {
        if (stockCodes.Count == 0)
        {
            return new Dictionary<string, LatestPurchaseCostInfo>(StringComparer.OrdinalIgnoreCase);
        }

        var lookbackStart = DateTime.Today.AddMonths(-6);
        var rows = await mikroDbContext.STOK_HAREKETLERIs
            .AsNoTracking()
            .Where(m =>
                m.sth_stok_kod != null &&
                stockCodes.Contains(m.sth_stok_kod) &&
                m.sth_tarih.HasValue &&
                m.sth_tarih.Value >= lookbackStart &&
                (m.sth_evraktip == PurchaseInvoiceDocumentType || m.sth_evraktip == PurchaseReceiptDocumentType) &&
                m.sth_tip == IncomingMovementType &&
                (m.sth_normal_iade ?? 0) == NormalMovement &&
                m.sth_iptal != true &&
                m.sth_miktar.HasValue &&
                m.sth_miktar.Value > 0d &&
                m.sth_tutar.HasValue &&
                m.sth_tutar.Value > 0d)
            .Select(m => new
            {
                Code = m.sth_stok_kod!,
                Date = m.sth_tarih!.Value,
                Created = m.sth_create_date,
                Qty = m.sth_miktar!.Value,
                Amount = m.sth_tutar!.Value - (m.sth_iskonto1 ?? 0d) - (m.sth_iskonto2 ?? 0d) -
                    (m.sth_iskonto3 ?? 0d) - (m.sth_iskonto4 ?? 0d) - (m.sth_iskonto5 ?? 0d) - (m.sth_iskonto6 ?? 0d)
            })
            .ToArrayAsync(cancellationToken);

        var dict = new Dictionary<string, LatestPurchaseCostInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in rows.GroupBy(r => NormalizeStockCode(r.Code), StringComparer.OrdinalIgnoreCase))
        {
            var latest = group.OrderByDescending(x => x.Date).ThenByDescending(x => x.Created).First();
            var unitCost = Math.Max(0m, Math.Round((decimal)(latest.Amount / latest.Qty), 4, MidpointRounding.AwayFromZero));
            dict[group.Key] = new LatestPurchaseCostInfo(unitCost, latest.Date.Date);
        }

        return dict;
    }

    private async Task<Dictionary<string, decimal>> LoadWarehouseStockBalancesAsync(
        int warehouseNo,
        IReadOnlyCollection<string> stockCodes,
        CancellationToken cancellationToken)
    {
        if (stockCodes.Count == 0)
        {
            return new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        }

        var rows = await mikroDbContext.STOK_HAREKETLERI_OZETs
            .AsNoTracking()
            .Where(o =>
                o.sho_Depo == warehouseNo &&
                o.sho_StokKodu != null &&
                stockCodes.Contains(o.sho_StokKodu))
            .GroupBy(o => o.sho_StokKodu!)
            .Select(g => new
            {
                Code = g.Key,
                Balance = g.Sum(x =>
                    (x.sho_GirisNormal ?? 0d) +
                    (x.sho_CikisIade ?? 0d) -
                    (x.sho_CikisNormal ?? 0d) -
                    (x.sho_GirisIade ?? 0d))
            })
            .ToArrayAsync(cancellationToken);

        var dict = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            dict[NormalizeStockCode(row.Code)] = Math.Round((decimal)row.Balance, 3, MidpointRounding.AwayFromZero);
        }

        return dict;
    }

    private static MeatBreakdownTemplateDto MapTemplateDto(
        StoredTemplate template,
        IReadOnlyDictionary<string, string> stockNames,
        IReadOnlyDictionary<string, decimal> salesPrices,
        IReadOnlyDictionary<string, LatestPurchaseCostInfo> latestCosts,
        IReadOnlyDictionary<string, decimal> stockBalances,
        bool includeBalance)
    {
        var hasCost = latestCosts.TryGetValue(template.SourceStockCode, out var costInfo);
        var lineDtos = template.Lines
            .OrderBy(l => l.SortOrder)
            .Select(l => new MeatBreakdownTemplateLineDto(
                l.OutputStockCode,
                stockNames.GetValueOrDefault(l.OutputStockCode, l.OutputStockCode),
                MeatBreakdownConstants.NormalizeCategory(l.LineCategory),
                l.ExpectedRatioPercent,
                salesPrices.GetValueOrDefault(l.OutputStockCode, 0m),
                l.SortOrder,
                l.IsActive))
            .ToArray();

        return new MeatBreakdownTemplateDto(
            template.TemplateId,
            template.Name,
            template.SourceStockCode,
            stockNames.GetValueOrDefault(template.SourceStockCode, template.SourceStockCode),
            template.MinExpectedYieldPercent,
            template.MaxExpectedYieldPercent,
            template.IsActive,
            template.Notes,
            includeBalance ? stockBalances.GetValueOrDefault(template.SourceStockCode, 0m) : null,
            hasCost ? costInfo!.UnitCost : null,
            hasCost ? costInfo!.PurchaseDate : null,
            lineDtos);
    }

    private static string ResolveLineCategory(StoredTemplate? template, string stockCode, string stockName)
    {
        var line = template?.Lines.FirstOrDefault(l =>
            string.Equals(l.OutputStockCode, stockCode, StringComparison.OrdinalIgnoreCase));
        if (line is not null)
        {
            return MeatBreakdownConstants.NormalizeCategory(line.LineCategory);
        }

        if (stockName.Contains("KEMİK", StringComparison.OrdinalIgnoreCase) ||
            stockName.Contains("KEMIK", StringComparison.OrdinalIgnoreCase) ||
            stockName.Contains("YAĞ", StringComparison.OrdinalIgnoreCase) ||
            stockName.Contains("YAG", StringComparison.OrdinalIgnoreCase))
        {
            return MeatBreakdownConstants.CategoryByProduct;
        }

        return MeatBreakdownConstants.CategoryMainMeat;
    }

    private static string ResolveStoredLineCategory(string? category, StoredTemplate? template, string stockCode, string stockName) =>
        category is MeatBreakdownConstants.CategoryMainMeat or MeatBreakdownConstants.CategoryByProduct
            ? category : ResolveLineCategory(template, stockCode, stockName);

    private static bool SameLogicalRequest(CreateMeatBreakdownRequest first, CreateMeatBreakdownRequest second) =>
        JsonSerializer.Serialize(first with { ClientRequestId = null, RequestedByUserId = null, ForceCreateNew = false }, JsonOptions) ==
        JsonSerializer.Serialize(second with { ClientRequestId = null, RequestedByUserId = null, ForceCreateNew = false }, JsonOptions);

    private static OperationConflictException PayloadMismatch() => new(
        OperationConflictErrorCodes.ClientRequestPayloadMismatch,
        "Ayni istek kimligi farkli et parcalama bilgileriyle kullanilamaz. Ilk kayitli istekle devam edin.", false);

    private Task<string?> FindStoredPayloadAsync(Guid userId, Guid requestId, CancellationToken cancellationToken) =>
        authDbContext.MobileOfflineSyncRequests.AsNoTracking()
            .Where(row => row.OperationCode == VirmanOperationCode && row.RequestedByUserId == userId &&
                row.ClientRequestId == requestId.ToString("D"))
            .Select(row => row.RequestPayload).SingleOrDefaultAsync(cancellationToken);

    private async Task<MeatBreakdownDocumentDetailDto> ReplayLegacyAsync(
        CreateMeatBreakdownRequest request, CreateVirmanRequest stored, CancellationToken cancellationToken)
    {
        var source = stored.Lines.Where(line => line.MovementType == OutgoingMovementType).ToArray();
        var outputs = stored.Lines.Where(line => line.MovementType == IncomingMovementType).ToArray();
        if (stored.WarehouseNo != request.WarehouseNo || source.Length != 1 || source[0].Quantity <= 0d ||
            stored.Lines.Any(line => line.ProjectCode != MeatBreakdownConstants.ProjectCodeMarker) ||
            NormalizeStockCode(source[0].StockCode) != NormalizeStockCode(request.SourceStockCode) ||
            Math.Abs((decimal)source[0].Quantity - request.SourceQuantityKg) > 0.000001m ||
            outputs.Length != request.OutputLines.Count ||
            request.OutputLines.Any(line => !outputs.Any(saved =>
                NormalizeStockCode(saved.StockCode) == NormalizeStockCode(line.OutputStockCode) &&
                Math.Abs((decimal)saved.Quantity - line.QuantityKg) <= 0.000001m)) ||
            (request.MovementDate.HasValue && request.MovementDate.Value.Date != stored.MovementDate?.Date) ||
            (request.DocumentDate.HasValue && request.DocumentDate.Value.Date != stored.DocumentDate?.Date) ||
            (!string.IsNullOrWhiteSpace(request.DocumentNo) && request.DocumentNo.Trim() != stored.DocumentNo) ||
            (!string.IsNullOrWhiteSpace(request.Description) && NormalizeDescription(request.Description) != stored.Description) ||
            (request.SourceUnitCostOverride.HasValue && Math.Abs(request.SourceUnitCostOverride.Value -
                (decimal)(source[0].Amount / source[0].Quantity)) > 0.0001m))
            throw PayloadMismatch();
        if (request.OutputLines.Any(line => line.SalesUnitPriceOverride.HasValue))
            throw new OperationConflictException("MEAT_BREAKDOWN_PREPARED_PLAN_MISSING",
                "Eski kayitta ilk satis fiyati plani bulunmuyor. Yeni evrak olusturmayin; kayitli virmanin durumunu kontrol edin.", false);

        var response = await virmanWriteService.ExecuteAsync(stored with { ClientRequestId = request.ClientRequestId }, cancellationToken);
        return await GetDetailAsync(response.WarehouseNo, response.DocumentSerie, response.DocumentOrderNo, cancellationToken);
    }

    private static List<StoredTemplate> CreateDefaultStarterTemplates() =>
    [
        new StoredTemplate(
            "dana-karkas",
            "Dana Karkas Parçalama",
            "078750",
            DefaultMinYieldPercent,
            DefaultMaxYieldPercent,
            true,
            "Standart dana karkas parcalama sablonu (Tek virman + NRV maliyet dagitimi).",
            [
                new("016955", MeatBreakdownConstants.CategoryMainMeat, 5m, 10, true),
                new("069037", MeatBreakdownConstants.CategoryMainMeat, 6m, 20, true),
                new("015636", MeatBreakdownConstants.CategoryMainMeat, 8m, 30, true),
                new("017808", MeatBreakdownConstants.CategoryMainMeat, 5m, 40, true),
                new("017023", MeatBreakdownConstants.CategoryMainMeat, 6m, 50, true),
                new("015614", MeatBreakdownConstants.CategoryMainMeat, 20m, 60, true),
                new("023551", MeatBreakdownConstants.CategoryMainMeat, 5m, 70, true),
                new("015792", MeatBreakdownConstants.CategoryMainMeat, 12m, 80, true),
                new("015734", MeatBreakdownConstants.CategoryMainMeat, 13m, 90, true),
                new("044143", MeatBreakdownConstants.CategoryByProduct, 12m, 100, true),
                new("074517", MeatBreakdownConstants.CategoryByProduct, 3m, 110, true),
                new("049855", MeatBreakdownConstants.CategoryByProduct, 2m, 120, true)
            ]),
        new StoredTemplate(
            "kuzu-karkas",
            "Kuzu Karkas Parçalama",
            "030612",
            DefaultMinYieldPercent,
            DefaultMaxYieldPercent,
            true,
            "Standart kuzu karkas parcalama sablonu (Tek virman + NRV maliyet dagitimi).",
            [
                new("016361", MeatBreakdownConstants.CategoryMainMeat, 12m, 10, true),
                new("017024", MeatBreakdownConstants.CategoryMainMeat, 15m, 20, true),
                new("015702", MeatBreakdownConstants.CategoryMainMeat, 10m, 30, true),
                new("016862", MeatBreakdownConstants.CategoryMainMeat, 20m, 40, true),
                new("016326", MeatBreakdownConstants.CategoryMainMeat, 15m, 50, true),
                new("017568", MeatBreakdownConstants.CategoryMainMeat, 12m, 60, true),
                new("016833", MeatBreakdownConstants.CategoryMainMeat, 6m, 70, true),
                new("016794", MeatBreakdownConstants.CategoryMainMeat, 5m, 80, true),
                new("017564", MeatBreakdownConstants.CategoryMainMeat, 3m, 90, true)
            ])
    ];

    private static string NormalizeStockCode(string? code) =>
        string.IsNullOrWhiteSpace(code) ? string.Empty : code.Trim().ToUpperInvariant();

    private static string NormalizeDescription(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= 50 ? trimmed : trimmed[..50];
    }

    private sealed record StoredTemplate(
        string TemplateId,
        string Name,
        string SourceStockCode,
        decimal MinExpectedYieldPercent,
        decimal MaxExpectedYieldPercent,
        bool IsActive,
        string? Notes,
        StoredTemplateLine[] Lines);

    private sealed record StoredTemplateLine(
        string OutputStockCode,
        string LineCategory,
        decimal? ExpectedRatioPercent,
        int SortOrder,
        bool IsActive);

    private sealed record LatestPurchaseCostInfo(decimal UnitCost, DateTime PurchaseDate);

    private sealed record CalculationContext(MeatBreakdownPreviewDto Preview);

    private sealed record PreparedCalculation(CreateMeatBreakdownRequest Request, MeatBreakdownPreviewDto Preview);

    private sealed record MikroBreakdownMovementRow(
        string DocumentSerie,
        int DocumentOrderNo,
        int RowNo,
        byte MovementType,
        DateTime MovementDate,
        DateTime DocumentDate,
        string DocumentNo,
        string Description,
        int WarehouseNo,
        string StockCode,
        double Quantity,
        double Amount,
        string? LineCategory);
}
