using System.ComponentModel.DataAnnotations;
using FurpaMerkezApi.Application.Modules.DuzeltmeIslemleri.MikroEvrakDuzenleme;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.BanknotTakipleri;
using FurpaMerkezApi.Application.Modules.OperasyonIslemleri.BelgeAkisTakibi;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.WebApi.Extensions;
using FurpaMerkezApi.WebApi.Filters;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FurpaMerkezApi.WebApi.Controllers.Modules.DuzeltmeIslemleri.MikroEvrakDuzenleme;

[ApiController]
[IgnoreDocumentDateTolerance]
[Route("api/duzeltme-islemleri/mikro-evrak-duzenleme")]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
public sealed partial class MikroEvrakDuzenlemeController(
    IMikroDocumentEditingService service,
    IDocumentFlowService documentFlowService) : ControllerBase
{
    private const byte CompanyDispatchDocumentType = 1;
    private const byte ReceivingReceiptDocumentType = 13;
    private const byte InterWarehouseShipmentDocumentType = 17;
    private const byte IncomingMovementType = 0;
    private const byte OutgoingMovementType = 1;
    private const byte InterWarehouseMovementType = 2;
    private const byte NormalMovement = 0;
    private const byte ReturnMovement = 1;
    private const string PagePolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.page";
    private const string StockCardViewPolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.stock-card-view";
    private const string StockCardManagePolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.stock-card-manage";
    private const string WarehouseCardViewPolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.warehouse-card-view";
    private const string WarehouseCardManagePolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.warehouse-card-manage";
    private const string CustomerCardViewPolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.customer-card-view";
    private const string CustomerCardManagePolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.customer-card-manage";
    private const string StockMovementViewPolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.stock-movement-view";
    private const string StockMovementManagePolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.stock-movement-manage";
    private const string StockMovementDeletePolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.stock-movement-delete";
    private const string InventoryCountViewPolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.inventory-count-view";
    private const string InventoryCountManagePolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.inventory-count-manage";
    private const string CustomerMovementViewPolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.customer-movement-view";
    private const string CustomerMovementManagePolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.customer-movement-manage";
    private const string CustomerMovementDeletePolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.customer-movement-delete";
    private const string CompanyOrderViewPolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.company-order-view";
    private const string CompanyOrderManagePolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.company-order-manage";
    private const string CompanyOrderDeletePolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.company-order-delete";
    private const string WarehouseOrderViewPolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.warehouse-order-view";
    private const string WarehouseOrderManagePolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.warehouse-order-manage";
    private const string WarehouseOrderDeletePolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.warehouse-order-delete";
    private const string BanknoteTrackViewPolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.banknote-track-view";
    private const string BanknoteTrackManagePolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.banknote-track-manage";
    private const string BanknoteTrackDeletePolicy = "duzeltme-islemleri.mikro-evrak-duzenleme.banknote-track-delete";

    [HttpGet("alan-haritasi")]
    [Authorize(Policy = PagePolicy)]
    [ProducesResponseType(typeof(MikroDocumentFieldCatalogDto), StatusCodes.Status200OK)]
    public ActionResult<MikroDocumentFieldCatalogDto> GetFieldCatalog() =>
        Ok(service.GetFieldCatalog());

    [HttpGet("stok-kartlari")]
    [Authorize(Policy = StockCardViewPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<StockCardListItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<StockCardListItemDto>>> SearchStockCards(
        [FromQuery] StockCardSearchHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.SearchStockCardsAsync(
            new StockCardSearchRequest(
                request.SearchText,
                request.IncludePassive,
                request.Take),
            cancellationToken));

    [HttpGet("stok-kartlari/{stockCode}")]
    [Authorize(Policy = StockCardViewPolicy)]
    [ProducesResponseType(typeof(StockCardDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<StockCardDetailDto>> GetStockCard(
        string stockCode,
        CancellationToken cancellationToken) =>
        Ok(await service.GetStockCardAsync(stockCode, cancellationToken));

    [HttpPut("stok-kartlari/{stockCode}")]
    [Authorize(Policy = StockCardManagePolicy)]
    [ProducesResponseType(typeof(StockCardUpdateResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<StockCardUpdateResponse>> UpdateStockCard(
        string stockCode,
        [FromBody] StockCardPatchHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.GetRequiredWarehouseNo();
        var response = await service.UpdateStockCardAsync(
            new UpdateStockCardRequest(
                stockCode,
                request.ToApplicationRequest(),
                warehouseNo),
            cancellationToken);

        await RecordReferenceFlowAsync(
            DocumentFlowType.StockCard,
            warehouseNo,
            "STOKKARTI",
            response.StockCard.StockCode,
            DocumentFlowStep.MasterDataUpdated,
            $"Stok karti duzenlendi. Guncellenen satir: {response.Summary.UpdatedRowCount}.",
            response.StockCard.StockCode,
            cancellationToken);

        return Ok(response);
    }

    [HttpGet("stok-kartlari/{stockCode}/depolar")]
    [Authorize(Policy = StockCardViewPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<StockCardWarehouseSettingsDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyCollection<StockCardWarehouseSettingsDto>>> GetStockCardWarehouseSettings(
        string stockCode,
        [FromQuery] int? warehouseNo,
        CancellationToken cancellationToken) =>
        Ok(await service.GetStockCardWarehouseSettingsAsync(stockCode, warehouseNo, cancellationToken));

    [HttpPut("stok-kartlari/{stockCode}/depolar/{warehouseNo:int}")]
    [Authorize(Policy = StockCardManagePolicy)]
    [ProducesResponseType(typeof(StockCardWarehouseUpdateResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<StockCardWarehouseUpdateResponse>> UpdateStockCardWarehouseSettings(
        string stockCode,
        [Range(1, int.MaxValue)] int warehouseNo,
        [FromBody] StockCardWarehousePatchHttpRequest request,
        CancellationToken cancellationToken)
    {
        var currentUserWarehouseNo = User.GetRequiredWarehouseNo();
        var response = await service.UpdateStockCardWarehouseSettingsAsync(
            new UpdateStockCardWarehouseSettingsRequest(
                stockCode,
                warehouseNo,
                request.ToApplicationRequest(),
                currentUserWarehouseNo),
            cancellationToken);

        await RecordReferenceFlowAsync(
            DocumentFlowType.StockCard,
            currentUserWarehouseNo,
            "STOKDEPO",
            $"{response.WarehouseSettings.StockCode}:{response.WarehouseSettings.WarehouseNo}",
            DocumentFlowStep.MasterDataUpdated,
            $"Stok depo ayari duzenlendi. Depo: {response.WarehouseSettings.WarehouseNo}, guncellenen satir: {response.Summary.UpdatedRowCount}.",
            response.WarehouseSettings.StockCode,
            cancellationToken,
            targetWarehouseNo: response.WarehouseSettings.WarehouseNo);

        return Ok(response);
    }

    [HttpPut("stok-kartlari/{stockCode}/depolar/toplu")]
    [Authorize(Policy = StockCardManagePolicy)]
    [ProducesResponseType(typeof(StockCardWarehouseBulkUpdateResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<StockCardWarehouseBulkUpdateResponse>> BulkUpdateStockCardWarehouseSettings(
        string stockCode,
        [FromBody] StockCardWarehouseBulkPatchHttpRequest request,
        CancellationToken cancellationToken)
    {
        var currentUserWarehouseNo = User.GetRequiredWarehouseNo();
        var response = await service.BulkUpdateStockCardWarehouseSettingsAsync(
            new BulkUpdateStockCardWarehouseSettingsRequest(
                stockCode,
                request.WarehouseNos,
                request.ApplyToAllActiveWarehouses,
                request.Patch.ToApplicationRequest(),
                currentUserWarehouseNo),
            cancellationToken);

        foreach (var item in response.Items.Where(item => item.Succeeded && item.WarehouseSettings is not null))
        {
            await RecordReferenceFlowAsync(
                DocumentFlowType.StockCard,
                currentUserWarehouseNo,
                "STOKDEPO",
                $"{stockCode}:{item.WarehouseNo}",
                DocumentFlowStep.MasterDataUpdated,
                $"Stok depo ayari toplu islemle duzenlendi. Depo: {item.WarehouseNo}.",
                stockCode,
                cancellationToken,
                targetWarehouseNo: item.WarehouseNo);
        }

        return Ok(response);
    }

    [HttpDelete("stok-kartlari/{stockCode}/depolar/{warehouseNo:int}")]
    [Authorize(Policy = StockCardManagePolicy)]
    [ProducesResponseType(typeof(MikroDocumentDeleteResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MikroDocumentDeleteResponse>> DeleteStockCardWarehouseSettings(
        string stockCode,
        [Range(1, int.MaxValue)] int warehouseNo,
        CancellationToken cancellationToken)
    {
        var currentUserWarehouseNo = User.GetRequiredWarehouseNo();
        var response = await service.DeleteStockCardWarehouseSettingsAsync(
            new DeleteStockCardWarehouseSettingsRequest(
                stockCode,
                warehouseNo,
                currentUserWarehouseNo),
            cancellationToken);

        await RecordReferenceFlowAsync(
            DocumentFlowType.StockCard,
            currentUserWarehouseNo,
            "STOKDEPO",
            $"{stockCode}:{warehouseNo}",
            DocumentFlowStep.DocumentDeleted,
            $"Stok depo ayari silindi. Depo: {warehouseNo}, silinen satir: {response.DeletedRowCount}.",
            stockCode,
            cancellationToken,
            targetWarehouseNo: warehouseNo);

        return Ok(response);
    }

    [HttpGet("depolar")]
    [Authorize(Policy = WarehouseCardViewPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<WarehouseCardListItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<WarehouseCardListItemDto>>> SearchWarehouseCards(
        [FromQuery] WarehouseCardSearchHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.SearchWarehouseCardsAsync(
            new WarehouseCardSearchRequest(
                request.SearchText,
                request.IncludePassive,
                request.Take),
            cancellationToken));

    [HttpGet("depolar/{warehouseNo:int}")]
    [Authorize(Policy = WarehouseCardViewPolicy)]
    [ProducesResponseType(typeof(WarehouseCardDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<WarehouseCardDetailDto>> GetWarehouseCard(
        [Range(1, int.MaxValue)] int warehouseNo,
        CancellationToken cancellationToken) =>
        Ok(await service.GetWarehouseCardAsync(warehouseNo, cancellationToken));

    [HttpPut("depolar/{warehouseNo:int}")]
    [Authorize(Policy = WarehouseCardManagePolicy)]
    [ProducesResponseType(typeof(WarehouseCardUpdateResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<WarehouseCardUpdateResponse>> UpdateWarehouseCard(
        [Range(1, int.MaxValue)] int warehouseNo,
        [FromBody] WarehouseCardPatchHttpRequest request,
        CancellationToken cancellationToken)
    {
        var currentUserWarehouseNo = User.GetRequiredWarehouseNo();
        var response = await service.UpdateWarehouseCardAsync(
            new UpdateWarehouseCardRequest(
                warehouseNo,
                request.ToApplicationRequest(),
                currentUserWarehouseNo),
            cancellationToken);

        await RecordReferenceFlowAsync(
            DocumentFlowType.WarehouseCard,
            currentUserWarehouseNo,
            "DEPO",
            response.WarehouseCard.WarehouseNo.ToString(),
            DocumentFlowStep.MasterDataUpdated,
            $"Depo karti duzenlendi. Depo: {response.WarehouseCard.WarehouseNo}, guncellenen satir: {response.Summary.UpdatedRowCount}.",
            response.WarehouseCard.WarehouseNo.ToString(),
            cancellationToken,
            targetWarehouseNo: response.WarehouseCard.WarehouseNo);

        return Ok(response);
    }

    [HttpGet("cariler")]
    [Authorize(Policy = CustomerCardViewPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<CustomerCardListItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<CustomerCardListItemDto>>> SearchCustomerCards(
        [FromQuery] CustomerCardSearchHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.SearchCustomerCardsAsync(
            new CustomerCardSearchRequest(
                request.SearchText,
                request.IncludePassive,
                request.Take),
            cancellationToken));

    [HttpGet("cariler/{customerCode}")]
    [Authorize(Policy = CustomerCardViewPolicy)]
    [ProducesResponseType(typeof(CustomerCardDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CustomerCardDetailDto>> GetCustomerCard(
        string customerCode,
        CancellationToken cancellationToken) =>
        Ok(await service.GetCustomerCardAsync(customerCode, cancellationToken));

    [HttpPut("cariler/{customerCode}")]
    [Authorize(Policy = CustomerCardManagePolicy)]
    [ProducesResponseType(typeof(CustomerCardUpdateResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CustomerCardUpdateResponse>> UpdateCustomerCard(
        string customerCode,
        [FromBody] CustomerCardPatchHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.GetRequiredWarehouseNo();
        var response = await service.UpdateCustomerCardAsync(
            new UpdateCustomerCardRequest(
                customerCode,
                request.ToApplicationRequest(),
                warehouseNo),
            cancellationToken);

        await RecordReferenceFlowAsync(
            DocumentFlowType.CustomerCard,
            warehouseNo,
            "CARI",
            response.CustomerCard.CustomerCode,
            DocumentFlowStep.MasterDataUpdated,
            $"Cari karti duzenlendi. Guncellenen satir: {response.Summary.UpdatedRowCount}.",
            response.CustomerCard.CustomerCode,
            cancellationToken);

        return Ok(response);
    }

    [HttpGet("cariler/{customerCode}/adresler")]
    [Authorize(Policy = CustomerCardViewPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<CustomerAddressDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyCollection<CustomerAddressDto>>> GetCustomerAddresses(
        string customerCode,
        CancellationToken cancellationToken) =>
        Ok(await service.GetCustomerAddressesAsync(customerCode, cancellationToken));

    [HttpPut("cariler/{customerCode}/adresler/{addressNo:int}")]
    [Authorize(Policy = CustomerCardManagePolicy)]
    [ProducesResponseType(typeof(CustomerAddressUpdateResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CustomerAddressUpdateResponse>> UpdateCustomerAddress(
        string customerCode,
        [Range(0, int.MaxValue)] int addressNo,
        [FromBody] CustomerAddressPatchHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.GetRequiredWarehouseNo();
        var response = await service.UpdateCustomerAddressAsync(
            new UpdateCustomerAddressRequest(
                customerCode,
                addressNo,
                request.ToApplicationRequest(),
                warehouseNo),
            cancellationToken);

        await RecordReferenceFlowAsync(
            DocumentFlowType.CustomerCard,
            warehouseNo,
            "CARIADRES",
            $"{response.Address.CustomerCode}:{response.Address.AddressNo}",
            DocumentFlowStep.MasterDataUpdated,
            $"Cari adresi duzenlendi. Cari: {response.Address.CustomerCode}, adres no: {response.Address.AddressNo}.",
            response.Address.CustomerCode,
            cancellationToken);

        return Ok(response);
    }

    [HttpGet("stok-kartlari/{stockCode}/satis-fiyatlari")]
    [Authorize(Policy = PriceView)]
    [ProducesResponseType(typeof(IReadOnlyCollection<StockSalesPriceDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyCollection<StockSalesPriceDto>>> GetStockSalesPrices(
        string stockCode,
        [FromQuery(Name = "warehouseNo")] int? targetNo,
        CancellationToken cancellationToken)
    {
        if (targetNo.HasValue && !CanTargetPrice(targetNo.Value)) return Forbid();
        return Ok(await service.GetStockSalesPricesAsync(stockCode, PriceScope(targetNo), cancellationToken));
    }

    [HttpPut("stok-kartlari/{stockCode}/satis-fiyatlari/{warehouseNo:int}")]
    [Authorize(Policy = PriceView)]
    [Authorize(Policy = PriceManage)]
    [ProducesResponseType(typeof(StockSalesPriceUpsertResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<StockSalesPriceUpsertResponse>> UpsertStockSalesPrice(
        string stockCode,
        [FromRoute(Name = "warehouseNo"), Range(0, int.MaxValue)] int targetNo,
        [FromBody] StockSalesPriceUpsertHttpRequest request,
        CancellationToken cancellationToken)
    {
        var currentUserWarehouseNo = User.GetRequiredWarehouseNo();
        if (!CanTargetPrice(targetNo)) return Forbid();
        var response = await service.UpsertStockSalesPriceAsync(
            new UpsertStockSalesPriceRequest(
                stockCode,
                targetNo,
                request.PriceListNo,
                request.PaymentPlanNo,
                request.UnitPointer,
                request.Price,
                request.CurrencyType,
                request.ChangeReason,
                currentUserWarehouseNo, request.PreviewVersion),
            cancellationToken);

        if (!response.OrderNo.HasValue) return Ok(response);
        await RecordReferenceFlowAsync(
            DocumentFlowType.StockSalesPrice,
            currentUserWarehouseNo,
            "SATISFIYATI",
            $"{response.SalesPrice.StockCode}:{response.SalesPrice.WarehouseNo}:{response.SalesPrice.PriceListNo}:{response.SalesPrice.PaymentPlanNo}:{response.SalesPrice.UnitPointer}",
            DocumentFlowStep.PriceUpdated,
            response.Created
                ? $"Satis fiyati olusturuldu. Depo: {response.SalesPrice.WarehouseNo}, fiyat: {response.SalesPrice.Price}."
                : $"Satis fiyati guncellendi. Depo: {response.SalesPrice.WarehouseNo}, eski fiyat: {response.PreviousPrice}, yeni fiyat: {response.SalesPrice.Price}.",
            response.SalesPrice.StockCode,
            cancellationToken,
            targetWarehouseNo: response.SalesPrice.WarehouseNo);

        return Ok(response);
    }

    [HttpPut("stok-kartlari/{stockCode}/satis-fiyatlari/toplu")]
    [Authorize(Policy = PriceView)]
    [Authorize(Policy = PriceManage)]
    [Authorize(Policy = PriceBulk)]
    [ProducesResponseType(typeof(StockSalesPriceBulkUpsertResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<StockSalesPriceBulkUpsertResponse>> BulkUpsertStockSalesPrice(
        string stockCode,
        [FromBody] StockSalesPriceBulkUpsertHttpRequest request,
        CancellationToken cancellationToken)
    {
        var currentUserWarehouseNo = User.GetRequiredWarehouseNo();
        if (request.WarehouseNos is null) return BadRequest();
        if ((request.ApplyToAllActiveWarehouses && !User.HasPermission(PriceAll)) ||
            request.WarehouseNos.Any(no => !CanTargetPrice(no) || no == 0)) return Forbid();
        var response = await service.BulkUpsertStockSalesPriceAsync(
            new BulkUpsertStockSalesPriceRequest(
                stockCode,
                request.WarehouseNos,
                request.ApplyToAllActiveWarehouses,
                request.PriceListNo,
                request.PaymentPlanNo,
                request.UnitPointer,
                request.Price,
                request.CurrencyType,
                request.ChangeReason,
                currentUserWarehouseNo, request.PreviewVersion),
            cancellationToken);

        if (response.OrderNo.HasValue)
            await RecordReferenceFlowAsync(DocumentFlowType.StockSalesPrice, currentUserWarehouseNo, "SATISFIYATI",
                $"{response.Serie}:{response.OrderNo}", DocumentFlowStep.PriceUpdated,
                $"{response.Serie}/{response.OrderNo} toplu fiyat değişikliği.", stockCode, cancellationToken);
        return Ok(response);
    }

    [HttpDelete("stok-kartlari/{stockCode}/satis-fiyatlari/{warehouseNo:int}")]
    [Authorize(Policy = PriceView)]
    [Authorize(Policy = PricePrefix + "delete")]
    [ProducesResponseType(typeof(MikroDocumentDeleteResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MikroDocumentDeleteResponse>> DeleteStockSalesPrice(
        string stockCode,
        [FromRoute(Name = "warehouseNo"), Range(0, int.MaxValue)] int targetNo,
        [FromQuery] StockSalesPriceDeleteHttpRequest request,
        CancellationToken cancellationToken)
    {
        var currentUserWarehouseNo = User.GetRequiredWarehouseNo();
        if (!CanTargetPrice(targetNo)) return Forbid();
        var response = await service.DeleteStockSalesPriceAsync(
            new DeleteStockSalesPriceRequest(
                stockCode,
                targetNo,
                request.PriceListNo,
                request.PaymentPlanNo,
                request.UnitPointer,
                currentUserWarehouseNo, request.ExpectedGuid, request.ExpectedUpdatedAt),
            cancellationToken);

        await RecordReferenceFlowAsync(
            DocumentFlowType.StockSalesPrice,
            currentUserWarehouseNo,
            "SATISFIYATI",
            $"{stockCode}:{targetNo}:{request.PriceListNo}:{request.PaymentPlanNo}:{request.UnitPointer}",
            DocumentFlowStep.PriceDeleted,
            $"Satis fiyati silindi. Depo: {targetNo}, silinen satir: {response.DeletedRowCount}.",
            stockCode,
            cancellationToken,
            targetWarehouseNo: targetNo);

        return Ok(response);
    }

    [HttpGet("evrak-eslesmeleri")]
    [Authorize(Policy = PagePolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<MikroDocumentCandidateDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<MikroDocumentCandidateDto>>> FindDocuments(
        [FromQuery] MikroDocumentSearchHttpRequest request,
        CancellationToken cancellationToken)
    {
        var candidates = await service.FindDocumentsAsync(request.ToApplicationRequest(), cancellationToken);
        return Ok(candidates.Where(candidate => candidate.DocumentFamily switch
        {
            "stock-movement" => User.HasPermission(StockMovementViewPolicy),
            "customer-movement" => User.HasPermission(CustomerMovementViewPolicy),
            "company-order" => User.HasPermission(CompanyOrderViewPolicy),
            "warehouse-order" => User.HasPermission(WarehouseOrderViewPolicy),
            _ => false
        }).ToArray());
    }

    [HttpGet("stok-hareketleri")]
    [Authorize(Policy = StockMovementViewPolicy)]
    [ProducesResponseType(typeof(StockMovementDocumentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<StockMovementDocumentDto>> GetStockMovementDocument(
        [FromQuery] StockMovementDocumentLookupHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.GetStockMovementDocumentAsync(request.ToApplicationRequest(), cancellationToken));

    [HttpGet("stok-hareketleri/eslesmeler")]
    [Authorize(Policy = StockMovementViewPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<StockMovementDocumentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<StockMovementDocumentDto>>> FindStockMovementDocuments(
        [FromQuery] StockMovementDocumentLookupHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.FindStockMovementDocumentsAsync(request.ToApplicationRequest(), cancellationToken));

    [HttpPut("stok-hareketleri")]
    [Authorize(Policy = StockMovementManagePolicy)]
    [ProducesResponseType(typeof(StockMovementDocumentUpdateResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<StockMovementDocumentUpdateResponse>> UpdateStockMovementDocument(
        [FromBody] UpdateStockMovementDocumentHttpRequest request,
        CancellationToken cancellationToken)
    {
        var response = await service.UpdateStockMovementDocumentAsync(
            request.ToApplicationRequest(User.GetRequiredWarehouseNo()),
            cancellationToken);

        await RecordStockMovementFlowAsync(
            response.Document,
            DocumentFlowStep.DocumentUpdated,
            $"Stok hareket evraki duzenlendi. Guncellenen satir: {response.Summary.UpdatedRowCount}.",
            cancellationToken);

        return Ok(response);
    }

    [HttpDelete("stok-hareketleri")]
    [Authorize(Policy = StockMovementDeletePolicy)]
    [ProducesResponseType(typeof(MikroDocumentDeleteResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<MikroDocumentDeleteResponse>> DeleteStockMovementDocument(
        [FromQuery] StockMovementDocumentLookupHttpRequest request,
        CancellationToken cancellationToken)
    {
        var lookup = request.ToApplicationRequest();
        var beforeDelete = await service.GetStockMovementDocumentAsync(lookup, cancellationToken);
        var response = await service.DeleteStockMovementDocumentAsync(
            new DeleteStockMovementDocumentRequest(
                lookup,
                User.GetRequiredWarehouseNo(),
                request.HardDelete),
            cancellationToken);

        await RecordStockMovementFlowAsync(
            beforeDelete,
            DocumentFlowStep.DocumentDeleted,
            request.HardDelete
                ? $"Stok hareket evraki fiziksel olarak silindi. Evrak: {beforeDelete.Header.DocumentSerie} / {beforeDelete.Header.DocumentOrderNo}, silinen satir: {response.DeletedRowCount}."
                : $"Stok hareket evraki iptal edildi. Evrak: {beforeDelete.Header.DocumentSerie} / {beforeDelete.Header.DocumentOrderNo}, isaretlenen satir: {response.DeletedRowCount}.",
            cancellationToken);

        return Ok(response);
    }

    [HttpGet("sayim-sonuclari")]
    [Authorize(Policy = InventoryCountViewPolicy)]
    [ProducesResponseType(typeof(InventoryCountDocumentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<InventoryCountDocumentDto>> GetInventoryCountDocument(
        [FromQuery] InventoryCountDocumentLookupHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.GetInventoryCountDocumentAsync(request.ToApplicationRequest(), cancellationToken));

    [HttpGet("sayim-sonuclari/eslesmeler")]
    [Authorize(Policy = InventoryCountViewPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<InventoryCountDocumentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<InventoryCountDocumentDto>>> FindInventoryCountDocuments(
        [FromQuery] InventoryCountDocumentSearchHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.FindInventoryCountDocumentsAsync(request.ToApplicationRequest(), cancellationToken));

    [HttpPut("sayim-sonuclari")]
    [Authorize(Policy = InventoryCountManagePolicy)]
    [ProducesResponseType(typeof(InventoryCountDocumentUpdateResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<InventoryCountDocumentUpdateResponse>> UpdateInventoryCountDocument(
        [FromBody] UpdateInventoryCountDocumentHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.UpdateInventoryCountDocumentAsync(
            request.ToApplicationRequest(User.GetRequiredWarehouseNo()),
            cancellationToken));

    [HttpGet("banknot-takipleri/{banknoteTrackId:guid}")]
    [Authorize(Policy = BanknoteTrackViewPolicy)]
    [ProducesResponseType(typeof(BanknoteTrackDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BanknoteTrackDto>> GetBanknoteTrack(
        Guid banknoteTrackId,
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken) =>
        Ok(await service.GetBanknoteTrackAsync(
            new BanknoteTrackEditingLookupRequest(
                banknoteTrackId,
                User.ResolveWarehouseNoForPolicy(warehouseNo, BanknoteTrackViewPolicy)),
            cancellationToken));

    [HttpPut("banknot-takipleri/{banknoteTrackId:guid}")]
    [Authorize(Policy = BanknoteTrackManagePolicy)]
    [ProducesResponseType(typeof(BanknoteTrackUpdateResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<BanknoteTrackUpdateResponse>> UpdateBanknoteTrack(
        Guid banknoteTrackId,
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        [FromBody] BanknoteTrackPatchHttpRequest request,
        CancellationToken cancellationToken)
    {
        var lookupWarehouseNo = User.ResolveWarehouseNoForPolicy(warehouseNo, BanknoteTrackManagePolicy);
        var patch = request.ToApplicationRequest();
        if (request.WarehouseNo.HasValue)
        {
            patch = patch with
            {
                WarehouseNo = User.ResolveWarehouseNoForPolicy(request.WarehouseNo, BanknoteTrackManagePolicy)
            };
        }

        return Ok(await service.UpdateBanknoteTrackAsync(
            new UpdateBanknoteTrackDocumentRequest(
                new BanknoteTrackEditingLookupRequest(banknoteTrackId, lookupWarehouseNo),
                patch,
                User.GetRequiredWarehouseNo()),
            cancellationToken));
    }

    [HttpDelete("banknot-takipleri/{banknoteTrackId:guid}")]
    [Authorize(Policy = BanknoteTrackDeletePolicy)]
    [ProducesResponseType(typeof(MikroDocumentDeleteResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MikroDocumentDeleteResponse>> DeleteBanknoteTrack(
        Guid banknoteTrackId,
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken) =>
        Ok(await service.DeleteBanknoteTrackAsync(
            new DeleteBanknoteTrackDocumentRequest(
                new BanknoteTrackEditingLookupRequest(
                    banknoteTrackId,
                    User.ResolveWarehouseNoForPolicy(warehouseNo, BanknoteTrackDeletePolicy)),
                User.GetRequiredWarehouseNo()),
            cancellationToken));

    [HttpGet("cari-hareketleri")]
    [Authorize(Policy = CustomerMovementViewPolicy)]
    [ProducesResponseType(typeof(CustomerMovementDocumentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CustomerMovementDocumentDto>> GetCustomerMovementDocument(
        [FromQuery] CustomerMovementDocumentLookupHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.GetCustomerMovementDocumentAsync(request.ToApplicationRequest(), cancellationToken));

    [HttpGet("cari-hareketleri/eslesmeler")]
    [Authorize(Policy = CustomerMovementViewPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<CustomerMovementDocumentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<CustomerMovementDocumentDto>>> FindCustomerMovementDocuments(
        [FromQuery] CustomerMovementDocumentLookupHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.FindCustomerMovementDocumentsAsync(request.ToApplicationRequest(), cancellationToken));

    [HttpPut("cari-hareketleri")]
    [Authorize(Policy = CustomerMovementManagePolicy)]
    [ProducesResponseType(typeof(CustomerMovementDocumentUpdateResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CustomerMovementDocumentUpdateResponse>> UpdateCustomerMovementDocument(
        [FromBody] UpdateCustomerMovementDocumentHttpRequest request,
        CancellationToken cancellationToken)
    {
        var response = await service.UpdateCustomerMovementDocumentAsync(
            request.ToApplicationRequest(User.GetRequiredWarehouseNo()),
            cancellationToken);

        await RecordCustomerMovementFlowAsync(
            response.Document,
            DocumentFlowStep.DocumentUpdated,
            $"Cari hareket evraki duzenlendi. Guncellenen satir: {response.Summary.UpdatedRowCount}.",
            cancellationToken);

        return Ok(response);
    }

    [HttpDelete("cari-hareketleri")]
    [Authorize(Policy = CustomerMovementDeletePolicy)]
    [ProducesResponseType(typeof(MikroDocumentDeleteResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<MikroDocumentDeleteResponse>> DeleteCustomerMovementDocument(
        [FromQuery] CustomerMovementDocumentLookupHttpRequest request,
        CancellationToken cancellationToken)
    {
        var lookup = request.ToApplicationRequest();
        var beforeDelete = await service.GetCustomerMovementDocumentAsync(lookup, cancellationToken);
        var response = await service.DeleteCustomerMovementDocumentAsync(
            new DeleteCustomerMovementDocumentRequest(
                lookup,
                User.GetRequiredWarehouseNo(),
                request.HardDelete),
            cancellationToken);

        await RecordCustomerMovementFlowAsync(
            beforeDelete,
            DocumentFlowStep.DocumentDeleted,
            request.HardDelete
                ? $"Cari hareket evraki fiziksel olarak silindi. Evrak: {beforeDelete.Header.DocumentSerie} / {beforeDelete.Header.DocumentOrderNo}, silinen satir: {response.DeletedRowCount}."
                : $"Cari hareket evraki iptal edildi. Evrak: {beforeDelete.Header.DocumentSerie} / {beforeDelete.Header.DocumentOrderNo}, isaretlenen satir: {response.DeletedRowCount}.",
            cancellationToken);

        return Ok(response);
    }

    [HttpGet("firma-siparisleri")]
    [Authorize(Policy = CompanyOrderViewPolicy)]
    [ProducesResponseType(typeof(CompanyOrderDocumentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CompanyOrderDocumentDto>> GetCompanyOrderDocument(
        [FromQuery] CompanyOrderDocumentLookupHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.GetCompanyOrderDocumentAsync(request.ToApplicationRequest(), cancellationToken));

    [HttpGet("firma-siparisleri/eslesmeler")]
    [Authorize(Policy = CompanyOrderViewPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<CompanyOrderDocumentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<CompanyOrderDocumentDto>>> FindCompanyOrderDocuments(
        [FromQuery] CompanyOrderDocumentLookupHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.FindCompanyOrderDocumentsAsync(request.ToApplicationRequest(), cancellationToken));

    [HttpPut("firma-siparisleri")]
    [Authorize(Policy = CompanyOrderManagePolicy)]
    [ProducesResponseType(typeof(CompanyOrderDocumentUpdateResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CompanyOrderDocumentUpdateResponse>> UpdateCompanyOrderDocument(
        [FromBody] UpdateCompanyOrderDocumentHttpRequest request,
        CancellationToken cancellationToken)
    {
        var response = await service.UpdateCompanyOrderDocumentAsync(
            request.ToApplicationRequest(User.GetRequiredWarehouseNo()),
            cancellationToken);

        await RecordCompanyOrderFlowAsync(
            response.Document,
            DocumentFlowStep.DocumentUpdated,
            $"Firma siparis evraki duzenlendi. Guncellenen satir: {response.Summary.UpdatedRowCount}.",
            cancellationToken);

        return Ok(response);
    }

    [HttpDelete("firma-siparisleri")]
    [Authorize(Policy = CompanyOrderDeletePolicy)]
    [ProducesResponseType(typeof(MikroDocumentDeleteResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<MikroDocumentDeleteResponse>> DeleteCompanyOrderDocument(
        [FromQuery] CompanyOrderDocumentLookupHttpRequest request,
        CancellationToken cancellationToken)
    {
        var lookup = request.ToApplicationRequest();
        var beforeDelete = await service.GetCompanyOrderDocumentAsync(lookup, cancellationToken);
        var response = await service.DeleteCompanyOrderDocumentAsync(
            new DeleteCompanyOrderDocumentRequest(
                lookup,
                User.GetRequiredWarehouseNo(),
                request.HardDelete),
            cancellationToken);

        await RecordCompanyOrderFlowAsync(
            beforeDelete,
            DocumentFlowStep.DocumentDeleted,
            request.HardDelete
                ? $"Firma siparis evraki fiziksel olarak silindi. Evrak: {beforeDelete.Header.DocumentSerie} / {beforeDelete.Header.DocumentOrderNo}, silinen satir: {response.DeletedRowCount}."
                : $"Firma siparis evraki iptal edildi. Evrak: {beforeDelete.Header.DocumentSerie} / {beforeDelete.Header.DocumentOrderNo}, isaretlenen satir: {response.DeletedRowCount}.",
            cancellationToken);

        return Ok(response);
    }

    [HttpGet("depo-siparisleri")]
    [Authorize(Policy = WarehouseOrderViewPolicy)]
    [ProducesResponseType(typeof(WarehouseOrderDocumentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<WarehouseOrderDocumentDto>> GetWarehouseOrderDocument(
        [FromQuery] WarehouseOrderDocumentLookupHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.GetWarehouseOrderDocumentAsync(request.ToApplicationRequest(), cancellationToken));

    [HttpGet("depo-siparisleri/eslesmeler")]
    [Authorize(Policy = WarehouseOrderViewPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<WarehouseOrderDocumentDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<WarehouseOrderDocumentDto>>> FindWarehouseOrderDocuments(
        [FromQuery] WarehouseOrderDocumentLookupHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.FindWarehouseOrderDocumentsAsync(request.ToApplicationRequest(), cancellationToken));

    [HttpPut("depo-siparisleri")]
    [Authorize(Policy = WarehouseOrderManagePolicy)]
    [ProducesResponseType(typeof(WarehouseOrderDocumentUpdateResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<WarehouseOrderDocumentUpdateResponse>> UpdateWarehouseOrderDocument(
        [FromBody] UpdateWarehouseOrderDocumentHttpRequest request,
        CancellationToken cancellationToken)
    {
        var response = await service.UpdateWarehouseOrderDocumentAsync(
            request.ToApplicationRequest(User.GetRequiredWarehouseNo()),
            cancellationToken);

        await RecordWarehouseOrderFlowAsync(
            response.Document,
            DocumentFlowStep.DocumentUpdated,
            $"Depo siparis evraki duzenlendi. Guncellenen satir: {response.Summary.UpdatedRowCount}.",
            cancellationToken);

        return Ok(response);
    }

    [HttpDelete("depo-siparisleri")]
    [Authorize(Policy = WarehouseOrderDeletePolicy)]
    [ProducesResponseType(typeof(MikroDocumentDeleteResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<MikroDocumentDeleteResponse>> DeleteWarehouseOrderDocument(
        [FromQuery] WarehouseOrderDocumentLookupHttpRequest request,
        CancellationToken cancellationToken)
    {
        var lookup = request.ToApplicationRequest();
        var beforeDelete = await service.GetWarehouseOrderDocumentAsync(lookup, cancellationToken);
        var response = await service.DeleteWarehouseOrderDocumentAsync(
            new DeleteWarehouseOrderDocumentRequest(
                lookup,
                User.GetRequiredWarehouseNo(),
                request.HardDelete),
            cancellationToken);

        await RecordWarehouseOrderFlowAsync(
            beforeDelete,
            DocumentFlowStep.DocumentDeleted,
            request.HardDelete
                ? $"Depo siparis evraki fiziksel olarak silindi. Evrak: {beforeDelete.Header.DocumentSerie} / {beforeDelete.Header.DocumentOrderNo}, silinen satir: {response.DeletedRowCount}."
                : $"Depo siparis evraki iptal edildi. Evrak: {beforeDelete.Header.DocumentSerie} / {beforeDelete.Header.DocumentOrderNo}, isaretlenen satir: {response.DeletedRowCount}.",
            cancellationToken);

        return Ok(response);
    }

    private Task RecordReferenceFlowAsync(
        DocumentFlowType documentType,
        int sourceWarehouseNo,
        string entityKind,
        string entityKey,
        DocumentFlowStep step,
        string message,
        string documentNo,
        CancellationToken cancellationToken,
        int? targetWarehouseNo = null) =>
        documentFlowService.RecordAsync(
            new RecordDocumentFlowRequest(
                DocumentFlowKeys.CreateEntity(documentType, sourceWarehouseNo, entityKind, entityKey),
                documentType,
                sourceWarehouseNo,
                targetWarehouseNo,
                entityKind,
                0,
                step,
                DocumentFlowStatus.Succeeded,
                message,
                ChangedByUserId: User.GetRequiredUserId(),
                DocumentNo: documentNo,
                ExternalDocumentNo: entityKey),
            cancellationToken);

    private Task RecordStockMovementFlowAsync(
        StockMovementDocumentDto document,
        DocumentFlowStep step,
        string message,
        CancellationToken cancellationToken)
    {
        var identity = ResolveStockMovementFlowIdentity(document.Header);

        return documentFlowService.RecordAsync(
            new RecordDocumentFlowRequest(
                DocumentFlowKeys.Create(
                    identity.DocumentType,
                    identity.SourceWarehouseNo,
                    document.Header.DocumentSerie,
                    document.Header.DocumentOrderNo),
                identity.DocumentType,
                identity.SourceWarehouseNo,
                identity.TargetWarehouseNo,
                document.Header.DocumentSerie,
                document.Header.DocumentOrderNo,
                step,
                DocumentFlowStatus.Succeeded,
                message,
                ChangedByUserId: User.GetRequiredUserId(),
                DocumentNo: document.Header.DocumentNo,
                ExternalDocumentNo: document.Header.CustomerCode),
            cancellationToken);
    }

    private Task RecordCustomerMovementFlowAsync(
        CustomerMovementDocumentDto document,
        DocumentFlowStep step,
        string message,
        CancellationToken cancellationToken)
    {
        var sourceWarehouseNo = User.GetRequiredWarehouseNo();

        return documentFlowService.RecordAsync(
            new RecordDocumentFlowRequest(
                DocumentFlowKeys.Create(
                    DocumentFlowType.CustomerMovementDocument,
                    sourceWarehouseNo,
                    document.Header.DocumentSerie,
                    document.Header.DocumentOrderNo),
                DocumentFlowType.CustomerMovementDocument,
                sourceWarehouseNo,
                null,
                document.Header.DocumentSerie,
                document.Header.DocumentOrderNo,
                step,
                DocumentFlowStatus.Succeeded,
                message,
                ChangedByUserId: User.GetRequiredUserId(),
                DocumentNo: document.Header.DocumentNo,
                ExternalDocumentNo: document.Header.CustomerCode),
            cancellationToken);
    }

    private Task RecordCompanyOrderFlowAsync(
        CompanyOrderDocumentDto document,
        DocumentFlowStep step,
        string message,
        CancellationToken cancellationToken)
    {
        var sourceWarehouseNo = ResolveWarehouseNo(document.Header.WarehouseNo);

        return documentFlowService.RecordAsync(
            new RecordDocumentFlowRequest(
                DocumentFlowKeys.Create(
                    DocumentFlowType.IssuedCompanyOrder,
                    sourceWarehouseNo,
                    document.Header.DocumentSerie,
                    document.Header.DocumentOrderNo),
                DocumentFlowType.IssuedCompanyOrder,
                sourceWarehouseNo,
                null,
                document.Header.DocumentSerie,
                document.Header.DocumentOrderNo,
                step,
                DocumentFlowStatus.Succeeded,
                message,
                ChangedByUserId: User.GetRequiredUserId(),
                DocumentNo: document.Header.DocumentNo,
                ExternalDocumentNo: document.Header.CustomerCode),
            cancellationToken);
    }

    private Task RecordWarehouseOrderFlowAsync(
        WarehouseOrderDocumentDto document,
        DocumentFlowStep step,
        string message,
        CancellationToken cancellationToken)
    {
        var sourceWarehouseNo = ResolveWarehouseNo(document.Header.InWarehouseNo, document.Header.OutWarehouseNo);
        var targetWarehouseNo = ResolveNullableWarehouseNo(document.Header.OutWarehouseNo);

        return documentFlowService.RecordAsync(
            new RecordDocumentFlowRequest(
                DocumentFlowKeys.Create(
                    DocumentFlowType.IssuedWarehouseOrder,
                    sourceWarehouseNo,
                    document.Header.DocumentSerie,
                    document.Header.DocumentOrderNo),
                DocumentFlowType.IssuedWarehouseOrder,
                sourceWarehouseNo,
                targetWarehouseNo,
                document.Header.DocumentSerie,
                document.Header.DocumentOrderNo,
                step,
                DocumentFlowStatus.Succeeded,
                message,
                ChangedByUserId: User.GetRequiredUserId(),
                DocumentNo: document.Header.DocumentNo,
                ExternalDocumentNo: $"{document.Header.InWarehouseNo}->{document.Header.OutWarehouseNo}"),
            cancellationToken);
    }

    private DocumentFlowIdentity ResolveStockMovementFlowIdentity(StockMovementDocumentHeaderDto header)
    {
        var movementTypes = header.MovementTypes;

        if (header.DocumentType == CompanyDispatchDocumentType &&
            header.NormalReturn == NormalMovement &&
            movementTypes.Contains(OutgoingMovementType))
        {
            return new DocumentFlowIdentity(
                DocumentFlowType.CompanyShipment,
                ResolveWarehouseNo(header.OutputWarehouseNo),
                null);
        }

        if (header.DocumentType == CompanyDispatchDocumentType &&
            header.NormalReturn == ReturnMovement &&
            movementTypes.Contains(OutgoingMovementType))
        {
            return new DocumentFlowIdentity(
                DocumentFlowType.CompanyReturn,
                ResolveWarehouseNo(header.OutputWarehouseNo),
                null);
        }

        if (header.DocumentType == ReceivingReceiptDocumentType &&
            movementTypes.Contains(IncomingMovementType))
        {
            return new DocumentFlowIdentity(
                DocumentFlowType.CompanyReceiving,
                ResolveWarehouseNo(header.InputWarehouseNo),
                null);
        }

        if (header.DocumentType == InterWarehouseShipmentDocumentType &&
            movementTypes.Contains(InterWarehouseMovementType))
        {
            return new DocumentFlowIdentity(
                header.NormalReturn == ReturnMovement
                    ? DocumentFlowType.WarehouseReturn
                    : DocumentFlowType.InterWarehouseShipment,
                ResolveWarehouseNo(header.OutputWarehouseNo),
                ResolveNullableWarehouseNo(header.InputWarehouseNo));
        }

        return new DocumentFlowIdentity(
            DocumentFlowType.StockMovementDocument,
            ResolveWarehouseNo(header.OutputWarehouseNo, header.InputWarehouseNo),
            ResolveNullableWarehouseNo(header.InputWarehouseNo));
    }

    private int ResolveWarehouseNo(params int[] candidates) =>
        candidates.FirstOrDefault(candidate => candidate > 0) is var warehouseNo && warehouseNo > 0
            ? warehouseNo
            : User.GetRequiredWarehouseNo();

    private static int? ResolveNullableWarehouseNo(int warehouseNo) =>
        warehouseNo > 0 ? warehouseNo : null;

    private sealed record DocumentFlowIdentity(
        DocumentFlowType DocumentType,
        int SourceWarehouseNo,
        int? TargetWarehouseNo);
}

public sealed class StockCardSearchHttpRequest
{
    [StringLength(100)]
    public string? SearchText { get; init; }

    public bool IncludePassive { get; init; } = true;

    [Range(1, 200)]
    public int Take { get; init; } = 50;
}

public sealed class StockCardPatchHttpRequest
{
    [StringLength(127)]
    public string? Name { get; init; }

    [StringLength(50)]
    public string? ShortName { get; init; }

    [StringLength(127)]
    public string? ForeignName { get; init; }

    [StringLength(25)]
    public string? SupplierCode { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? StockType { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? CurrencyType { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? TrackingType { get; init; }

    [StringLength(10)]
    public string? Unit1Name { get; init; }

    [StringLength(10)]
    public string? Unit2Name { get; init; }

    [StringLength(10)]
    public string? Unit3Name { get; init; }

    [StringLength(10)]
    public string? Unit4Name { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? RetailTaxPointer { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? WholesaleTaxPointer { get; init; }

    [StringLength(25)]
    public string? CategoryCode { get; init; }

    [StringLength(25)]
    public string? MainGroupCode { get; init; }

    [StringLength(25)]
    public string? SubGroupCode { get; init; }

    [StringLength(25)]
    public string? BrandCode { get; init; }

    [StringLength(25)]
    public string? SectorCode { get; init; }

    [StringLength(25)]
    public string? RayonCode { get; init; }

    [StringLength(25)]
    public string? ManufacturerCode { get; init; }

    [StringLength(25)]
    public string? ResponsibilityCode { get; init; }

    [StringLength(25)]
    public string? ShelfCode { get; init; }

    [StringLength(4)]
    public string? Special1 { get; init; }

    [StringLength(4)]
    public string? Special2 { get; init; }

    [StringLength(4)]
    public string? Special3 { get; init; }

    public bool? SalesStopped { get; init; }

    public bool? OrderStopped { get; init; }

    public bool? ReceivingStopped { get; init; }

    public bool? IsPassive { get; init; }

    public bool? DiscountDisabled { get; init; }

    public StockCardPatchDto ToApplicationRequest() =>
        new(
            Name,
            ShortName,
            ForeignName,
            SupplierCode,
            StockType,
            CurrencyType,
            TrackingType,
            Unit1Name,
            Unit2Name,
            Unit3Name,
            Unit4Name,
            RetailTaxPointer,
            WholesaleTaxPointer,
            CategoryCode,
            MainGroupCode,
            SubGroupCode,
            BrandCode,
            SectorCode,
            RayonCode,
            ManufacturerCode,
            ResponsibilityCode,
            ShelfCode,
            Special1,
            Special2,
            Special3,
            SalesStopped,
            OrderStopped,
            ReceivingStopped,
            IsPassive,
            DiscountDisabled);
}

public sealed class StockCardWarehousePatchHttpRequest
{
    public bool? SalesStopped { get; init; }

    public bool? OrderStopped { get; init; }

    public bool? ReceivingStopped { get; init; }

    public bool? IsPassive { get; init; }

    public bool? DiscountDisabled { get; init; }

    public bool ResetToGlobal { get; init; }

    public StockCardWarehousePatchDto ToApplicationRequest() =>
        new(
            SalesStopped,
            OrderStopped,
            ReceivingStopped,
            IsPassive,
            DiscountDisabled,
            ResetToGlobal);
}

public sealed class StockCardWarehouseBulkPatchHttpRequest
{
    [MaxLength(500)]
    public int[] WarehouseNos { get; init; } = [];

    public bool ApplyToAllActiveWarehouses { get; init; }

    [Required]
    public StockCardWarehousePatchHttpRequest Patch { get; init; } = new();
}

public sealed class WarehouseCardSearchHttpRequest
{
    [StringLength(100)]
    public string? SearchText { get; init; }

    public bool IncludePassive { get; init; } = true;

    [Range(1, 200)]
    public int Take { get; init; } = 50;
}

public sealed class WarehouseCardPatchHttpRequest
{
    [StringLength(50)]
    public string? Name { get; init; }

    [StringLength(25)]
    public string? GroupCode { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? WarehouseType { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? ShipmentAutoPriceType { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? MovementType { get; init; }

    [StringLength(40)]
    public string? AccountingCode { get; init; }

    [StringLength(25)]
    public string? ResponsibilityCenter { get; init; }

    [StringLength(25)]
    public string? ProjectCode { get; init; }

    [StringLength(4)]
    public string? Special1 { get; init; }

    [StringLength(4)]
    public string? Special2 { get; init; }

    [StringLength(4)]
    public string? Special3 { get; init; }

    [Range(0, int.MaxValue)]
    public int? ShipmentAppliedPriceNo { get; init; }

    public DateTime? LockDate { get; init; }

    [StringLength(50)]
    public string? Street { get; init; }

    [StringLength(50)]
    public string? Neighborhood { get; init; }

    [StringLength(50)]
    public string? Avenue { get; init; }

    [StringLength(25)]
    public string? Quarter { get; init; }

    [StringLength(10)]
    public string? ApartmentNo { get; init; }

    [StringLength(10)]
    public string? ApartmentUnitNo { get; init; }

    [StringLength(8)]
    public string? PostalCode { get; init; }

    [StringLength(50)]
    public string? District { get; init; }

    [StringLength(50)]
    public string? City { get; init; }

    [StringLength(50)]
    public string? Country { get; init; }

    [StringLength(10)]
    public string? AddressCode { get; init; }

    public double? Latitude { get; init; }

    public double? Longitude { get; init; }

    [StringLength(50)]
    [EmailAddress]
    public string? AuthorizedEmail { get; init; }

    [StringLength(5)]
    public string? PhoneCountryCode { get; init; }

    [StringLength(5)]
    public string? PhoneAreaCode { get; init; }

    [StringLength(10)]
    public string? PhoneNo1 { get; init; }

    [StringLength(10)]
    public string? PhoneNo2 { get; init; }

    [StringLength(10)]
    public string? FaxNo { get; init; }

    public bool? ExcludedFromInventory { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? DetailTrackingType { get; init; }

    [StringLength(25)]
    public string? RegionCode { get; init; }

    public bool? OutgoingEDespatchEnabled { get; init; }

    public bool? IncomingEDespatchEnabled { get; init; }

    public bool? IsPassive { get; init; }

    public bool? IsHidden { get; init; }

    public bool? IsLocked { get; init; }

    public WarehouseCardPatchDto ToApplicationRequest() =>
        new(
            Name,
            GroupCode,
            WarehouseType,
            ShipmentAutoPriceType,
            MovementType,
            AccountingCode,
            ResponsibilityCenter,
            ProjectCode,
            Special1,
            Special2,
            Special3,
            ShipmentAppliedPriceNo,
            LockDate,
            Street,
            Neighborhood,
            Avenue,
            Quarter,
            ApartmentNo,
            ApartmentUnitNo,
            PostalCode,
            District,
            City,
            Country,
            AddressCode,
            Latitude,
            Longitude,
            AuthorizedEmail,
            PhoneCountryCode,
            PhoneAreaCode,
            PhoneNo1,
            PhoneNo2,
            FaxNo,
            ExcludedFromInventory,
            DetailTrackingType,
            RegionCode,
            OutgoingEDespatchEnabled,
            IncomingEDespatchEnabled,
            IsPassive,
            IsHidden,
            IsLocked);
}

public sealed class CustomerCardSearchHttpRequest
{
    [StringLength(100)]
    public string? SearchText { get; init; }

    public bool IncludePassive { get; init; } = true;

    [Range(1, 200)]
    public int Take { get; init; } = 50;
}

public sealed class CustomerCardPatchHttpRequest
{
    [StringLength(127)]
    public string? Title1 { get; init; }

    [StringLength(127)]
    public string? Title2 { get; init; }

    [StringLength(4)]
    public string? Special1 { get; init; }

    [StringLength(4)]
    public string? Special2 { get; init; }

    [StringLength(4)]
    public string? Special3 { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? MovementType { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? ConnectionType { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? PurchaseStockType { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? SalesStockType { get; init; }

    [StringLength(40)]
    public string? AccountingCode { get; init; }

    [StringLength(40)]
    public string? AccountingCode1 { get; init; }

    [StringLength(40)]
    public string? AccountingCode2 { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? CurrencyType { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? CurrencyType1 { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? CurrencyType2 { get; init; }

    [StringLength(50)]
    public string? TaxOffice { get; init; }

    [StringLength(15)]
    public string? TaxOfficeNo { get; init; }

    [StringLength(15)]
    public string? RegistryNo { get; init; }

    [StringLength(10)]
    public string? TaxNo { get; init; }

    [Range(0, int.MaxValue)]
    public int? SalesPriceListNo { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? PaymentType { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? PaymentDay { get; init; }

    [Range(0, int.MaxValue)]
    public int? PaymentPlanNo { get; init; }

    [Range(0, int.MaxValue)]
    public int? OptionDay { get; init; }

    [Range(0, int.MaxValue)]
    public int? InvoiceAddressNo { get; init; }

    [Range(0, int.MaxValue)]
    public int? ShippingAddressNo { get; init; }

    [StringLength(25)]
    public string? ParentCustomerCode { get; init; }

    [StringLength(25)]
    public string? SectorCode { get; init; }

    [StringLength(25)]
    public string? RegionCode { get; init; }

    [StringLength(25)]
    public string? GroupCode { get; init; }

    [StringLength(25)]
    public string? RepresentativeCode { get; init; }

    public bool? IsClosed { get; init; }

    public bool? IsLocked { get; init; }

    public bool? EInvoiceEnabled { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? DefaultEInvoiceType { get; init; }

    public bool? EDespatchEnabled { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? DefaultEDespatchType { get; init; }

    [StringLength(30)]
    public string? Website { get; init; }

    [StringLength(127)]
    [EmailAddress]
    public string? Email { get; init; }

    [StringLength(20)]
    public string? MobilePhone { get; init; }

    [Range(0, int.MaxValue)]
    public int? DefaultInputWarehouseNo { get; init; }

    [Range(0, int.MaxValue)]
    public int? DefaultOutputWarehouseNo { get; init; }

    [StringLength(80)]
    public string? KepAddress { get; init; }

    [StringLength(80)]
    [EmailAddress]
    public string? ReconciliationEmail { get; init; }

    [StringLength(25)]
    public string? MersisNo { get; init; }

    [StringLength(10)]
    public string? TaxOfficeCode { get; init; }

    public bool? RetailCustomer { get; init; }

    public CustomerCardPatchDto ToApplicationRequest() =>
        new(
            Title1,
            Title2,
            Special1,
            Special2,
            Special3,
            MovementType,
            ConnectionType,
            PurchaseStockType,
            SalesStockType,
            AccountingCode,
            AccountingCode1,
            AccountingCode2,
            CurrencyType,
            CurrencyType1,
            CurrencyType2,
            TaxOffice,
            TaxOfficeNo,
            RegistryNo,
            TaxNo,
            SalesPriceListNo,
            PaymentType,
            PaymentDay,
            PaymentPlanNo,
            OptionDay,
            InvoiceAddressNo,
            ShippingAddressNo,
            ParentCustomerCode,
            SectorCode,
            RegionCode,
            GroupCode,
            RepresentativeCode,
            IsClosed,
            IsLocked,
            EInvoiceEnabled,
            DefaultEInvoiceType,
            EDespatchEnabled,
            DefaultEDespatchType,
            Website,
            Email,
            MobilePhone,
            DefaultInputWarehouseNo,
            DefaultOutputWarehouseNo,
            KepAddress,
            ReconciliationEmail,
            MersisNo,
            TaxOfficeCode,
            RetailCustomer);
}

public sealed class CustomerAddressPatchHttpRequest
{
    public bool? IsPrintEnabled { get; init; }

    [StringLength(50)]
    public string? Street { get; init; }

    [StringLength(50)]
    public string? Neighborhood { get; init; }

    [StringLength(50)]
    public string? Avenue { get; init; }

    [StringLength(25)]
    public string? Quarter { get; init; }

    [StringLength(10)]
    public string? ApartmentNo { get; init; }

    [StringLength(10)]
    public string? ApartmentUnitNo { get; init; }

    [StringLength(8)]
    public string? PostalCode { get; init; }

    [StringLength(50)]
    public string? District { get; init; }

    [StringLength(50)]
    public string? City { get; init; }

    [StringLength(50)]
    public string? Country { get; init; }

    [StringLength(10)]
    public string? AddressCode { get; init; }

    [StringLength(5)]
    public string? PhoneCountryCode { get; init; }

    [StringLength(5)]
    public string? PhoneAreaCode { get; init; }

    [StringLength(10)]
    public string? PhoneNo1 { get; init; }

    [StringLength(10)]
    public string? PhoneNo2 { get; init; }

    [StringLength(10)]
    public string? FaxNo { get; init; }

    [StringLength(25)]
    public string? RepresentativeCode { get; init; }

    [StringLength(127)]
    public string? Note { get; init; }

    [Range(-90d, 90d)]
    public double? Latitude { get; init; }

    [Range(-180d, 180d)]
    public double? Longitude { get; init; }

    [StringLength(120)]
    public string? EInvoiceAlias { get; init; }

    [StringLength(120)]
    public string? EDespatchAlias { get; init; }

    public bool? IsPassive { get; init; }

    public bool? IsHidden { get; init; }

    public bool? IsLocked { get; init; }

    public CustomerAddressPatchDto ToApplicationRequest() =>
        new(
            IsPrintEnabled,
            Street,
            Neighborhood,
            Avenue,
            Quarter,
            ApartmentNo,
            ApartmentUnitNo,
            PostalCode,
            District,
            City,
            Country,
            AddressCode,
            PhoneCountryCode,
            PhoneAreaCode,
            PhoneNo1,
            PhoneNo2,
            FaxNo,
            RepresentativeCode,
            Note,
            Latitude,
            Longitude,
            EInvoiceAlias,
            EDespatchAlias,
            IsPassive,
            IsHidden,
            IsLocked);
}

public sealed class StockSalesPriceUpsertHttpRequest
{
    public string? PreviewVersion { get; init; }

    [Range(1, int.MaxValue)]
    public int PriceListNo { get; init; } = 1;

    [Range(0, int.MaxValue)]
    public int PaymentPlanNo { get; init; }

    [Range(1, 4)]
    public byte UnitPointer { get; init; } = 1;

    [Range(0.000001, double.MaxValue)]
    public double Price { get; init; }

    [Range(0, byte.MaxValue)]
    public byte CurrencyType { get; init; }

    [Range(0, byte.MaxValue)]
    public byte ChangeReason { get; init; } = 4;
}

public sealed class StockSalesPriceBulkUpsertHttpRequest
{
    public string? PreviewVersion { get; init; }

    [MaxLength(500)]
    public int[] WarehouseNos { get; init; } = [];

    public bool ApplyToAllActiveWarehouses { get; init; }

    [Range(1, int.MaxValue)]
    public int PriceListNo { get; init; } = 1;

    [Range(0, int.MaxValue)]
    public int PaymentPlanNo { get; init; }

    [Range(1, 4)]
    public byte UnitPointer { get; init; } = 1;

    [Range(0.000001, double.MaxValue)]
    public double Price { get; init; }

    [Range(0, byte.MaxValue)]
    public byte CurrencyType { get; init; }

    [Range(0, byte.MaxValue)]
    public byte ChangeReason { get; init; } = 4;
}

public sealed class StockSalesPriceDeleteHttpRequest
{
    public Guid? ExpectedGuid { get; init; }
    public DateTime? ExpectedUpdatedAt { get; init; }

    [Range(1, int.MaxValue)]
    public int PriceListNo { get; init; } = 1;

    [Range(0, int.MaxValue)]
    public int PaymentPlanNo { get; init; }

    [Range(1, 4)]
    public byte UnitPointer { get; init; } = 1;
}

public sealed class StockMovementDocumentLookupHttpRequest
{
    [Required]
    [StringLength(20)]
    public string DocumentSerie { get; init; } = string.Empty;

    [Range(0, int.MaxValue)]
    public int DocumentOrderNo { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? DocumentType { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? MovementType { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? MovementKind { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? NormalReturn { get; init; }

    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [Range(0, int.MaxValue)]
    public int? InputWarehouseNo { get; init; }

    [Range(0, int.MaxValue)]
    public int? OutputWarehouseNo { get; init; }

    public bool HardDelete { get; init; }

    public StockMovementDocumentLookupRequest ToApplicationRequest() =>
        new(
            DocumentSerie,
            DocumentOrderNo,
            DocumentType,
            MovementType,
            MovementKind,
            NormalReturn,
            WarehouseNo,
            InputWarehouseNo,
            OutputWarehouseNo);
}

public sealed class MikroDocumentSearchHttpRequest
{
    [Required]
    [StringLength(20)]
    public string DocumentSerie { get; init; } = string.Empty;

    [Range(0, int.MaxValue)]
    public int DocumentOrderNo { get; init; }

    public MikroDocumentSearchRequest ToApplicationRequest() =>
        new(DocumentSerie, DocumentOrderNo);
}

public sealed class UpdateStockMovementDocumentHttpRequest
{
    [Required]
    public StockMovementDocumentLookupHttpRequest Lookup { get; init; } = new();

    public StockMovementHeaderPatchHttpRequest? Header { get; init; }

    public IReadOnlyCollection<StockMovementLinePatchHttpRequest> Lines { get; init; } =
        Array.Empty<StockMovementLinePatchHttpRequest>();

    public UpdateStockMovementDocumentRequest ToApplicationRequest(int currentUserWarehouseNo) =>
        new(
            Lookup.ToApplicationRequest(),
            Header?.ToApplicationRequest(),
            Lines.Select(line => line.ToApplicationRequest()).ToArray(),
            currentUserWarehouseNo);
}

public sealed class StockMovementHeaderPatchHttpRequest
{
    public DateTime? MovementDate { get; init; }

    public DateTime? DocumentDate { get; init; }

    public DateTime? GoodsAcceptanceDate { get; init; }

    [StringLength(50)]
    public string? DocumentNo { get; init; }

    [StringLength(25)]
    public string? CustomerCode { get; init; }

    [Range(0, int.MaxValue)]
    public int? InputWarehouseNo { get; init; }

    [Range(0, int.MaxValue)]
    public int? OutputWarehouseNo { get; init; }

    [Range(0, int.MaxValue)]
    public int? ShippingWarehouseNo { get; init; }

    [StringLength(50)]
    public string? Description { get; init; }

    [StringLength(25)]
    public string? MovementGroupCode1 { get; init; }

    [StringLength(25)]
    public string? MovementGroupCode2 { get; init; }

    [StringLength(25)]
    public string? MovementGroupCode3 { get; init; }

    [StringLength(25)]
    public string? CustomerResponsibilityCenter { get; init; }

    [StringLength(25)]
    public string? StockResponsibilityCenter { get; init; }

    [StringLength(25)]
    public string? ProjectCode { get; init; }

    public StockMovementHeaderPatchDto ToApplicationRequest() =>
        new(
            MovementDate,
            DocumentDate,
            GoodsAcceptanceDate,
            DocumentNo,
            CustomerCode,
            InputWarehouseNo,
            OutputWarehouseNo,
            ShippingWarehouseNo,
            Description,
            MovementGroupCode1,
            MovementGroupCode2,
            MovementGroupCode3,
            CustomerResponsibilityCenter,
            StockResponsibilityCenter,
            ProjectCode);
}

public sealed class StockMovementLinePatchHttpRequest
{
    public Guid MovementGuid { get; init; }

    [Range(0, int.MaxValue)]
    public int? RowNo { get; init; }

    public DateTime? GoodsAcceptanceDate { get; init; }

    [StringLength(25)]
    public string? StockCode { get; init; }

    [Range(1, 4)]
    public byte? UnitPointer { get; init; }

    [Range(0, double.MaxValue)]
    public double? Quantity { get; init; }

    [Range(0, double.MaxValue)]
    public double? SecondaryQuantity { get; init; }

    [Range(0, double.MaxValue)]
    public double? Amount { get; init; }

    [Range(0, double.MaxValue)]
    public double? Discount1 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Discount2 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Discount3 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Discount4 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Discount5 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Discount6 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Expense1 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Expense2 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Expense3 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Expense4 { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? ExpenseTaxPointer { get; init; }

    [Range(0, double.MaxValue)]
    public double? ExpenseTaxAmount { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? TaxPointer { get; init; }

    [Range(0, double.MaxValue)]
    public double? TaxAmount { get; init; }

    [Range(0, double.MaxValue)]
    public double? NetWeight { get; init; }

    [Range(0, double.MaxValue)]
    public double? GrossWeight { get; init; }

    [StringLength(50)]
    public string? Description { get; init; }

    [StringLength(4)]
    public string? Special1 { get; init; }

    [StringLength(4)]
    public string? Special2 { get; init; }

    [StringLength(4)]
    public string? Special3 { get; init; }

    [StringLength(25)]
    public string? PartyCode { get; init; }

    [Range(0, int.MaxValue)]
    public int? LotNo { get; init; }

    [StringLength(25)]
    public string? ProjectCode { get; init; }

    [StringLength(25)]
    public string? CustomerResponsibilityCenter { get; init; }

    [StringLength(25)]
    public string? StockResponsibilityCenter { get; init; }

    [Range(0, int.MaxValue)]
    public int? InputWarehouseNo { get; init; }

    [Range(0, int.MaxValue)]
    public int? OutputWarehouseNo { get; init; }

    public StockMovementLinePatchDto ToApplicationRequest() =>
        new(
            MovementGuid,
            RowNo,
            GoodsAcceptanceDate,
            StockCode,
            UnitPointer,
            Quantity,
            SecondaryQuantity,
            Amount,
            Discount1,
            Discount2,
            Discount3,
            Discount4,
            Discount5,
            Discount6,
            Expense1,
            Expense2,
            Expense3,
            Expense4,
            ExpenseTaxPointer,
            ExpenseTaxAmount,
            TaxPointer,
            TaxAmount,
            NetWeight,
            GrossWeight,
            Description,
            Special1,
            Special2,
            Special3,
            PartyCode,
            LotNo,
            ProjectCode,
            CustomerResponsibilityCenter,
            StockResponsibilityCenter,
            InputWarehouseNo,
            OutputWarehouseNo);
}

public sealed class InventoryCountDocumentLookupHttpRequest
{
    [Range(1, int.MaxValue)]
    public int WarehouseNo { get; init; }

    [Range(0, int.MaxValue)]
    public int DocumentNo { get; init; }

    [Required]
    public DateTime? DocumentDate { get; init; }

    public InventoryCountDocumentLookupRequest ToApplicationRequest() =>
        new(
            WarehouseNo,
            DocumentNo,
            DocumentDate.GetValueOrDefault());
}

public sealed class InventoryCountDocumentSearchHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [Required]
    [Range(0, int.MaxValue)]
    public int DocumentNo { get; init; }

    public DateTime? DocumentDate { get; init; }

    public InventoryCountDocumentSearchRequest ToApplicationRequest() =>
        new(WarehouseNo, DocumentNo, DocumentDate);
}

public sealed class UpdateInventoryCountDocumentHttpRequest
{
    [Required]
    public InventoryCountDocumentLookupHttpRequest Lookup { get; init; } = new();

    public InventoryCountHeaderPatchHttpRequest? Header { get; init; }

    public IReadOnlyCollection<InventoryCountLinePatchHttpRequest> Lines { get; init; } =
        Array.Empty<InventoryCountLinePatchHttpRequest>();

    public UpdateInventoryCountDocumentRequest ToApplicationRequest(int currentUserWarehouseNo) =>
        new(
            Lookup.ToApplicationRequest(),
            Header?.ToApplicationRequest(),
            Lines.Select(line => line.ToApplicationRequest()).ToArray(),
            currentUserWarehouseNo);
}

public sealed class InventoryCountHeaderPatchHttpRequest
{
    public DateTime? DocumentDate { get; init; }

    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [StringLength(25)]
    public string? Name { get; init; }

    public InventoryCountHeaderPatchDto ToApplicationRequest() =>
        new(
            DocumentDate,
            WarehouseNo,
            Name);
}

public sealed class InventoryCountLinePatchHttpRequest
{
    public Guid CountGuid { get; init; }

    [Range(0, int.MaxValue)]
    public int? RowNo { get; init; }

    [StringLength(25)]
    public string? StockCode { get; init; }

    [StringLength(50)]
    public string? Barcode { get; init; }

    [Range(1, 4)]
    public byte? UnitPointer { get; init; }

    [Range(0, double.MaxValue)]
    public double? Quantity1 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Quantity2 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Quantity3 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Quantity4 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Quantity5 { get; init; }

    [StringLength(4)]
    public string? RayonCode { get; init; }

    [StringLength(4)]
    public string? CorridorCode { get; init; }

    [StringLength(4)]
    public string? ShelfCode { get; init; }

    [StringLength(25)]
    public string? PartyCode { get; init; }

    [Range(0, int.MaxValue)]
    public int? LotNo { get; init; }

    [StringLength(50)]
    public string? SerialNo { get; init; }

    [StringLength(4)]
    public string? Special1 { get; init; }

    [StringLength(4)]
    public string? Special2 { get; init; }

    [StringLength(4)]
    public string? Special3 { get; init; }

    public InventoryCountLinePatchDto ToApplicationRequest() =>
        new(
            CountGuid,
            RowNo,
            StockCode,
            Barcode,
            UnitPointer,
            Quantity1,
            Quantity2,
            Quantity3,
            Quantity4,
            Quantity5,
            RayonCode,
            CorridorCode,
            ShelfCode,
            PartyCode,
            LotNo,
            SerialNo,
            Special1,
            Special2,
            Special3);
}

public sealed class BanknoteTrackPatchHttpRequest
{
    public DateTime? BanknoteTrackDate { get; init; }

    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [Range(0d, double.MaxValue)]
    public double? TotalAmount { get; init; }

    [Range(0d, double.MaxValue)]
    public double? DeliveryTotalAmount { get; init; }

    [StringLength(100)]
    public string? Deliverer { get; init; }

    [StringLength(100)]
    public string? Receiver { get; init; }

    public BanknoteTrackPatchDto ToApplicationRequest() =>
        new(
            BanknoteTrackDate,
            WarehouseNo,
            TotalAmount,
            DeliveryTotalAmount,
            Deliverer,
            Receiver);
}

public sealed class CustomerMovementDocumentLookupHttpRequest
{
    [Required]
    [StringLength(20)]
    public string DocumentSerie { get; init; } = string.Empty;

    [Range(0, int.MaxValue)]
    public int DocumentOrderNo { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? DocumentType { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? MovementType { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? MovementKind { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? NormalReturn { get; init; }

    [StringLength(25)]
    public string? CustomerCode { get; init; }

    public bool HardDelete { get; init; }

    public CustomerMovementDocumentLookupRequest ToApplicationRequest() =>
        new(
            DocumentSerie,
            DocumentOrderNo,
            DocumentType,
            MovementType,
            MovementKind,
            NormalReturn,
            CustomerCode);
}

public sealed class UpdateCustomerMovementDocumentHttpRequest
{
    [Required]
    public CustomerMovementDocumentLookupHttpRequest Lookup { get; init; } = new();

    public CustomerMovementHeaderPatchHttpRequest? Header { get; init; }

    public IReadOnlyCollection<CustomerMovementLinePatchHttpRequest> Lines { get; init; } =
        Array.Empty<CustomerMovementLinePatchHttpRequest>();

    public UpdateCustomerMovementDocumentRequest ToApplicationRequest(int currentUserWarehouseNo) =>
        new(
            Lookup.ToApplicationRequest(),
            Header?.ToApplicationRequest(),
            Lines.Select(line => line.ToApplicationRequest()).ToArray(),
            currentUserWarehouseNo);
}

public sealed class CustomerMovementHeaderPatchHttpRequest
{
    public DateTime? MovementDate { get; init; }

    public DateTime? DocumentDate { get; init; }

    [StringLength(50)]
    public string? DocumentNo { get; init; }

    [StringLength(25)]
    public string? CustomerCode { get; init; }

    [StringLength(25)]
    public string? TurnoverCustomerCode { get; init; }

    [StringLength(40)]
    public string? Description { get; init; }

    [StringLength(25)]
    public string? SellerCode { get; init; }

    [StringLength(25)]
    public string? ProjectCode { get; init; }

    [StringLength(25)]
    public string? ResponsibilityCenter { get; init; }

    public CustomerMovementHeaderPatchDto ToApplicationRequest() =>
        new(
            MovementDate,
            DocumentDate,
            DocumentNo,
            CustomerCode,
            TurnoverCustomerCode,
            Description,
            SellerCode,
            ProjectCode,
            ResponsibilityCenter);
}

public sealed class CustomerMovementLinePatchHttpRequest
{
    public Guid MovementGuid { get; init; }

    [Range(0, int.MaxValue)]
    public int? RowNo { get; init; }

    [StringLength(25)]
    public string? CustomerCode { get; init; }

    [StringLength(25)]
    public string? TurnoverCustomerCode { get; init; }

    [Range(0, double.MaxValue)]
    public double? Quantity { get; init; }

    [Range(0, double.MaxValue)]
    public double? Amount { get; init; }

    [Range(0, double.MaxValue)]
    public double? SubAmount { get; init; }

    [Range(0, int.MaxValue)]
    public int? DueDay { get; init; }

    [Range(0, double.MaxValue)]
    public double? Discount1 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Discount2 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Discount3 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Discount4 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Discount5 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Discount6 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Expense1 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Expense2 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Expense3 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Expense4 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Tax1 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Tax2 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Tax3 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Tax4 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Tax5 { get; init; }

    [StringLength(40)]
    public string? Description { get; init; }

    [StringLength(4)]
    public string? Special1 { get; init; }

    [StringLength(4)]
    public string? Special2 { get; init; }

    [StringLength(4)]
    public string? Special3 { get; init; }

    [StringLength(25)]
    public string? SellerCode { get; init; }

    [StringLength(25)]
    public string? ProjectCode { get; init; }

    [StringLength(25)]
    public string? ResponsibilityCenter { get; init; }

    public CustomerMovementLinePatchDto ToApplicationRequest() =>
        new(
            MovementGuid,
            RowNo,
            CustomerCode,
            TurnoverCustomerCode,
            Quantity,
            Amount,
            SubAmount,
            DueDay,
            Discount1,
            Discount2,
            Discount3,
            Discount4,
            Discount5,
            Discount6,
            Expense1,
            Expense2,
            Expense3,
            Expense4,
            Tax1,
            Tax2,
            Tax3,
            Tax4,
            Tax5,
            Description,
            Special1,
            Special2,
            Special3,
            SellerCode,
            ProjectCode,
            ResponsibilityCenter);
}

public sealed class CompanyOrderDocumentLookupHttpRequest
{
    [Required]
    [StringLength(20)]
    public string DocumentSerie { get; init; } = string.Empty;

    [Range(0, int.MaxValue)]
    public int DocumentOrderNo { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? OrderType { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? OrderKind { get; init; }

    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [StringLength(25)]
    public string? CustomerCode { get; init; }

    public bool HardDelete { get; init; }

    public CompanyOrderDocumentLookupRequest ToApplicationRequest() =>
        new(
            DocumentSerie,
            DocumentOrderNo,
            OrderType,
            OrderKind,
            WarehouseNo,
            CustomerCode);
}

public sealed class UpdateCompanyOrderDocumentHttpRequest
{
    [Required]
    public CompanyOrderDocumentLookupHttpRequest Lookup { get; init; } = new();

    public CompanyOrderHeaderPatchHttpRequest? Header { get; init; }

    public IReadOnlyCollection<CompanyOrderLinePatchHttpRequest> Lines { get; init; } =
        Array.Empty<CompanyOrderLinePatchHttpRequest>();

    public UpdateCompanyOrderDocumentRequest ToApplicationRequest(int currentUserWarehouseNo) =>
        new(
            Lookup.ToApplicationRequest(),
            Header?.ToApplicationRequest(),
            Lines.Select(line => line.ToApplicationRequest()).ToArray(),
            currentUserWarehouseNo);
}

public sealed class CompanyOrderHeaderPatchHttpRequest
{
    public DateTime? OrderDate { get; init; }

    public DateTime? DeliveryDate { get; init; }

    public DateTime? DocumentDate { get; init; }

    [StringLength(50)]
    public string? DocumentNo { get; init; }

    [StringLength(25)]
    public string? CustomerCode { get; init; }

    [Range(0, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [StringLength(25)]
    public string? SellerCode { get; init; }

    [StringLength(50)]
    public string? Description1 { get; init; }

    [StringLength(50)]
    public string? Description2 { get; init; }

    [StringLength(4)]
    public string? DeliveryType { get; init; }

    [Range(0, int.MaxValue)]
    public int? AddressNo { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? CurrencyType { get; init; }

    [Range(0, double.MaxValue)]
    public double? CurrencyRate { get; init; }

    [Range(0, double.MaxValue)]
    public double? AlternativeCurrencyRate { get; init; }

    public bool? CanBeCalled { get; init; }

    public bool? IsClosed { get; init; }

    [StringLength(25)]
    public string? CloseReasonCode { get; init; }

    [StringLength(25)]
    public string? ProjectCode { get; init; }

    [StringLength(25)]
    public string? CustomerResponsibilityCenter { get; init; }

    [StringLength(25)]
    public string? StockResponsibilityCenter { get; init; }

    public CompanyOrderHeaderPatchDto ToApplicationRequest() =>
        new(
            OrderDate,
            DeliveryDate,
            DocumentDate,
            DocumentNo,
            CustomerCode,
            WarehouseNo,
            SellerCode,
            Description1,
            Description2,
            DeliveryType,
            AddressNo,
            CurrencyType,
            CurrencyRate,
            AlternativeCurrencyRate,
            CanBeCalled,
            IsClosed,
            CloseReasonCode,
            ProjectCode,
            CustomerResponsibilityCenter,
            StockResponsibilityCenter);
}

public sealed class CompanyOrderLinePatchHttpRequest
{
    public Guid OrderGuid { get; init; }

    [Range(0, int.MaxValue)]
    public int? RowNo { get; init; }

    public DateTime? DeliveryDate { get; init; }

    [StringLength(25)]
    public string? StockCode { get; init; }

    [Range(1, 4)]
    public byte? UnitPointer { get; init; }

    [Range(0, double.MaxValue)]
    public double? Quantity { get; init; }

    [Range(0, double.MaxValue)]
    public double? DeliveredQuantity { get; init; }

    [Range(0, double.MaxValue)]
    public double? UnitPrice { get; init; }

    [Range(0, double.MaxValue)]
    public double? Amount { get; init; }

    [Range(0, int.MaxValue)]
    public int? PriceListNo { get; init; }

    public DateTime? ValidUntil { get; init; }

    [Range(0, double.MaxValue)]
    public double? ReservedQuantity { get; init; }

    [Range(0, double.MaxValue)]
    public double? DeliveredFromReservation { get; init; }

    [Range(0, double.MaxValue)]
    public double? Discount1 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Discount2 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Discount3 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Discount4 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Discount5 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Discount6 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Expense1 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Expense2 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Expense3 { get; init; }

    [Range(0, double.MaxValue)]
    public double? Expense4 { get; init; }

    [Range(0, byte.MaxValue)]
    public byte? TaxPointer { get; init; }

    [Range(0, double.MaxValue)]
    public double? TaxAmount { get; init; }

    [StringLength(50)]
    public string? Description1 { get; init; }

    [StringLength(50)]
    public string? Description2 { get; init; }

    [StringLength(4)]
    public string? Special1 { get; init; }

    [StringLength(4)]
    public string? Special2 { get; init; }

    [StringLength(4)]
    public string? Special3 { get; init; }

    [StringLength(25)]
    public string? PackageCode { get; init; }

    [StringLength(25)]
    public string? PartyCode { get; init; }

    [Range(0, int.MaxValue)]
    public int? LotNo { get; init; }

    [StringLength(25)]
    public string? ProjectCode { get; init; }

    [StringLength(25)]
    public string? CustomerResponsibilityCenter { get; init; }

    [StringLength(25)]
    public string? StockResponsibilityCenter { get; init; }

    public bool? CanBeCalled { get; init; }

    public bool? IsClosed { get; init; }

    [StringLength(25)]
    public string? CloseReasonCode { get; init; }

    public CompanyOrderLinePatchDto ToApplicationRequest() =>
        new(
            OrderGuid,
            RowNo,
            DeliveryDate,
            StockCode,
            UnitPointer,
            Quantity,
            DeliveredQuantity,
            UnitPrice,
            Amount,
            PriceListNo,
            ValidUntil,
            ReservedQuantity,
            DeliveredFromReservation,
            Discount1,
            Discount2,
            Discount3,
            Discount4,
            Discount5,
            Discount6,
            Expense1,
            Expense2,
            Expense3,
            Expense4,
            TaxPointer,
            TaxAmount,
            Description1,
            Description2,
            Special1,
            Special2,
            Special3,
            PackageCode,
            PartyCode,
            LotNo,
            ProjectCode,
            CustomerResponsibilityCenter,
            StockResponsibilityCenter,
            CanBeCalled,
            IsClosed,
            CloseReasonCode);
}

public sealed class WarehouseOrderDocumentLookupHttpRequest
{
    [Required]
    [StringLength(20)]
    public string DocumentSerie { get; init; } = string.Empty;

    [Range(0, int.MaxValue)]
    public int DocumentOrderNo { get; init; }

    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [Range(1, int.MaxValue)]
    public int? InWarehouseNo { get; init; }

    [Range(1, int.MaxValue)]
    public int? OutWarehouseNo { get; init; }

    public bool HardDelete { get; init; }

    public WarehouseOrderDocumentLookupRequest ToApplicationRequest() =>
        new(
            DocumentSerie,
            DocumentOrderNo,
            WarehouseNo,
            InWarehouseNo,
            OutWarehouseNo);
}

public sealed class UpdateWarehouseOrderDocumentHttpRequest
{
    [Required]
    public WarehouseOrderDocumentLookupHttpRequest Lookup { get; init; } = new();

    public WarehouseOrderHeaderPatchHttpRequest? Header { get; init; }

    public IReadOnlyCollection<WarehouseOrderLinePatchHttpRequest> Lines { get; init; } =
        Array.Empty<WarehouseOrderLinePatchHttpRequest>();

    public UpdateWarehouseOrderDocumentRequest ToApplicationRequest(int currentUserWarehouseNo) =>
        new(
            Lookup.ToApplicationRequest(),
            Header?.ToApplicationRequest(),
            Lines.Select(line => line.ToApplicationRequest()).ToArray(),
            currentUserWarehouseNo);
}

public sealed class WarehouseOrderHeaderPatchHttpRequest
{
    public DateTime? OrderDate { get; init; }

    public DateTime? DeliveryDate { get; init; }

    public DateTime? DocumentDate { get; init; }

    [StringLength(50)]
    public string? DocumentNo { get; init; }

    [Range(0, int.MaxValue)]
    public int? InWarehouseNo { get; init; }

    [Range(0, int.MaxValue)]
    public int? OutWarehouseNo { get; init; }

    [StringLength(50)]
    public string? Description { get; init; }

    public bool? IsClosed { get; init; }

    [StringLength(25)]
    public string? CloseReasonCode { get; init; }

    [StringLength(25)]
    public string? ProjectCode { get; init; }

    [StringLength(25)]
    public string? ResponsibilityCenter { get; init; }

    public WarehouseOrderHeaderPatchDto ToApplicationRequest() =>
        new(
            OrderDate,
            DeliveryDate,
            DocumentDate,
            DocumentNo,
            InWarehouseNo,
            OutWarehouseNo,
            Description,
            IsClosed,
            CloseReasonCode,
            ProjectCode,
            ResponsibilityCenter);
}

public sealed class WarehouseOrderLinePatchHttpRequest
{
    public Guid OrderGuid { get; init; }

    [Range(0, int.MaxValue)]
    public int? RowNo { get; init; }

    public DateTime? DeliveryDate { get; init; }

    [StringLength(25)]
    public string? StockCode { get; init; }

    [Range(1, 4)]
    public byte? UnitPointer { get; init; }

    [Range(0, double.MaxValue)]
    public double? Quantity { get; init; }

    [Range(0, double.MaxValue)]
    public double? DeliveredQuantity { get; init; }

    [Range(0, double.MaxValue)]
    public double? UnitPrice { get; init; }

    [Range(0, double.MaxValue)]
    public double? Amount { get; init; }

    [StringLength(50)]
    public string? Description { get; init; }

    [Range(0, int.MaxValue)]
    public int? PriceListNo { get; init; }

    public DateTime? ValidUntil { get; init; }

    [Range(0, double.MaxValue)]
    public double? ReservedQuantity { get; init; }

    [Range(0, double.MaxValue)]
    public double? DeliveredFromReservation { get; init; }

    [StringLength(4)]
    public string? Special1 { get; init; }

    [StringLength(4)]
    public string? Special2 { get; init; }

    [StringLength(4)]
    public string? Special3 { get; init; }

    [Range(0, int.MaxValue)]
    public int? InWarehouseNo { get; init; }

    [Range(0, int.MaxValue)]
    public int? OutWarehouseNo { get; init; }

    public bool? IsClosed { get; init; }

    [StringLength(25)]
    public string? CloseReasonCode { get; init; }

    [StringLength(25)]
    public string? PackageCode { get; init; }

    [StringLength(25)]
    public string? ProjectCode { get; init; }

    [StringLength(25)]
    public string? ResponsibilityCenter { get; init; }

    public WarehouseOrderLinePatchDto ToApplicationRequest() =>
        new(
            OrderGuid,
            RowNo,
            DeliveryDate,
            StockCode,
            UnitPointer,
            Quantity,
            DeliveredQuantity,
            UnitPrice,
            Amount,
            Description,
            PriceListNo,
            ValidUntil,
            ReservedQuantity,
            DeliveredFromReservation,
            Special1,
            Special2,
            Special3,
            InWarehouseNo,
            OutWarehouseNo,
            IsClosed,
            CloseReasonCode,
            PackageCode,
            ProjectCode,
            ResponsibilityCenter);
}
