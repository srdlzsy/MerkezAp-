using FurpaMerkezApi.Application.Security;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Modules.StokIslemleri.SktRafKontrolu;

public sealed class SktRafKontroluPermissionTests
{
    [Fact]
    public void PermissionCatalog_ContainsExpiryShelfControlActions()
    {
        var actionCodes = PermissionCatalog.Definitions
            .Where(item => item.ModuleCode == "stok-islemleri" && item.MenuCode == "skt-raf-kontrolu")
            .Select(item => item.ActionCode)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Equal(
            new[] { "page", "list", "detail", "create", "update", "all-warehouses" }.Order(),
            actionCodes.Order());
    }
}
