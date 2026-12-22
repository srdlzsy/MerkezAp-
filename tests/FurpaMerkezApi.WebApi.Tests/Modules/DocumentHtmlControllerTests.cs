using System.Reflection;
using System.Security.Claims;
using FurpaMerkezApi.Application.Abstractions.Services;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.UyumsoftServisleri;
using FurpaMerkezApi.Application.Security;
using FurpaMerkezApi.WebApi.Controllers.Modules.IadeIslemleri.DepoIadeleri;
using FurpaMerkezApi.WebApi.Controllers.Modules.IadeIslemleri.FirmaIadeleri;
using FurpaMerkezApi.WebApi.Controllers.Modules.SevkIslemleri.FirmaSevkleri;
using FurpaMerkezApi.WebApi.Controllers.Modules.SevkIslemleri.DepolarArasiSevkler;
using FurpaMerkezApi.WebApi.Controllers.Modules.FaturaIslemleri.FaturaGoruntuleme;
using FurpaMerkezApi.WebApi.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Modules;

public sealed class DocumentHtmlControllerTests
{
    public static TheoryData<Type, EDespatchDocumentType> DespatchControllers => new()
    {
        { typeof(FirmaIadeleriController), EDespatchDocumentType.CompanyReturn },
        { typeof(DepoIadeleriController), EDespatchDocumentType.WarehouseReturn },
        { typeof(FirmaSevkleriController), EDespatchDocumentType.OutgoingCompanyShipment },
        { typeof(DepolarArasiSevklerController), EDespatchDocumentType.InterWarehouseShipment }
    };

    [Theory]
    [MemberData(nameof(DespatchControllers))]
    public async Task Html_UsesPdfWarehouseScopeAndReadOnlyService(Type type, EDespatchDocumentType documentType)
    {
        var service = DispatchProxy.Create<IEDespatchService, ReadOnlyProxy>();
        var proxy = (ReadOnlyProxy)(object)service;
        var controller = CreateController(type, service);
        var method = type.GetMethod("GetEDespatchHtml")!;
        var pdfPolicy = type.GetMethod("GetEDespatchPdf")!.GetCustomAttribute<AuthorizeAttribute>()!.Policy;
        Assert.Equal(pdfPolicy, method.GetCustomAttribute<AuthorizeAttribute>()!.Policy);
        Assert.True(method.GetCustomAttribute<ResponseCacheAttribute>()!.NoStore);
        Assert.Null(method.GetCustomAttribute<AllowAnonymousAttribute>());
        var task = (Task<ActionResult<DocumentHtmlResponse>>)method.Invoke(controller, ["F116", 42, null, CancellationToken.None])!;
        var result = Assert.IsType<OkObjectResult>((await task).Result);
        Assert.Equal("<p>Belge</p>", Assert.IsType<DocumentHtmlResponse>(result.Value).HtmlContent);
        Assert.Equal(new GetEDespatchPdfRequest(documentType, 116, "F116", 42), proxy.Request);
    }

    [Theory]
    [MemberData(nameof(DespatchControllers))]
    public async Task Html_RejectsAnotherBranchBeforeCallingUpstream(Type type, EDespatchDocumentType _)
    {
        var service = DispatchProxy.Create<IEDespatchService, ReadOnlyProxy>();
        var controller = CreateController(type, service);
        var task = (Task<ActionResult<DocumentHtmlResponse>>)type.GetMethod("GetEDespatchHtml")!
            .Invoke(controller, ["F117", 42, 117, CancellationToken.None])!;
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => task);
        Assert.Null(((ReadOnlyProxy)(object)service).Request);
    }

    [Fact]
    public async Task InvoiceHtml_UsesExistingDetailPermissionAndReadOnlyQuery()
    {
        var query = DispatchProxy.Create<IUyumsoftConnectedQueryService, ReadOnlyProxy>();
        var controller = CreateController(typeof(FaturaGoruntulemeController), query);
        var method = typeof(FaturaGoruntulemeController).GetMethod("GetHtml")!;
        Assert.Equal("fatura-islemleri.fatura-goruntuleme.detail",
            method.GetCustomAttribute<AuthorizeAttribute>()!.Policy);
        Assert.True(method.GetCustomAttribute<ResponseCacheAttribute>()!.NoStore);
        var task = (Task<ActionResult<DocumentHtmlResponse>>)method.Invoke(controller, ["uuid", CancellationToken.None])!;
        Assert.IsType<OkObjectResult>((await task).Result);
        Assert.Equal("uuid", ((ReadOnlyProxy)(object)query).Request);
    }

    private static ControllerBase CreateController(Type type, object service)
    {
        var args = type.GetConstructors().Single().GetParameters()
            .Select(parameter => parameter.ParameterType.IsInstanceOfType(service) ? service : null).ToArray();
        var controller = (ControllerBase)Activator.CreateInstance(type, args)!;
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("warehouse_no", "116")], "Test")) } };
        return controller;
    }

    public class ReadOnlyProxy : DispatchProxy
    {
        public object? Request { get; private set; }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            Assert.Contains(method!.Name, new[] { "GetHtmlAsync", "GetInboxInvoiceHtmlAsync" });
            Request = args![0];
            return Task.FromResult(new DocumentHtmlResponse("<p>Belge</p>"));
        }
    }
}
