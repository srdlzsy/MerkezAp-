using System.Text.Json;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.Hks;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.EntegrasyonIslemleri.Hks;

public sealed class HksServiceTests
{
    [Fact]
    public void OperationCatalog_ContainsAllPublishedMethodsWithSeparatePermissions()
    {
        var service = CreateService();

        var operations = service.GetOperations();

        Assert.Equal(24, operations.Count);
        Assert.Equal(8, operations.Count(item => item.Service == "genel"));
        Assert.Equal(6, operations.Count(item => item.Service == "urun"));
        Assert.Equal(10, operations.Count(item => item.Service == "bildirim"));
        Assert.Single(operations, item => item.IsWrite);
        Assert.All(operations.Where(item => item.IsWrite), item =>
            Assert.Equal("entegrasyon-islemleri.hks.notifications-create", item.PermissionCode));
        Assert.All(operations, item => Assert.False(item.IsEnabled));
        Assert.False(operations.Single(item => item.IsWrite).IsEnabled);
    }

    [Fact]
    public async Task WriteOperation_IsClosedWithoutExplicitServerFlag()
    {
        var service = CreateService();
        using var request = JsonDocument.Parse("[]");

        await Assert.ThrowsAsync<HksUnavailableException>(() => service.ExecuteAsync(
            "BildirimServisBildirimKaydet", request.RootElement, CancellationToken.None));
    }

    [Fact]
    public async Task ReadOperation_RequiresServerCredentialsBeforeAnyNetworkCall()
    {
        var service = CreateService();
        using var request = JsonDocument.Parse("{}");

        await Assert.ThrowsAsync<HksUnavailableException>(() => service.ExecuteAsync(
            "GenelServisUlkeler", request.RootElement, CancellationToken.None));
    }

    [Fact]
    public async Task WriteOperation_RejectsMissingUniqueIdBeforeAnyNetworkCall()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Hks:UserName"] = "test-user",
            ["Hks:Password"] = "test-password",
            ["Hks:ServicePassword"] = "test-service-password",
            ["Hks:EnableNotifications"] = "true"
        }).Build();
        var service = new HksService(configuration);
        using var request = JsonDocument.Parse("[{}]");

        Assert.True(service.GetOperations().Single(item => item.IsWrite).IsEnabled);
        await Assert.ThrowsAsync<ArgumentException>(() => service.ExecuteAsync(
            "BildirimServisBildirimKaydet", request.RootElement, CancellationToken.None));
    }

    [Fact]
    public void RequestTemplates_NeverIncludeCredentialFields()
    {
        var service = CreateService();

        foreach (var operation in service.GetOperations())
        {
            var template = operation.RequestTemplate.ToString();
            Assert.DoesNotContain("Password", template, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("UserName", template, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static HksService CreateService() => new(new ConfigurationBuilder().Build());
}
