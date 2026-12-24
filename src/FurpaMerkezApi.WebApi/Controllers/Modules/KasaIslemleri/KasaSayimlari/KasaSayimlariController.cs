using System.ComponentModel.DataAnnotations;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaSayimlari;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaSayimlari.Commands;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaSayimlari.Files;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaSayimlari.Lookups;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaSayimlari.Queries;
using FurpaMerkezApi.Application.Modules.OperasyonIslemleri.BelgeAkisTakibi;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.WebApi.Controllers.Modules.Common;
using FurpaMerkezApi.WebApi.Extensions;
using FurpaMerkezApi.WebApi.Filters;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FurpaMerkezApi.WebApi.Controllers.Modules.KasaIslemleri.KasaSayimlari;

[ApiController]
[Route("api/kasa-islemleri/kasa-sayimlari")]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
public sealed class KasaSayimlariController(
    ICashSummaryQueriesUseCase cashSummaryQueriesUseCase,
    ICashSummaryLookupsUseCase cashSummaryLookupsUseCase,
    ICashSummaryCommandsUseCase cashSummaryCommandsUseCase,
    IGetCashSummaryZReportTotalUseCase getCashSummaryZReportTotalUseCase,
    IDocumentFlowService documentFlowService)
    : ModuleMenuControllerBase(ModuleCode, ModuleName, MenuCode, MenuName)
{
    private const string ModuleCode = "kasa-islemleri";
    private const string ModuleName = "KasaIslemleri";
    private const string MenuCode = "kasa-sayimlari";
    private const string MenuName = "KasaSayimlari";
    private const string ListPolicy = "kasa-islemleri.kasa-sayimlari.list";
    private const string DetailPolicy = "kasa-islemleri.kasa-sayimlari.detail";
    private const string UpdatePolicy = "kasa-islemleri.kasa-sayimlari.update";
    private const string DeletePolicy = "kasa-islemleri.kasa-sayimlari.delete";
    private const string EntryListPolicy = "kasa-islemleri.icmal-kaydi-girisi.list";
    private const string EntryCreatePolicy = "kasa-islemleri.icmal-kaydi-girisi.create";

    [HttpGet]
    [Authorize(Policy = ListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<CashSummaryListItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<CashSummaryListItemDto>>> List(
        [FromQuery] CashSummaryDateHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.ResolveWarehouseScopeForPolicy(request.WarehouseNo, ListPolicy);
        var response = await cashSummaryQueriesUseCase.ListAsync(
            new CashSummaryDateRequest(
                request.DateToGet!.Value,
                warehouseNo),
            cancellationToken);

        return Ok(response);
    }

    [HttpGet("rapor")]
    [Authorize(Policy = ListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<CashSummaryReportItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<CashSummaryReportItemDto>>> Report(
        [FromQuery] CashSummaryDateHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.ResolveWarehouseScopeForPolicy(request.WarehouseNo, ListPolicy);
        var response = await cashSummaryQueriesUseCase.GetReportAsync(
            new CashSummaryDateRequest(
                request.DateToGet!.Value,
                warehouseNo),
            cancellationToken);

        return Ok(response);
    }

    [HttpGet("{documentSerie}/{documentOrderNo:int}")]
    [Authorize(Policy = DetailPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<CashSummaryDetailItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyCollection<CashSummaryDetailItemDto>>> Detail(
        string documentSerie,
        int documentOrderNo,
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken) =>
        await DetailInternal(documentSerie, documentOrderNo, warehouseNo, cancellationToken);

    [HttpGet("{documentSerie}/{documentOrderNo:int}/detaylar")]
    [Authorize(Policy = DetailPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<CashSummaryDetailItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyCollection<CashSummaryDetailItemDto>>> DetailLines(
        string documentSerie,
        int documentOrderNo,
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken) =>
        await DetailInternal(documentSerie, documentOrderNo, warehouseNo, cancellationToken);

    [HttpGet("{documentSerie}/{documentOrderNo:int}/z-rapor-toplam")]
    [Authorize(Policy = DetailPolicy)]
    [ProducesResponseType(typeof(CashSummaryZReportTotalDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CashSummaryZReportTotalDto>> DocumentZReportTotal(
        string documentSerie,
        int documentOrderNo,
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken)
    {
        var resolvedWarehouseNo = ResolveDocumentWarehouseNo(warehouseNo, documentSerie, DetailPolicy);
        var response = await cashSummaryQueriesUseCase.GetZReportTotalAsync(
            new CashSummaryDocumentRequest(
                resolvedWarehouseNo,
                documentSerie,
                documentOrderNo),
            cancellationToken);

        return response is null
            ? NotFound()
            : Ok(response);
    }

    [HttpGet("{documentSerie}/{documentOrderNo:int}/banknot-hareketleri")]
    [Authorize(Policy = DetailPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<BanknoteMovementItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<BanknoteMovementItemDto>>> BanknoteMovements(
        string documentSerie,
        int documentOrderNo,
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken)
    {
        var resolvedWarehouseNo = ResolveDocumentWarehouseNo(warehouseNo, documentSerie, DetailPolicy);
        var response = await cashSummaryQueriesUseCase.GetBanknoteMovementsAsync(
            new CashSummaryDocumentRequest(
                resolvedWarehouseNo,
                documentSerie,
                documentOrderNo),
            cancellationToken);

        return Ok(response);
    }

    [HttpGet("{documentSerie}/{documentOrderNo:int}/hediye-ceki-hareketleri")]
    [Authorize(Policy = DetailPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<GiftCheckMovementItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<GiftCheckMovementItemDto>>> GiftCheckMovements(
        string documentSerie,
        int documentOrderNo,
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken)
    {
        var resolvedWarehouseNo = ResolveDocumentWarehouseNo(warehouseNo, documentSerie, DetailPolicy);
        var response = await cashSummaryQueriesUseCase.GetGiftCheckMovementsAsync(
            new CashSummaryDocumentRequest(
                resolvedWarehouseNo,
                documentSerie,
                documentOrderNo),
            cancellationToken);

        return Ok(response);
    }

    [HttpGet("kasiyerler/ikili")]
    [Authorize(Policy = EntryListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<CashierItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<CashierItemDto>>> GetCashierAndManager(
        [FromQuery] CashierPairHttpRequest request,
        CancellationToken cancellationToken)
    {
        var response = await cashSummaryLookupsUseCase.GetCashierAndManagerAsync(
            new CashierPairRequest(
                request.CashierCode!.Value,
                request.ManagerCode!.Value),
            cancellationToken);

        return Ok(response);
    }

    [HttpGet("kasalar")]
    [Authorize(Policy = EntryListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<CashRegistryItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<CashRegistryItemDto>>> GetCashRegistries(
        [FromQuery] CashRegistryHttpRequest request,
        CancellationToken cancellationToken)
    {
        var branchNo = User.ResolveWarehouseNoForPolicy(request.BranchNo, EntryListPolicy);
        var response = await cashSummaryLookupsUseCase.GetCashRegistriesAsync(
            new CashRegistryRequest(branchNo),
            cancellationToken);

        return Ok(response);
    }

    [HttpGet("kasa-detayi")]
    [Authorize(Policy = EntryListPolicy)]
    [ProducesResponseType(typeof(CashRegisterDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CashRegisterDetailDto>> GetCashRegisterDetail(
        [FromQuery] CashRegisterLookupHttpRequest request,
        CancellationToken cancellationToken)
    {
        var response = await cashSummaryLookupsUseCase.GetCashRegisterDetailAsync(
            new CashRegisterLookupRequest(
                request.CashNo,
                request.CashRegisterNo,
                User.ResolveWarehouseNoForPolicy(request.BranchNo, EntryListPolicy)),
            cancellationToken);

        if (response is null)
        {
            throw new KeyNotFoundException("Cash register detail was not found.");
        }

        return Ok(response);
    }

    [HttpGet("kasiyerler")]
    [Authorize(Policy = EntryListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<CashierSearchItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<CashierSearchItemDto>>> SearchCashiers(
        [FromQuery] CashierSearchHttpRequest request,
        CancellationToken cancellationToken)
    {
        var response = await cashSummaryLookupsUseCase.SearchCashiersAsync(
            new CashierSearchRequest(request.FilterString!),
            cancellationToken);

        return Ok(response);
    }

    [HttpGet("banknot-tipleri")]
    [Authorize(Policy = EntryListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<BanknoteTypeItemDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<BanknoteTypeItemDto>>> BanknoteTypes(
        CancellationToken cancellationToken) =>
        Ok(await cashSummaryLookupsUseCase.ListBanknoteTypesAsync(cancellationToken));

    [HttpGet("hediye-ceki-tipleri")]
    [Authorize(Policy = EntryListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<GiftCheckTypeItemDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<GiftCheckTypeItemDto>>> GiftCheckTypes(
        CancellationToken cancellationToken) =>
        Ok(await cashSummaryLookupsUseCase.ListGiftCheckTypesAsync(cancellationToken));

    [HttpGet("odeme-tipleri/banka")]
    [Authorize(Policy = EntryListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<PaymentTypeItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<PaymentTypeItemDto>>> BankPaymentTypes(
        [FromQuery] BankPaymentTypeHttpRequest request,
        CancellationToken cancellationToken)
    {
        var response = await cashSummaryLookupsUseCase.ListBankPaymentTypesAsync(
            new BankPaymentTypeRequest(
                request.CashRegisterNo,
                User.ResolveWarehouseNoForPolicy(request.BranchNo, EntryListPolicy),
                request.CashNo),
            cancellationToken);

        return Ok(response);
    }

    [HttpGet("odeme-tipleri/yemek-ceki")]
    [Authorize(Policy = EntryListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<PaymentTypeItemDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<PaymentTypeItemDto>>> FoodCheckPaymentTypes(
        CancellationToken cancellationToken) =>
        Ok(await cashSummaryLookupsUseCase.ListFoodCheckPaymentTypesAsync(cancellationToken));

    [HttpGet("odeme-tipleri/online")]
    [Authorize(Policy = EntryListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<PaymentTypeItemDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<PaymentTypeItemDto>>> OnlinePaymentTypes(
        CancellationToken cancellationToken) =>
        Ok(await cashSummaryLookupsUseCase.ListOnlineSalesPaymentTypesAsync(cancellationToken));

    [HttpGet("odeme-tipleri/masraf-pusulasi")]
    [Authorize(Policy = EntryListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<PaymentTypeItemDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<PaymentTypeItemDto>>> ExpenseCompassPaymentTypes(
        CancellationToken cancellationToken) =>
        Ok(await cashSummaryLookupsUseCase.ListExpenseCompassPaymentTypesAsync(cancellationToken));

    [HttpGet("odeme-tipleri/magaza-masrafi")]
    [Authorize(Policy = EntryListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<PaymentTypeItemDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<PaymentTypeItemDto>>> StoreExpensePaymentTypes(
        CancellationToken cancellationToken) =>
        Ok(await cashSummaryLookupsUseCase.ListStoreExpensePaymentTypesAsync(cancellationToken));

    [HttpGet("online-kasa-detaylari")]
    [Authorize(Policy = EntryListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<CashRegisterDetailDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<CashRegisterDetailDto>>> OnlineCashRegisters(
        CancellationToken cancellationToken) =>
        Ok(await cashSummaryLookupsUseCase.ListOnlineCashRegistersAsync(cancellationToken));

    [HttpGet("z-rapor-toplam")]
    [Authorize(Policy = EntryListPolicy)]
    [ProducesResponseType(typeof(double), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<double>> GetZReportTotal(
        [FromQuery] ZReportValueHttpRequest request,
        CancellationToken cancellationToken)
    {
        var resolvedWarehouseNo = ResolveDocumentWarehouseNo(request.WarehouseNo, request.DocumentSerie, EntryListPolicy);
        var response = await getCashSummaryZReportTotalUseCase.ExecuteAsync(
            new ZReportValueRequest(
                resolvedWarehouseNo,
                request.DocumentSerie,
                request.ZReportNo!.Value,
                request.CashNo!.Value),
            cancellationToken);

        return Ok(response);
    }

    [HttpPost]
    [Authorize(Policy = EntryCreatePolicy)]
    [ProducesResponseType(typeof(CreateCashSummaryResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<CreateCashSummaryResponse>> Create(
        [FromBody] CreateCashSummaryHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = ResolveCreateWarehouseNo(request.WarehouseNo);
        var response = await cashSummaryCommandsUseCase.CreateAsync(
            new CreateCashSummaryRequest(
                warehouseNo,
                request.CashNo!.Value,
                request.CashRegisterNo,
                request.ZReportNo!.Value,
                request.CashierNo!.Value,
                request.ManagerNo!.Value,
                request.ZTotalValue,
                request.Total,
                request.SummaryDate!.Value,
                request.GiftCheckMovements
                    .Select(line => new CreateCashSummaryGiftCheckLineRequest(
                        line.GiftCheckType!.Value,
                        line.Quantity!.Value,
                        line.Total,
                        line.Value))
                    .ToArray(),
                request.BanknoteMovements
                    .Select(line => new CreateCashSummaryBanknoteLineRequest(
                        line.BanknoteType!.Value,
                        line.Quantity!.Value,
                        line.Total,
                        line.Value))
                    .ToArray(),
                request.PaymentTypes
                    .Select(line => new CreateCashSummaryPaymentLineRequest(
                        line.PaymentName!,
                        line.PaymentTypeNo!.Value,
                        line.AccountCode ?? string.Empty,
                        line.TerminalId ?? string.Empty,
                        line.SlipNumber ?? 0,
                        line.AmountValue))
                    .ToArray(),
                request.StoreExpenses
                    .Select(line => new CreateCashSummaryStoreExpenseLineRequest(
                        line.StoreExpensesType!.Value,
                        line.Description ?? string.Empty,
                        line.AmountValue))
                    .ToArray(),
                request.ReportNo),
            cancellationToken);

        await documentFlowService.RecordAsync(
            new RecordDocumentFlowRequest(
                DocumentFlowKeys.Create(
                    DocumentFlowType.CashSummary,
                    response.WarehouseNo,
                    response.DocumentSerie,
                    response.DocumentOrderNo),
                DocumentFlowType.CashSummary,
                response.WarehouseNo,
                null,
                response.DocumentSerie,
                response.DocumentOrderNo,
                DocumentFlowStep.DocumentCreated,
                DocumentFlowStatus.Succeeded,
                "Icmal kaydi olusturuldu.",
                ChangedByUserId: User.GetRequiredUserId()),
            cancellationToken);

        return StatusCode(StatusCodes.Status201Created, response);
    }

    [HttpPut("{documentSerie}/{documentOrderNo:int}/detaylar")]
    [Authorize(Policy = UpdatePolicy)]
    [ProducesResponseType(typeof(UpdateCashSummaryDetailsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<UpdateCashSummaryDetailsResponse>> UpdateDetails(
        string documentSerie,
        int documentOrderNo,
        [FromBody] UpdateCashSummaryDetailsHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = ResolveDocumentWarehouseNo(request.WarehouseNo, documentSerie, UpdatePolicy);
        var response = await cashSummaryCommandsUseCase.UpdateDetailsAsync(
            new UpdateCashSummaryDetailsRequest(
                warehouseNo,
                documentSerie,
                documentOrderNo,
                request.Details
                    .Select(line => new UpdateCashSummaryDetailLineRequest(
                        line.TypeName ?? string.Empty,
                        line.PaymentTypeId!.Value,
                        line.AccountCode ?? string.Empty,
                        line.SlipNumber ?? 0,
                        line.Amount,
                        line.TerminalId ?? string.Empty,
                        line.Description ?? string.Empty))
                    .ToArray()),
            cancellationToken);

        await RecordCashSummaryFlowAsync(
            warehouseNo,
            documentSerie,
            documentOrderNo,
            DocumentFlowStep.DocumentUpdated,
            "Icmal odeme detaylari guncellendi.",
            cancellationToken);

        return Ok(response);
    }

    [HttpPut("{documentSerie}/{documentOrderNo:int}/baslik")]
    [Authorize(Policy = UpdatePolicy)]
    [ProducesResponseType(typeof(UpdateCashSummaryHeaderResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<UpdateCashSummaryHeaderResponse>> UpdateHeader(
        string documentSerie,
        int documentOrderNo,
        [FromBody] UpdateCashSummaryHeaderHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = ResolveDocumentWarehouseNo(request.WarehouseNo, documentSerie, UpdatePolicy);
        var response = await cashSummaryCommandsUseCase.UpdateHeaderAsync(
            new UpdateCashSummaryHeaderRequest(
                warehouseNo,
                documentSerie,
                documentOrderNo,
                request.ZReportNo!.Value,
                request.ZTotalValue!.Value,
                request.SummaryDate!.Value,
                request.ReportNo),
            cancellationToken);

        await RecordCashSummaryFlowAsync(
            warehouseNo,
            documentSerie,
            documentOrderNo,
            DocumentFlowStep.DocumentUpdated,
            "Icmal baslik bilgileri guncellendi.",
            cancellationToken);

        return Ok(response);
    }

    [HttpPut("{documentSerie}/{documentOrderNo:int}/banknot-hareketleri")]
    [Authorize(Policy = UpdatePolicy)]
    [ProducesResponseType(typeof(UpdateCashSummaryBanknotesResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<UpdateCashSummaryBanknotesResponse>> UpdateBanknotes(
        string documentSerie,
        int documentOrderNo,
        [FromBody] UpdateCashSummaryBanknotesHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = ResolveDocumentWarehouseNo(request.WarehouseNo, documentSerie, UpdatePolicy);
        var response = await cashSummaryCommandsUseCase.UpdateBanknotesAsync(
            new UpdateCashSummaryBanknotesRequest(
                warehouseNo,
                documentSerie,
                documentOrderNo,
                request.BanknoteMovements
                    .Select(line => new UpdateCashSummaryBanknoteLineRequest(
                        line.Value,
                        line.BanknoteType!.Value,
                        line.Quantity!.Value,
                        line.Total))
                    .ToArray()),
            cancellationToken);

        await RecordCashSummaryFlowAsync(
            warehouseNo,
            documentSerie,
            documentOrderNo,
            DocumentFlowStep.DocumentUpdated,
            "Icmal banknot hareketleri guncellendi.",
            cancellationToken);

        return Ok(response);
    }

    [HttpPut("{documentSerie}/{documentOrderNo:int}/hediye-ceki-hareketleri")]
    [Authorize(Policy = UpdatePolicy)]
    [ProducesResponseType(typeof(UpdateCashSummaryGiftChecksResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<UpdateCashSummaryGiftChecksResponse>> UpdateGiftChecks(
        string documentSerie,
        int documentOrderNo,
        [FromBody] UpdateCashSummaryGiftChecksHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = ResolveDocumentWarehouseNo(request.WarehouseNo, documentSerie, UpdatePolicy);
        var response = await cashSummaryCommandsUseCase.UpdateGiftChecksAsync(
            new UpdateCashSummaryGiftChecksRequest(
                warehouseNo,
                documentSerie,
                documentOrderNo,
                request.GiftCheckMovements
                    .Select(line => new UpdateCashSummaryGiftCheckLineRequest(
                        line.GiftCheckType!.Value,
                        line.Quantity!.Value,
                        line.Total,
                        line.Value))
                    .ToArray()),
            cancellationToken);

        await RecordCashSummaryFlowAsync(
            warehouseNo,
            documentSerie,
            documentOrderNo,
            DocumentFlowStep.DocumentUpdated,
            "Icmal hediye ceki hareketleri guncellendi.",
            cancellationToken);

        return Ok(response);
    }

    [HttpPost("UpdateSummaryDetails")]
    [Authorize(Policy = UpdatePolicy)]
    [ProducesResponseType(typeof(UpdateCashSummaryDetailsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<UpdateCashSummaryDetailsResponse>> UpdateSummaryDetailsLegacy(
        [FromBody] LegacyUpdateCashSummaryDetailsHttpRequest request,
        CancellationToken cancellationToken)
    {
        var documentSerie = NormalizeRequiredText(request.DocumentSerie, nameof(request.DocumentSerie));
        var documentOrderNo = request.DocumentOrderNo!.Value;
        var warehouseNo = ResolveLegacyWriteWarehouseNo(request.WarehouseNo, documentSerie, UpdatePolicy);
        var response = await cashSummaryCommandsUseCase.UpdateDetailsAsync(
            new UpdateCashSummaryDetailsRequest(
                warehouseNo,
                documentSerie,
                documentOrderNo,
                request.SummariesDetails
                    .Select(line => new UpdateCashSummaryDetailLineRequest(
                        line.TypeName ?? string.Empty,
                        ResolveLegacyPaymentTypeId(line.PaymentTypeId, line.PaymentTypeID),
                        line.AccountCode ?? string.Empty,
                        line.SlipNumber ?? 0,
                        line.Amount,
                        line.TerminalId ?? string.Empty,
                        line.Description ?? string.Empty))
                    .ToArray()),
            cancellationToken);

        await RecordCashSummaryFlowAsync(
            warehouseNo,
            documentSerie,
            documentOrderNo,
            DocumentFlowStep.DocumentUpdated,
            "Icmal odeme detaylari guncellendi.",
            cancellationToken);

        return Ok(response);
    }

    [HttpPost("UpdateBanknoteMovements")]
    [Authorize(Policy = UpdatePolicy)]
    [ProducesResponseType(typeof(UpdateCashSummaryBanknotesResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<UpdateCashSummaryBanknotesResponse>> UpdateBanknoteMovementsLegacy(
        [FromBody] LegacyUpdateCashSummaryBanknotesHttpRequest request,
        CancellationToken cancellationToken)
    {
        var documentSerie = NormalizeRequiredText(request.DocumentSerie, nameof(request.DocumentSerie));
        var documentOrderNo = request.DocumentOrderNo!.Value;
        var warehouseNo = ResolveLegacyWriteWarehouseNo(request.WarehouseNo, documentSerie, UpdatePolicy);
        var response = await cashSummaryCommandsUseCase.UpdateBanknotesAsync(
            new UpdateCashSummaryBanknotesRequest(
                warehouseNo,
                documentSerie,
                documentOrderNo,
                request.BanknoteMovements
                    .Select(line => new UpdateCashSummaryBanknoteLineRequest(
                        line.Value,
                        ResolveLegacyBanknoteType(line.BanknoteType, line.BanknoteTypeID),
                        line.Quantity!.Value,
                        line.Total))
                    .ToArray()),
            cancellationToken);

        await RecordCashSummaryFlowAsync(
            warehouseNo,
            documentSerie,
            documentOrderNo,
            DocumentFlowStep.DocumentUpdated,
            "Icmal banknot hareketleri guncellendi.",
            cancellationToken);

        return Ok(response);
    }

    [HttpPost("UpdateGiftCheckMovements")]
    [Authorize(Policy = UpdatePolicy)]
    [ProducesResponseType(typeof(UpdateCashSummaryGiftChecksResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<UpdateCashSummaryGiftChecksResponse>> UpdateGiftCheckMovementsLegacy(
        [FromBody] LegacyUpdateCashSummaryGiftChecksHttpRequest request,
        CancellationToken cancellationToken)
    {
        var documentSerie = NormalizeRequiredText(request.DocumentSerie, nameof(request.DocumentSerie));
        var documentOrderNo = request.DocumentOrderNo!.Value;
        var warehouseNo = ResolveLegacyWriteWarehouseNo(request.WarehouseNo, documentSerie, UpdatePolicy);
        var response = await cashSummaryCommandsUseCase.UpdateGiftChecksAsync(
            new UpdateCashSummaryGiftChecksRequest(
                warehouseNo,
                documentSerie,
                documentOrderNo,
                request.GiftCheckMovements
                    .Select(line => new UpdateCashSummaryGiftCheckLineRequest(
                        ResolveLegacyGiftCheckType(line.GiftCheckType, line.GiftCheckTypeID),
                        line.Quantity!.Value,
                        line.Total,
                        line.Value))
                    .ToArray()),
            cancellationToken);

        await RecordCashSummaryFlowAsync(
            warehouseNo,
            documentSerie,
            documentOrderNo,
            DocumentFlowStep.DocumentUpdated,
            "Icmal hediye ceki hareketleri guncellendi.",
            cancellationToken);

        return Ok(response);
    }

    [HttpDelete("{documentSerie}/{documentOrderNo:int}")]
    [Authorize(Policy = DeletePolicy)]
    [ProducesResponseType(typeof(DeleteCashSummaryResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<DeleteCashSummaryResponse>> Delete(
        string documentSerie,
        int documentOrderNo,
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken)
    {
        var resolvedWarehouseNo = ResolveDocumentWarehouseNo(warehouseNo, documentSerie, DeletePolicy);
        var response = await cashSummaryCommandsUseCase.DeleteAsync(
            new DeleteCashSummaryRequest(
                resolvedWarehouseNo,
                documentSerie,
                documentOrderNo),
            cancellationToken);

        await RecordCashSummaryFlowAsync(
            resolvedWarehouseNo,
            documentSerie,
            documentOrderNo,
            DocumentFlowStep.DocumentDeleted,
            "Icmal kaydi silindi.",
            cancellationToken);

        return Ok(response);
    }

    [HttpPost("DeleteSummary")]
    [Authorize(Policy = DeletePolicy)]
    [ProducesResponseType(typeof(DeleteCashSummaryResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<DeleteCashSummaryResponse>> DeleteSummaryLegacy(
        [FromBody] LegacyDeleteCashSummaryHttpRequest request,
        CancellationToken cancellationToken)
    {
        var documentSerie = NormalizeRequiredText(request.DocumentSerie, nameof(request.DocumentSerie));
        var documentOrderNo = request.DocumentOrderNo!.Value;
        var warehouseNo = ResolveLegacyWriteWarehouseNo(request.WarehouseNo, documentSerie, DeletePolicy);
        var response = await cashSummaryCommandsUseCase.DeleteAsync(
            new DeleteCashSummaryRequest(
                warehouseNo,
                documentSerie,
                documentOrderNo),
            cancellationToken);

        await RecordCashSummaryFlowAsync(
            warehouseNo,
            documentSerie,
            documentOrderNo,
            DocumentFlowStep.DocumentDeleted,
            "Icmal kaydi silindi.",
            cancellationToken);

        return Ok(response);
    }

    private Task RecordCashSummaryFlowAsync(
        int warehouseNo,
        string documentSerie,
        int documentOrderNo,
        DocumentFlowStep step,
        string message,
        CancellationToken cancellationToken) =>
        documentFlowService.RecordAsync(
            new RecordDocumentFlowRequest(
                DocumentFlowKeys.Create(
                    DocumentFlowType.CashSummary,
                    warehouseNo,
                    documentSerie,
                    documentOrderNo),
                DocumentFlowType.CashSummary,
                warehouseNo,
                null,
                documentSerie,
                documentOrderNo,
                step,
                DocumentFlowStatus.Succeeded,
                message,
                ChangedByUserId: User.GetRequiredUserId()),
            cancellationToken);

    private async Task<ActionResult<IReadOnlyCollection<CashSummaryDetailItemDto>>> DetailInternal(
        string documentSerie,
        int documentOrderNo,
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        var resolvedWarehouseNo = ResolveDocumentWarehouseNo(warehouseNo, documentSerie, DetailPolicy);
        var response = await cashSummaryQueriesUseCase.GetDetailsAsync(
            new CashSummaryDocumentRequest(
                resolvedWarehouseNo,
                documentSerie,
                documentOrderNo),
            cancellationToken);

        if (response.Count == 0)
        {
            throw new KeyNotFoundException("Cash summary detail was not found.");
        }

        return Ok(response);
    }

    private int ResolveWriteWarehouseNo(int? warehouseNo, string actionPermissionCode)
        => User.ResolveWarehouseNoForPolicy(warehouseNo, actionPermissionCode);

    private int ResolveCreateWarehouseNo(int? warehouseNo)
    {
        var allWarehousesPolicy = ClaimsPrincipalExtensions.ToAllWarehousesPermissionCode(EntryCreatePolicy);
        if (!warehouseNo.HasValue && User.HasPermission(allWarehousesPolicy))
        {
            throw new ArgumentException("Warehouse no is required for users who can create cash summaries for all warehouses.");
        }

        return ResolveWriteWarehouseNo(warehouseNo, EntryCreatePolicy);
    }

    private int ResolveDocumentWarehouseNo(
        int? warehouseNo,
        string? documentSerie,
        string actionPermissionCode)
    {
        var allWarehousesPolicy = ClaimsPrincipalExtensions.ToAllWarehousesPermissionCode(actionPermissionCode);
        var warehouseNoFromSerie = TryResolveWarehouseNoFromDocumentSerie(documentSerie);

        if (warehouseNoFromSerie.HasValue && User.HasPermission(allWarehousesPolicy))
        {
            return ResolveWriteWarehouseNo(warehouseNoFromSerie, actionPermissionCode);
        }

        if (warehouseNo.HasValue)
        {
            return ResolveWriteWarehouseNo(warehouseNo, actionPermissionCode);
        }

        return ResolveWriteWarehouseNo(null, actionPermissionCode);
    }

    private int ResolveLegacyWriteWarehouseNo(
        int? warehouseNo,
        string documentSerie,
        string actionPermissionCode) =>
        ResolveDocumentWarehouseNo(warehouseNo, documentSerie, actionPermissionCode);

    private static int? TryResolveWarehouseNoFromDocumentSerie(string? documentSerie)
    {
        if (string.IsNullOrWhiteSpace(documentSerie))
        {
            return null;
        }

        var normalized = documentSerie.Trim();
        if (normalized.StartsWith("F", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[1..];
        }

        var separatorIndex = normalized.IndexOf('.', StringComparison.Ordinal);
        var warehousePart = separatorIndex >= 0
            ? normalized[..separatorIndex]
            : normalized;

        return int.TryParse(warehousePart, out var warehouseNo) && warehouseNo > 0
            ? warehouseNo
            : null;
    }

    private static string NormalizeRequiredText(string? value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Document serie is required.", parameterName);
        }

        return value.Trim();
    }

    private static int ResolveLegacyPaymentTypeId(int? paymentTypeId, int? paymentTypeID) =>
        paymentTypeId ?? paymentTypeID ?? throw new ArgumentException("Payment type is required.");

    private static int ResolveLegacyBanknoteType(int? banknoteType, int? banknoteTypeID) =>
        banknoteType ?? banknoteTypeID ?? throw new ArgumentException("Banknote type is required.");

    private static int ResolveLegacyGiftCheckType(int? giftCheckType, int? giftCheckTypeID) =>
        giftCheckType ?? giftCheckTypeID ?? throw new ArgumentException("Gift check type is required.");
}

public sealed class CashSummaryDateHttpRequest : IValidatableObject
{
    private static readonly DateTime SqlDateTimeMinimum = new(1753, 1, 1);

    [Required]
    public DateTime? DateToGet { get; init; }

    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (DateToGet.HasValue && DateToGet.Value < SqlDateTimeMinimum)
        {
            yield return new ValidationResult(
                "Tarih 01.01.1753 tarihinden once olamaz.",
                [nameof(DateToGet)]);
        }
    }
}

public sealed class CashierPairHttpRequest
{
    [Required]
    [Range(1, int.MaxValue)]
    public int? CashierCode { get; init; }

    [Required]
    [Range(1, int.MaxValue)]
    public int? ManagerCode { get; init; }
}

public sealed class CashRegistryHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? BranchNo { get; init; }
}

public sealed class CashRegisterLookupHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? BranchNo { get; init; }

    [Range(1, int.MaxValue)]
    public int? CashNo { get; init; }

    [StringLength(40)]
    public string? CashRegisterNo { get; init; }
}

public sealed class CashierSearchHttpRequest
{
    [Required]
    [StringLength(100, MinimumLength = 1)]
    public string? FilterString { get; init; }
}

public sealed class BankPaymentTypeHttpRequest
{
    [StringLength(40)]
    public string? CashRegisterNo { get; init; }

    [Range(1, int.MaxValue)]
    public int? BranchNo { get; init; }

    [Range(1, int.MaxValue)]
    public int? CashNo { get; init; }
}

public sealed class ZReportValueHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [StringLength(20)]
    public string? DocumentSerie { get; init; }

    [Required]
    [Range(0, int.MaxValue)]
    public int? ZReportNo { get; init; }

    [Required]
    [Range(1, int.MaxValue)]
    public int? CashNo { get; init; }
}

[ValidateDocumentDateTolerance]
public sealed class CreateCashSummaryHttpRequest
{
    [StringLength(40)]
    public string? ReportNo { get; init; }

    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [Required]
    [Range(1, int.MaxValue)]
    public int? CashNo { get; init; }

    [StringLength(40)]
    public string? CashRegisterNo { get; init; }

    [Required]
    [Range(0, int.MaxValue)]
    public int? ZReportNo { get; init; }

    [Required]
    [Range(1, int.MaxValue)]
    public int? CashierNo { get; init; }

    [Required]
    [Range(1, int.MaxValue)]
    public int? ManagerNo { get; init; }

    public double ZTotalValue { get; init; }

    public double Total { get; init; }

    [Required]
    public DateTime? SummaryDate { get; init; }

    public IReadOnlyCollection<CreateGiftCheckMovementHttpRequest> GiftCheckMovements { get; init; } =
        Array.Empty<CreateGiftCheckMovementHttpRequest>();

    public IReadOnlyCollection<CreateBanknoteMovementHttpRequest> BanknoteMovements { get; init; } =
        Array.Empty<CreateBanknoteMovementHttpRequest>();

    public IReadOnlyCollection<CreatePaymentTypeHttpRequest> PaymentTypes { get; init; } =
        Array.Empty<CreatePaymentTypeHttpRequest>();

    public IReadOnlyCollection<CreateStoreExpenseHttpRequest> StoreExpenses { get; init; } =
        Array.Empty<CreateStoreExpenseHttpRequest>();
}

public sealed class CreateGiftCheckMovementHttpRequest
{
    [Required]
    [Range(1, int.MaxValue)]
    public int? GiftCheckType { get; init; }

    [Required]
    [Range(0, CreateQuantityLimits.MaximumInteger)]
    public int? Quantity { get; init; }

    public double Total { get; init; }

    public double Value { get; init; }
}

public sealed class CreateBanknoteMovementHttpRequest
{
    [Required]
    [Range(1, int.MaxValue)]
    public int? BanknoteType { get; init; }

    [Required]
    [Range(0, CreateQuantityLimits.MaximumInteger)]
    public int? Quantity { get; init; }

    public double Total { get; init; }

    public double Value { get; init; }
}

public sealed class CreatePaymentTypeHttpRequest
{
    [Required]
    [StringLength(100)]
    public string? PaymentName { get; init; }

    [Required]
    [Range(1, int.MaxValue)]
    public int? PaymentTypeNo { get; init; }

    [StringLength(40)]
    public string? AccountCode { get; init; }

    [StringLength(40)]
    public string? TerminalId { get; init; }

    [Range(0, int.MaxValue)]
    public int? SlipNumber { get; init; }

    public double AmountValue { get; init; }
}

public sealed class CreateStoreExpenseHttpRequest
{
    [Required]
    [Range(1, int.MaxValue)]
    public int? StoreExpensesType { get; init; }

    [StringLength(250)]
    public string? Description { get; init; }

    public double AmountValue { get; init; }
}

public sealed class UpdateCashSummaryDetailsHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [Required]
    [MinLength(1)]
    public IReadOnlyCollection<UpdateCashSummaryDetailLineHttpRequest> Details { get; init; } =
        Array.Empty<UpdateCashSummaryDetailLineHttpRequest>();
}

public sealed class UpdateCashSummaryHeaderHttpRequest
{
    [StringLength(40)]
    public string? ReportNo { get; init; }

    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [Required]
    [Range(0, int.MaxValue)]
    public int? ZReportNo { get; init; }

    [Required]
    [Range(0, double.MaxValue)]
    public double? ZTotalValue { get; init; }

    [Required]
    public DateTime? SummaryDate { get; init; }
}

public sealed class UpdateCashSummaryDetailLineHttpRequest
{
    [StringLength(50)]
    public string? TypeName { get; init; }

    [Required]
    [Range(0, int.MaxValue)]
    public int? PaymentTypeId { get; init; }

    [StringLength(40)]
    public string? AccountCode { get; init; }

    [Range(0, int.MaxValue)]
    public int? SlipNumber { get; init; }

    public double Amount { get; init; }

    [StringLength(40)]
    public string? TerminalId { get; init; }

    [StringLength(250)]
    public string? Description { get; init; }
}

public sealed class UpdateCashSummaryBanknotesHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    public IReadOnlyCollection<UpdateCashSummaryBanknoteLineHttpRequest> BanknoteMovements { get; init; } =
        Array.Empty<UpdateCashSummaryBanknoteLineHttpRequest>();
}

public sealed class UpdateCashSummaryBanknoteLineHttpRequest
{
    public double Value { get; init; }

    [Required]
    [Range(1, int.MaxValue)]
    public int? BanknoteType { get; init; }

    [Required]
    [Range(0, int.MaxValue)]
    public int? Quantity { get; init; }

    public double Total { get; init; }
}

public sealed class UpdateCashSummaryGiftChecksHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    public IReadOnlyCollection<UpdateCashSummaryGiftCheckLineHttpRequest> GiftCheckMovements { get; init; } =
        Array.Empty<UpdateCashSummaryGiftCheckLineHttpRequest>();
}

public sealed class UpdateCashSummaryGiftCheckLineHttpRequest
{
    [Required]
    [Range(1, int.MaxValue)]
    public int? GiftCheckType { get; init; }

    [Required]
    [Range(0, int.MaxValue)]
    public int? Quantity { get; init; }

    public double Total { get; init; }

    public double Value { get; init; }
}

public sealed class LegacyUpdateCashSummaryDetailsHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [Required]
    [StringLength(20)]
    public string? DocumentSerie { get; init; }

    [Required]
    [Range(0, int.MaxValue)]
    public int? DocumentOrderNo { get; init; }

    [Required]
    [MinLength(1)]
    public IReadOnlyCollection<LegacyUpdateCashSummaryDetailLineHttpRequest> SummariesDetails { get; init; } =
        Array.Empty<LegacyUpdateCashSummaryDetailLineHttpRequest>();
}

public sealed class LegacyUpdateCashSummaryDetailLineHttpRequest
{
    [StringLength(50)]
    public string? TypeName { get; init; }

    [Range(0, int.MaxValue)]
    public int? PaymentTypeId { get; init; }

    [Range(0, int.MaxValue)]
    public int? PaymentTypeID { get; init; }

    [StringLength(40)]
    public string? AccountCode { get; init; }

    [Range(0, int.MaxValue)]
    public int? SlipNumber { get; init; }

    public double Amount { get; init; }

    [StringLength(40)]
    public string? TerminalId { get; init; }

    [StringLength(250)]
    public string? Description { get; init; }
}

public sealed class LegacyUpdateCashSummaryBanknotesHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [Required]
    [StringLength(20)]
    public string? DocumentSerie { get; init; }

    [Required]
    [Range(0, int.MaxValue)]
    public int? DocumentOrderNo { get; init; }

    public IReadOnlyCollection<LegacyUpdateCashSummaryBanknoteLineHttpRequest> BanknoteMovements { get; init; } =
        Array.Empty<LegacyUpdateCashSummaryBanknoteLineHttpRequest>();
}

public sealed class LegacyUpdateCashSummaryBanknoteLineHttpRequest
{
    public double Value { get; init; }

    [Range(1, int.MaxValue)]
    public int? BanknoteType { get; init; }

    [Range(1, int.MaxValue)]
    public int? BanknoteTypeID { get; init; }

    [Required]
    [Range(0, int.MaxValue)]
    public int? Quantity { get; init; }

    public double Total { get; init; }
}

public sealed class LegacyUpdateCashSummaryGiftChecksHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [Required]
    [StringLength(20)]
    public string? DocumentSerie { get; init; }

    [Required]
    [Range(0, int.MaxValue)]
    public int? DocumentOrderNo { get; init; }

    public IReadOnlyCollection<LegacyUpdateCashSummaryGiftCheckLineHttpRequest> GiftCheckMovements { get; init; } =
        Array.Empty<LegacyUpdateCashSummaryGiftCheckLineHttpRequest>();
}

public sealed class LegacyUpdateCashSummaryGiftCheckLineHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? GiftCheckType { get; init; }

    [Range(1, int.MaxValue)]
    public int? GiftCheckTypeID { get; init; }

    [Required]
    [Range(0, int.MaxValue)]
    public int? Quantity { get; init; }

    public double Total { get; init; }

    public double Value { get; init; }
}

public sealed class LegacyDeleteCashSummaryHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [StringLength(100)]
    public string? Warehouse { get; init; }

    [Required]
    [StringLength(20)]
    public string? DocumentSerie { get; init; }

    [Required]
    [Range(0, int.MaxValue)]
    public int? DocumentOrderNo { get; init; }

    [Range(1, int.MaxValue)]
    public int? CashNo { get; init; }

    [Range(0, int.MaxValue)]
    public int? ZReportNo { get; init; }

    [Range(1, int.MaxValue)]
    public int? CashierNo { get; init; }

    [Range(1, int.MaxValue)]
    public int? ManagerNo { get; init; }

    public DateTime? SummaryDate { get; init; }

    public double Total { get; init; }
}
