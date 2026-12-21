using System.Text.Json;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.ApiAyarlari;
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
        Assert.All(operations, item => Assert.Equal("HKS sunucu kimlik bilgileri eksik.", item.DisabledReason));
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
    public async Task DisabledIntegration_BlocksReadsEvenWhenCredentialsExist()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Hks:Enabled"] = "false",
            ["Hks:UserName"] = "test-user",
            ["Hks:Password"] = "test-password",
            ["Hks:ServicePassword"] = "test-service-password"
        }).Build();
        var service = new HksService(configuration);
        using var request = JsonDocument.Parse("{}");

        Assert.All(service.GetOperations(), item => Assert.False(item.IsEnabled));
        Assert.All(service.GetOperations(), item => Assert.Equal("HKS erisimi API ayarlarinda kapali.", item.DisabledReason));
        await Assert.ThrowsAsync<HksUnavailableException>(() => service.ExecuteAsync(
            "GenelServisUlkeler", request.RootElement, CancellationToken.None));
    }

    [Fact]
    public void RuntimeOverride_ChangesOperationAvailabilityWithoutExposingCredentials()
    {
        var baseline = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Hks:UserName"] = "test-user",
            ["Hks:Password"] = "test-password",
            ["Hks:ServicePassword"] = "test-service-password",
            ["Hks:EnableNotifications"] = "false"
        }).Build();
        var catalog = ApiRuntimeSettingsCatalog.Create(baseline);
        var provider = new DatabaseRuntimeConfigurationProvider("Server=.;Database=Unused;", catalog);
        var configuration = new ConfigurationBuilder().AddConfiguration(baseline)
            .Add(new TestProviderSource(provider)).Build();
        var service = new HksService(configuration);

        Assert.False(service.GetOperations().Single(item => item.IsWrite).IsEnabled);
        provider.ApplyOverridesForTesting(new Dictionary<string, string>
        {
            ["Hks"] = """{"enabled":true,"enableNotifications":true}"""
        });
        Assert.True(service.GetOperations().Single(item => item.IsWrite).IsEnabled);
        Assert.Null(service.GetOperations().Single(item => item.IsWrite).DisabledReason);
        Assert.Equal("test-user", configuration["Hks:UserName"]);
        provider.ApplyOverridesForTesting(new Dictionary<string, string>
        {
            ["Hks"] = """{"enabled":false,"enableNotifications":true}"""
        });
        Assert.All(service.GetOperations(), item => Assert.False(item.IsEnabled));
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

    private sealed class TestProviderSource(IConfigurationProvider provider) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => provider;
    }
}
