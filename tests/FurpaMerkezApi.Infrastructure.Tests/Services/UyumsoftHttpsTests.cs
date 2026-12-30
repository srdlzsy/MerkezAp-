using System.ServiceModel;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.UyumsoftServisleri;
using System.ServiceModel.Description;
using FurpaMerkezApi.Infrastructure.Services;
using FurpaMerkezApi.Infrastructure.Services.ServiceReferences.Uyumsoft.Invoice;
using FurpaMerkezApi.Infrastructure.Services.ServiceReferences.Uyumsoft.Despatch;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Services;

public sealed class UyumsoftHttpsTests
{
    private const string Legacy = "http://efatura.uyumsoft.com.tr/Services/";
    private const string Secure = "https://efatura.uyumsoft.com.tr/Services/";
    private const string Despatch = "DespatchIntegration";

    [Theory]
    [InlineData(Legacy)]
    [InlineData(Secure)]
    public void ConfiguredClients_UseHttpsWithOriginalQuotasAndTimeouts(string root)
    {
        var options = new UyumsoftServiceEndpointOptions(root + "BasicIntegration", "", "test-account", "sample", "", 135);
        using var invoice = UyumsoftWcfClientHelper.CreateInvoiceClient(options);
        using var despatch = UyumsoftWcfClientHelper.CreateDespatchClient(options with { EndpointUrl = root + Despatch });
        CheckTransport(invoice.Endpoint, "Integration");
        CheckTransport(despatch.Endpoint, Despatch);
        Assert.Equal("test-account", invoice.ClientCredentials.UserName.UserName);
        Assert.Equal("sample", despatch.ClientCredentials.UserName.Password);
        Assert.Equal(TimeSpan.FromSeconds(135), invoice.Endpoint.Binding.SendTimeout);
        Assert.Equal(TimeSpan.FromSeconds(135), despatch.Endpoint.Binding.ReceiveTimeout);
    }

    [Theory]
    [InlineData(UyumsoftConnectedServiceKind.EInvoice, typeof(IIntegration))]
    [InlineData(UyumsoftConnectedServiceKind.EDespatch, typeof(IDespatchIntegration))]
    public void Catalog_OnlyExposesOperationsInTheHttpsContract(UyumsoftConnectedServiceKind kind, Type contract)
    {
        var catalog = UyumsoftConnectedServiceCatalog.GetService(kind);
        Assert.Equal(contract.Name, catalog.ContractName);
        Assert.Equal(Secure + contract.Name[1..], catalog.DefaultEndpointUrl);
        Assert.Equal(catalog.DefaultEndpointUrl + "?wsdl", catalog.DefaultWsdlUrl);
        Assert.All(catalog.Operations, item =>
        {
            var operation = contract.GetMethod(item.OperationName + "Async");
            Assert.NotNull(operation);
            Assert.DoesNotContain(operation.GetParameters(), p => p.Name == "userInfo");
        });
    }

    [Fact]
    public void GeneratedDefaults_UseHttpsEvenWithoutConfiguration()
    {
        using var invoice = new IntegrationClient();
        using var despatch = new DespatchIntegrationClient();
        CheckTransport(invoice.Endpoint, "Integration");
        CheckTransport(despatch.Endpoint, Despatch);
        Assert.Equal(Secure + "Integration?wsdl", UyumsoftHttps.Normalize(Legacy + "BasicIntegration?wsdl"));
        Assert.Equal(Secure + Despatch + "?wsdl", UyumsoftHttps.Normalize(Legacy + "BasicDespatchIntegration" + "?wsdl"));
    }

    [Theory]
    [InlineData("http://example.test/Services/BasicIntegration")]
    [InlineData("http://efatura.uyumsoft.com.tr:8080/Services/BasicIntegration")]
    [InlineData(Legacy + "Other")]
    public void UnexpectedPlaintextEndpoint_IsRejected(string url)
    {
        Assert.Throws<InvalidOperationException>(() => UyumsoftWcfClientHelper.CreateInvoiceClient(new UyumsoftServiceEndpointOptions(url, "", "", "", "")));
    }

    [Fact]
    public void Recovery_OnlyAcceptsTheSameProductionServiceAndUsernameAfterUpgrade()
    {
        var saved = new EDespatchRecoveryState(Legacy + "BasicDespatchIntegration", "same-account");
        var current = new EDespatchOptions(Secure + Despatch, "same-account", "", "", "", "", "", "", 60);
        Assert.True(saved.MatchesAccount(current));
        Assert.False(saved.MatchesAccount(current with { Username = "another" }));
        Assert.False(saved.MatchesAccount(current with { EndpointUrl = Secure + "Integration" }));
        Assert.False(saved.MatchesAccount(current with { EndpointUrl = Legacy + "BasicDespatchIntegration" }));
        Assert.False(saved.MatchesAccount(current with { EndpointUrl = "https://example.test/Services/" + Despatch }));
        Assert.False((saved with { EndpointUrl = Legacy + "BasicDespatchIntegration" + "?other" }).MatchesAccount(current));
    }

    private static void CheckTransport(ServiceEndpoint endpoint, string service)
    {
        Assert.Equal(Secure + service, endpoint.Address.Uri.AbsoluteUri);
        var binding = Assert.IsType<BasicHttpBinding>(endpoint.Binding);
        Assert.Equal(BasicHttpSecurityMode.TransportWithMessageCredential, binding.Security.Mode);
        Assert.Equal(BasicHttpMessageCredentialType.UserName, binding.Security.Message.ClientCredentialType);
        Assert.Equal("https", binding.Scheme);
        Assert.True(binding.AllowCookies);
        Assert.Equal((long)int.MaxValue, binding.MaxReceivedMessageSize);
        Assert.Equal(int.MaxValue, binding.MaxBufferSize);
    }
}
