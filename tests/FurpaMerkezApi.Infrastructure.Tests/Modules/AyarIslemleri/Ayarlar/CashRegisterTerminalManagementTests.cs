using FurpaMerkezApi.Application.Modules.AyarIslemleri.Ayarlar;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.Ayarlar;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa.Models;
using FurpaMerkezApi.Infrastructure.Persistence.FurpaB2B;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;
using FurpaCashRegisterDetailEntity = FurpaMerkezApi.Infrastructure.Persistence.Furpa.Models.CashRegisterDetailEntity;
using MikroCashRegisterDetailEntity = FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models.CashRegisterDetailEntity;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.AyarIslemleri.Ayarlar;

public sealed class CashRegisterTerminalManagementTests
{
    [Fact]
    public async Task RenameTerminalGroup_SharedCashNumber_CannotRenameOtherBranchGroup()
    {
        await using var contexts = CreateContexts();
        contexts.Furpa.CashRegistryDetails.AddRange(
            new CashRegistryDetailEntity { DetailId = 1, BranchNo = 101, CashRegisterNo = 1, CashFinanceNumber = "PAV-A" },
            new CashRegistryDetailEntity { DetailId = 2, BranchNo = 50, CashRegisterNo = 1, CashFinanceNumber = "PAV-B" });
        contexts.Furpa.CashRegisterDetails.AddRange(
            new FurpaCashRegisterDetailEntity { Id = 1, CashNo = 1, CashRegisterNo = "PAV-A", Bank = "TEB", TerminalId = "T1", MerchantNo = "M1" },
            new FurpaCashRegisterDetailEntity { Id = 2, CashNo = 1, CashRegisterNo = "PAV-B", Bank = "TEB", TerminalId = "T2", MerchantNo = "M2" });
        await contexts.Furpa.SaveChangesAsync();
        var service = CreateService(contexts);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateCashRegisterTerminalAsync(
            50, 1, 1, new CreateCashRegisterTerminalRequest("PAV-B", "TEB", "T1", "M1"), CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RenameCashRegisterTerminalGroupAsync(
            50, 1, "PAV-A", new RenameCashRegisterTerminalGroupRequest("PAV-NEW"), CancellationToken.None));
        Assert.Equal("PAV-A", (await contexts.Furpa.CashRegisterDetails.SingleAsync(row => row.Id == 1)).CashRegisterNo);

        await service.RenameCashRegisterTerminalGroupAsync(
            50, 1, "PAV-B", new RenameCashRegisterTerminalGroupRequest("PAV-NEW"), CancellationToken.None);
        Assert.Equal("PAV-A", (await contexts.Furpa.CashRegistryDetails.SingleAsync(row => row.BranchNo == 101)).CashFinanceNumber);
        Assert.Equal("PAV-NEW", (await contexts.Furpa.CashRegistryDetails.SingleAsync(row => row.BranchNo == 50)).CashFinanceNumber);
    }

    [Fact]
    public async Task CreateCashRegister_CanonicalizesEveryBankBeforeWriting()
    {
        await using var contexts = CreateContexts();
        contexts.Furpa.BranchDetails.Add(new BranchDetailEntity { BranchNo = 160 });
        await contexts.Furpa.SaveChangesAsync();
        var service = CreateService(contexts);

        var result = await service.CreateCashRegisterAsync(
            new CreateCashRegisterRequest(
                160,
                160,
                0,
                [
                    new CreateCashRegisterTerminalRequest("PAV-160", "teb", "T-1", "M-1"),
                    new CreateCashRegisterTerminalRequest("PAV-160", "yapi kredi", "T-2", "M-2")
                ]),
            CancellationToken.None);

        Assert.Equal(["TEB", "Yapi Kredi"], result.Terminals.Select(item => item.Bank).ToArray());
        Assert.Equal([4, 6], result.Terminals.Select(item => item.PaymentTypeNo).ToArray());
        Assert.Single(await contexts.Furpa.CashRegistryDetails.ToArrayAsync());
        Assert.Equal(2, await contexts.Furpa.CashRegisterDetails.CountAsync());
    }

    [Fact]
    public async Task CreateCashRegister_WithUnknownBank_DoesNotWritePartialCash()
    {
        await using var contexts = CreateContexts();
        contexts.Furpa.BranchDetails.Add(new BranchDetailEntity { BranchNo = 160 });
        await contexts.Furpa.SaveChangesAsync();
        var service = CreateService(contexts);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.CreateCashRegisterAsync(
                new CreateCashRegisterRequest(
                    160,
                    160,
                    0,
                    [new CreateCashRegisterTerminalRequest("PAV-160", "Tanimsiz Banka", "T-1", "M-1")]),
                CancellationToken.None));

        Assert.Empty(await contexts.Furpa.CashRegistryDetails.ToArrayAsync());
        Assert.Empty(await contexts.Furpa.CashRegisterDetails.ToArrayAsync());
    }

    [Fact]
    public async Task CreateTerminal_CanonicalizesBankNameFromPaymentCatalog()
    {
        await using var contexts = CreateContexts();
        await SeedCashRegisterAsync(contexts);
        var service = CreateService(contexts);

        var result = await service.CreateCashRegisterTerminalAsync(
            160,
            160,
            new CreateCashRegisterTerminalRequest("UB0016027768", "teb", "PS927768", "495396"),
            CancellationToken.None);

        Assert.Equal("TEB", result.Bank);
        Assert.Equal(4, result.PaymentTypeNo);
    }

    [Fact]
    public async Task CreateTerminal_RejectsBankOutsidePaymentCatalog()
    {
        await using var contexts = CreateContexts();
        await SeedCashRegisterAsync(contexts);
        var service = CreateService(contexts);

        var exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.CreateCashRegisterTerminalAsync(
                160,
                160,
                new CreateCashRegisterTerminalRequest("UB0016027768", "Tanimsiz Banka", "X-1", "M-1"),
                CancellationToken.None));

        Assert.Contains("PaymentTypes", exception.Message, StringComparison.Ordinal);
        Assert.Equal(1, await contexts.Furpa.CashRegisterDetails.CountAsync());
    }

    [Fact]
    public async Task CreateTerminal_AllowsAnotherBankRowForSameTerminalNumber()
    {
        await using var contexts = CreateContexts();
        await SeedCashRegisterAsync(contexts);
        var service = CreateService(contexts);

        var result = await service.CreateCashRegisterTerminalAsync(
            160,
            160,
            new CreateCashRegisterTerminalRequest("UB0016027768", "TEB", "PS927768", "495396"),
            CancellationToken.None);

        Assert.Equal("UB0016027768", result.TerminalNo);
        Assert.Equal(2, await contexts.Furpa.CashRegisterDetails.CountAsync());
    }

    [Fact]
    public async Task DeleteTerminal_KeepsGroupMappingUntilLastBankRowIsDeleted()
    {
        await using var contexts = CreateContexts();
        await SeedCashRegisterAsync(contexts);
        contexts.Furpa.CashRegisterDetails.Add(new FurpaCashRegisterDetailEntity
        {
            Id = 2,
            CashRegisterNo = "UB0016027768",
            Bank = "TEB",
            TerminalId = "PS927768",
            MerchantNo = "495396",
            CashNo = 160
        });
        await contexts.Furpa.SaveChangesAsync();
        var service = CreateService(contexts);

        await service.DeleteCashRegisterTerminalAsync(160, 160, 1, CancellationToken.None);

        Assert.Single(await contexts.Furpa.CashRegisterDetails.ToArrayAsync());

        await service.DeleteCashRegisterTerminalAsync(160, 160, 2, CancellationToken.None);

        Assert.Empty(await contexts.Furpa.CashRegisterDetails.ToArrayAsync());
    }

    [Fact]
    public async Task CreateUpdateAndDeleteTerminal_UsesFurpaSource()
    {
        await using var contexts = CreateContexts();
        await SeedCashRegistryAsync(contexts.Furpa);
        contexts.Furpa.CashRegisterDetails.Add(new FurpaMerkezApi.Infrastructure.Persistence.Furpa.Models.CashRegisterDetailEntity
        {
            Id = 10,
            CashRegisterNo = "UB0016027768",
            Bank = "Is Bankasi",
            TerminalId = "S0ML5F02",
            MerchantNo = "667125132",
            CashNo = 160
        });
        await contexts.Furpa.SaveChangesAsync();
        contexts.Furpa.ChangeTracker.Clear();
        var service = CreateService(contexts);

        var created = await service.CreateCashRegisterTerminalAsync(
            160,
            160,
            new CreateCashRegisterTerminalRequest("UB0016027768", "TEB", "PS927768", "495396"),
            CancellationToken.None);
        var updated = await service.UpdateCashRegisterTerminalAsync(
            160,
            160,
            created.Id,
            new CreateCashRegisterTerminalRequest("UB0016027768", "Yapi Kredi", "0037307B", "2684568492"),
            CancellationToken.None);

        Assert.Equal("Yapi Kredi", updated.Bank);
        Assert.Equal(6, updated.PaymentTypeNo);
        Assert.Empty(await contexts.MikroWrite.CashRegisterDetails.ToArrayAsync());
        Assert.Equal(2, await contexts.Furpa.CashRegisterDetails.CountAsync());

        await service.DeleteCashRegisterTerminalAsync(160, 160, created.Id, CancellationToken.None);

        Assert.Single(await contexts.Furpa.CashRegisterDetails.ToArrayAsync());
    }

    [Fact]
    public async Task DeleteCashRegister_RemovesFurpaTerminalRows()
    {
        await using var contexts = CreateContexts();
        await SeedCashRegistryAsync(contexts.Furpa);
        contexts.Furpa.CashRegisterDetails.Add(new FurpaMerkezApi.Infrastructure.Persistence.Furpa.Models.CashRegisterDetailEntity
        {
            Id = 10,
            CashRegisterNo = "UB0016027768",
            Bank = "Is Bankasi",
            TerminalId = "S0ML5F02",
            MerchantNo = "667125132",
            CashNo = 160
        });
        await contexts.Furpa.SaveChangesAsync();
        contexts.Furpa.ChangeTracker.Clear();
        var service = CreateService(contexts);

        await service.DeleteCashRegisterAsync(160, 160, CancellationToken.None);

        Assert.Empty(await contexts.Furpa.CashRegistryDetails.ToArrayAsync());
        Assert.Empty(await contexts.Furpa.CashRegisterDetails.ToArrayAsync());
    }

    [Fact]
    public async Task ListCashRegisterTerminals_FiltersByBranchAndPhysicalCashNo()
    {
        await using var contexts = CreateContexts();
        contexts.MikroWrite.CashRegisterDetails.AddRange(
            new MikroCashRegisterDetailEntity
            {
                Id = 1,
                CashRegisterNo = "PAV-SHARED",
                Bank = "Akbank",
                TerminalId = "129-103",
                CashNo = 103
            },
            new MikroCashRegisterDetailEntity
            {
                Id = 2,
                CashRegisterNo = "PAV-SHARED",
                Bank = "TEB",
                TerminalId = "129-104",
                CashNo = 104
            },
            new MikroCashRegisterDetailEntity
            {
                Id = 3,
                CashRegisterNo = "PAV-OTHER",
                Bank = "Is Bankasi",
                TerminalId = "130-103",
                CashNo = 103
            });
        contexts.MikroWrite.CashRegisterBranches.AddRange(
            new CashRegisterBranchEntity { Id = 1, BranchNo = 129, CashRegisterNo = "PAV-SHARED" },
            new CashRegisterBranchEntity { Id = 2, BranchNo = 130, CashRegisterNo = "PAV-SHARED" },
            new CashRegisterBranchEntity { Id = 3, BranchNo = 130, CashRegisterNo = "PAV-OTHER" });
        await contexts.MikroWrite.SaveChangesAsync();
        contexts.Furpa.CashRegistryDetails.Add(
            new CashRegistryDetailEntity { DetailId = 1, BranchNo = 129, CashRegisterNo = 103 });
        contexts.Furpa.CashRegisterDetails.Add(
            new FurpaCashRegisterDetailEntity
            {
                Id = 10,
                CashRegisterNo = "PAV-FURPA",
                Bank = "Halkbank",
                TerminalId = "FURPA-129-103",
                CashNo = 103
            });
        await contexts.Furpa.SaveChangesAsync();
        var service = CreateService(contexts);

        var result = await service.ListCashRegisterTerminalsAsync(129, 103, CancellationToken.None);

        var terminal = Assert.Single(result);
        Assert.Equal("PAV-FURPA", terminal.TerminalNo);
        Assert.Equal("Halkbank", terminal.Bank);
        Assert.Equal("FURPA-129-103", terminal.TerminalId);
        Assert.Equal(103, terminal.CashNo);
    }

    [Fact]
    public async Task ListBranchCashRegisters_UsesFurpaFinanceNumberInsteadOfStaleMikroValue()
    {
        await using var contexts = CreateContexts();
        contexts.Furpa.CashRegistryDetails.Add(
            new CashRegistryDetailEntity { DetailId = 1, BranchNo = 145, CashRegisterNo = 163 });
        contexts.Furpa.CashRegisterDetails.Add(
            new FurpaCashRegisterDetailEntity
            {
                Id = 7154,
                CashRegisterNo = "PAV210009468",
                Bank = "TEB",
                TerminalId = "PSB75693",
                CashNo = 163
            });
        contexts.MikroWrite.CashRegisterDetails.Add(
            new MikroCashRegisterDetailEntity
            {
                Id = 11,
                CashRegisterNo = "UB0016025844",
                Bank = "TEB",
                TerminalId = "PS853990",
                CashNo = 163
            });
        await contexts.Furpa.SaveChangesAsync();
        await contexts.MikroWrite.SaveChangesAsync();
        var service = CreateService(contexts);

        var result = await service.ListBranchCashRegistersAsync(145, CancellationToken.None);

        var cashRegister = Assert.Single(result);
        Assert.Equal(163, cashRegister.CashNo);
        Assert.Equal("PAV210009468", cashRegister.CashFinanceNumber);
    }

    [Fact]
    public async Task ListBranchCashRegisters_SurfacesMultipleFurpaFinanceNumbersWithoutBlockingBranchLoad()
    {
        await using var contexts = CreateContexts();
        contexts.Furpa.CashRegistryDetails.Add(
            new CashRegistryDetailEntity { DetailId = 1, BranchNo = 145, CashRegisterNo = 163 });
        contexts.Furpa.CashRegisterDetails.AddRange(
            new FurpaCashRegisterDetailEntity { Id = 1, CashRegisterNo = "PAV-A", Bank = "TEB", CashNo = 163 },
            new FurpaCashRegisterDetailEntity { Id = 2, CashRegisterNo = "PAV-B", Bank = "Is Bankasi", CashNo = 163 });
        await contexts.Furpa.SaveChangesAsync();
        var service = CreateService(contexts);

        var branchRegisters = await service.ListBranchCashRegistersAsync(145, CancellationToken.None);
        var cash163 = Assert.Single(branchRegisters);
        Assert.Equal("PAV-A, PAV-B", cash163.CashFinanceNumber);

        var issues = await service.ListCashRegisterDefinitionIssuesAsync(145, CancellationToken.None);
        Assert.Contains(issues, item => item.Code == "MULTIPLE_TERMINAL_GROUPS" && item.CashNo == 163);
    }

    [Fact]
    public async Task CreateTerminal_RejectsDifferentPavWhenCashAlreadyHasOne()
    {
        await using var contexts = CreateContexts();
        await SeedCashRegisterAsync(contexts);
        var service = CreateService(contexts);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateCashRegisterTerminalAsync(
                160,
                160,
                new CreateCashRegisterTerminalRequest("2689793442", "TEB", "PS927768", "495396"),
                CancellationToken.None));

        Assert.Contains("UB0016027768", exception.Message, StringComparison.Ordinal);
        Assert.Contains("2689793442", exception.Message, StringComparison.Ordinal);
        Assert.Equal(1, await contexts.Furpa.CashRegisterDetails.CountAsync());
    }

    [Fact]
    public async Task RenameTerminalGroup_RenamesMultiBankGroupAndSyncsFinanceNumber()
    {
        await using var contexts = CreateContexts();
        await SeedCashRegisterAsync(contexts);
        contexts.Furpa.CashRegisterDetails.Add(new FurpaCashRegisterDetailEntity
        {
            Id = 2,
            CashRegisterNo = "UB0016027768",
            Bank = "TEB",
            TerminalId = "PS927768",
            MerchantNo = "495396",
            CashNo = 160
        });
        await contexts.Furpa.SaveChangesAsync();
        contexts.Furpa.ChangeTracker.Clear();
        var service = CreateService(contexts);

        var renamed = await service.RenameCashRegisterTerminalGroupAsync(
            160,
            160,
            "UB0016027768",
            new RenameCashRegisterTerminalGroupRequest("PAV210010862"),
            CancellationToken.None);

        Assert.Equal(2, renamed.Count);
        Assert.All(renamed, item => Assert.Equal("PAV210010862", item.TerminalNo));
        var cashRegistry = await contexts.Furpa.CashRegistryDetails.AsNoTracking().SingleAsync();
        Assert.Equal("PAV210010862", cashRegistry.CashFinanceNumber);
    }

    [Fact]
    public async Task RenameTerminalGroup_MergesConflictingGroupIntoExistingPavAndClearsIssue()
    {
        await using var contexts = CreateContexts();
        await SeedCashRegisterAsync(contexts);
        contexts.Furpa.CashRegisterDetails.Add(new FurpaCashRegisterDetailEntity
        {
            Id = 2,
            CashRegisterNo = "2689793442",
            Bank = "TEB",
            TerminalId = "PS927768",
            MerchantNo = "495396",
            CashNo = 160
        });
        await contexts.Furpa.SaveChangesAsync();
        contexts.Furpa.ChangeTracker.Clear();
        var service = CreateService(contexts);

        var merged = await service.RenameCashRegisterTerminalGroupAsync(
            160,
            160,
            "2689793442",
            new RenameCashRegisterTerminalGroupRequest("UB0016027768"),
            CancellationToken.None);

        var mergedRow = Assert.Single(merged);
        Assert.Equal("UB0016027768", mergedRow.TerminalNo);

        var issues = await service.ListCashRegisterDefinitionIssuesAsync(160, CancellationToken.None);
        Assert.DoesNotContain(issues, item => item.Code == "MULTIPLE_TERMINAL_GROUPS");
    }

    [Fact]
    public async Task CreateTerminal_WhenPavBelongsToAnotherCash_ReportsItsLocation()
    {
        await using var contexts = CreateContexts();
        await SeedCashRegisterAsync(contexts);
        contexts.Furpa.CashRegistryDetails.Add(new CashRegistryDetailEntity
        {
            DetailId = 2,
            BranchNo = 160,
            CashRegisterNo = 161,
            CashRegisterType = 0
        });
        await contexts.Furpa.SaveChangesAsync();
        var service = CreateService(contexts);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateCashRegisterTerminalAsync(
                160,
                161,
                new CreateCashRegisterTerminalRequest("UB0016027768", "TEB", "PS927768", "495396"),
                CancellationToken.None));

        Assert.Contains("160 sube / 160 kasa", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Dogru Kasaya Tasi", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MoveTerminalGroup_MovesEveryBankRowToTargetCash()
    {
        await using var contexts = CreateContexts();
        await SeedCashRegisterAsync(contexts);
        contexts.Furpa.CashRegistryDetails.Add(new CashRegistryDetailEntity
        {
            DetailId = 2,
            BranchNo = 160,
            CashRegisterNo = 161,
            CashRegisterType = 0
        });
        contexts.Furpa.CashRegisterDetails.Add(new FurpaCashRegisterDetailEntity
        {
            Id = 2,
            CashRegisterNo = "UB0016027768",
            Bank = "TEB",
            TerminalId = "PS927768",
            MerchantNo = "495396",
            CashNo = 160
        });
        await contexts.Furpa.SaveChangesAsync();
        contexts.Furpa.ChangeTracker.Clear();
        var service = CreateService(contexts);

        var result = await service.MoveCashRegisterTerminalGroupAsync(
            160,
            160,
            "UB0016027768",
            new MoveCashRegisterTerminalGroupRequest(160, 161),
            CancellationToken.None);

        Assert.Equal(2, result.Count);
        Assert.All(result, item => Assert.Equal(161, item.CashNo));
        Assert.Equal(
            2,
            await contexts.Furpa.CashRegisterDetails.CountAsync(item => item.CashNo == 161));
    }

    [Fact]
    public async Task UpdateCashRegisterType_ChangesPhysicalCashWithoutTouchingTerminals()
    {
        await using var contexts = CreateContexts();
        await SeedCashRegisterAsync(contexts);
        var service = CreateService(contexts);

        var result = await service.UpdateCashRegisterTypeAsync(
            160,
            160,
            new UpdateCashRegisterTypeRequest(1),
            CancellationToken.None);

        Assert.Equal(1, result.CashType);
        Assert.Equal("Ek Kasa", result.CashTypeName);
        Assert.Single(await contexts.Furpa.CashRegisterDetails.ToArrayAsync());
    }

    [Fact]
    public async Task UpdateTerminal_DoesNotSplitMultiBankPavGroup()
    {
        await using var contexts = CreateContexts();
        await SeedCashRegisterAsync(contexts);
        contexts.Furpa.CashRegisterDetails.Add(new FurpaCashRegisterDetailEntity
        {
            Id = 2,
            CashRegisterNo = "UB0016027768",
            Bank = "TEB",
            TerminalId = "PS927768",
            MerchantNo = "495396",
            CashNo = 160
        });
        await contexts.Furpa.SaveChangesAsync();
        contexts.Furpa.ChangeTracker.Clear();
        var service = CreateService(contexts);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UpdateCashRegisterTerminalAsync(
                160,
                160,
                1,
                new CreateCashRegisterTerminalRequest(
                    "PAV210009999",
                    "Is Bankasi",
                    "S0ML5F02",
                    "667125132"),
                CancellationToken.None));

        Assert.Contains("tek satirdan degistirilemez", exception.Message, StringComparison.Ordinal);
        Assert.Equal(
            2,
            await contexts.Furpa.CashRegisterDetails.CountAsync(
                item => item.CashRegisterNo == "UB0016027768"));
    }

    [Fact]
    public async Task ListDefinitionIssues_ReportsMissingPavMultipleGroupsAndUnknownBank()
    {
        await using var contexts = CreateContexts();
        await SeedCashRegisterAsync(contexts);
        contexts.Furpa.CashRegistryDetails.Add(new CashRegistryDetailEntity
        {
            DetailId = 2,
            BranchNo = 160,
            CashRegisterNo = 161,
            CashRegisterType = 0
        });
        contexts.Furpa.CashRegisterDetails.AddRange(
            new FurpaCashRegisterDetailEntity
            {
                Id = 2,
                CashRegisterNo = "PAV-SECOND",
                Bank = "TEB",
                TerminalId = "T-2",
                MerchantNo = "M-2",
                CashNo = 160
            },
            new FurpaCashRegisterDetailEntity
            {
                Id = 3,
                CashRegisterNo = "UB0016027768",
                Bank = "Eski Banka",
                TerminalId = "T-3",
                MerchantNo = "M-3",
                CashNo = 160
            });
        await contexts.Furpa.SaveChangesAsync();
        var service = CreateService(contexts);

        var result = await service.ListCashRegisterDefinitionIssuesAsync(160, CancellationToken.None);

        Assert.Contains(result, item => item.Code == "MISSING_TERMINAL_GROUP" && item.CashNo == 161);
        Assert.Contains(result, item => item.Code == "MULTIPLE_TERMINAL_GROUPS" && item.CashNo == 160);
        Assert.Contains(result, item => item.Code == "UNKNOWN_BANK" && item.Bank == "Eski Banka");
    }

    [Fact]
    public async Task SharedLegacyCashNo_DoesNotBleedFinanceNumberToOtherBranchAndFlagsDefinitionIssue()
    {
        await using var contexts = CreateContexts();
        contexts.Furpa.CashRegistryDetails.AddRange(
            new CashRegistryDetailEntity { DetailId = 2431, BranchNo = 101, CashRegisterNo = 1, CashRegisterType = 1, CashFinanceNumber = "PAV210011190" },
            new CashRegistryDetailEntity { DetailId = 3499, BranchNo = 50, CashRegisterNo = 1, CashRegisterType = 0, CashFinanceNumber = "" });
        contexts.Furpa.CashRegisterDetails.Add(new FurpaCashRegisterDetailEntity
        {
            Id = 5746,
            CashRegisterNo = "PAV210011190",
            Bank = "TEB",
            TerminalId = "PSB03309",
            MerchantNo = "2553369",
            CashNo = 1,
            PaymentTypeNo = 4
        });
        await contexts.Furpa.SaveChangesAsync();
        var service = CreateService(contexts);

        var branch101 = Assert.Single(await service.ListBranchCashRegistersAsync(101, CancellationToken.None));
        var branch50 = Assert.Single(await service.ListBranchCashRegistersAsync(50, CancellationToken.None));
        var branch101Terminals = await service.ListCashRegisterTerminalsAsync(101, 1, CancellationToken.None);
        var branch50Terminals = await service.ListCashRegisterTerminalsAsync(50, 1, CancellationToken.None);
        var branch50Issues = await service.ListCashRegisterDefinitionIssuesAsync(50, CancellationToken.None);

        Assert.Equal("PAV210011190", branch101.CashFinanceNumber);
        Assert.Equal(string.Empty, branch50.CashFinanceNumber);
        Assert.Single(branch101Terminals);
        Assert.Empty(branch50Terminals);
        Assert.Contains(branch50Issues, item => item.Code == "SHARED_CASH_REGISTER_NO" && item.CashNo == 1);

        var allBranchIssues = await service.ListCashRegisterDefinitionIssuesAsync(null, CancellationToken.None);
        Assert.Contains(allBranchIssues, item => item.Code == "SHARED_CASH_REGISTER_NO" && item.BranchNo == 50 && item.CashNo == 1);
        Assert.Contains(allBranchIssues, item => item.Code == "SHARED_CASH_REGISTER_NO" && item.BranchNo == 101 && item.CashNo == 1);
    }

    [Fact]
    public async Task CreateCashRegister_RejectsCashNoAlreadyOwnedByAnotherBranch()
    {
        await using var contexts = CreateContexts();
        contexts.Furpa.BranchDetails.AddRange(
            new BranchDetailEntity { BranchNo = 101 },
            new BranchDetailEntity { BranchNo = 50 });
        contexts.Furpa.CashRegistryDetails.Add(
            new CashRegistryDetailEntity { DetailId = 2431, BranchNo = 101, CashRegisterNo = 1, CashRegisterType = 1 });
        await contexts.Furpa.SaveChangesAsync();
        var service = CreateService(contexts);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateCashRegisterAsync(
                new CreateCashRegisterRequest(
                    50,
                    1,
                    0,
                    [new CreateCashRegisterTerminalRequest("PAV-NEW", "TEB", "T-1", "M-1")]),
                CancellationToken.None));

        Assert.Contains("sube 101", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FindCashRegisterTerminalLocations_SupportsOptionalAndPartialPavOrIblLookup()
    {
        await using var contexts = CreateContexts();
        contexts.Furpa.CashRegistryDetails.AddRange(
            new CashRegistryDetailEntity { DetailId = 2431, BranchNo = 101, CashRegisterNo = 1, CashRegisterType = 1, CashFinanceNumber = "PAV210011190" },
            new CashRegistryDetailEntity { DetailId = 3499, BranchNo = 50, CashRegisterNo = 1, CashRegisterType = 0, CashFinanceNumber = "" },
            new CashRegistryDetailEntity { DetailId = 90, BranchNo = 102, CashRegisterNo = 6, CashRegisterType = 1, CashFinanceNumber = "IBL00112233" });
        contexts.Furpa.CashRegisterDetails.AddRange(
            new FurpaCashRegisterDetailEntity { Id = 1, CashRegisterNo = "PAV210011190", Bank = "TEB", TerminalId = "T1", MerchantNo = "M1", CashNo = 1 },
            new FurpaCashRegisterDetailEntity { Id = 2, CashRegisterNo = "IBL00112233", Bank = "Akbank", TerminalId = "T2", MerchantNo = "M2", CashNo = 6 });
        await contexts.Furpa.SaveChangesAsync();
        var service = CreateService(contexts);

        var allLocations = await service.FindCashRegisterTerminalLocationsAsync(null, null, CancellationToken.None);
        var pavLocations = await service.FindCashRegisterTerminalLocationsAsync("pav", null, CancellationToken.None);
        var iblLocations = await service.FindCashRegisterTerminalLocationsAsync("IBL", null, CancellationToken.None);

        Assert.Equal(2, allLocations.Count);
        var pav = Assert.Single(pavLocations);
        Assert.Equal(101, pav.BranchNo);
        Assert.Equal(1, pav.CashNo);
        Assert.Equal("PAV210011190", pav.TerminalNo);

        var ibl = Assert.Single(iblLocations);
        Assert.Equal(102, ibl.BranchNo);
        Assert.Equal(6, ibl.CashNo);
        Assert.Equal("IBL00112233", ibl.TerminalNo);
    }

    [Fact]
    public async Task CashNoMatchesPhysicalCashRegisterNo_NeverCollidesWithOtherBranchDetailId()
    {
        await using var contexts = CreateContexts();
        contexts.Furpa.CashRegistryDetails.AddRange(
            new CashRegistryDetailEntity { DetailId = 1356, BranchNo = 101, CashRegisterNo = 2, CashRegisterType = 1, CashFinanceNumber = "UB00106026138" },
            new CashRegistryDetailEntity { DetailId = 87, BranchNo = 101, CashRegisterNo = 3, CashRegisterType = 1, CashFinanceNumber = "UB0016026754" },
            new CashRegistryDetailEntity { DetailId = 1380, BranchNo = 119, CashRegisterNo = 87, CashRegisterType = 1, CashFinanceNumber = "SD0024109036" },
            new CashRegistryDetailEntity { DetailId = 2, BranchNo = 144, CashRegisterNo = 161, CashRegisterType = 1, CashFinanceNumber = "UB0016027537" });
        contexts.Furpa.CashRegisterDetails.AddRange(
            new FurpaCashRegisterDetailEntity { Id = 1, CashRegisterNo = "UB00106026138", Bank = "TEB", TerminalId = "T1", MerchantNo = "M1", CashNo = 2, PaymentTypeNo = 4 },
            new FurpaCashRegisterDetailEntity { Id = 2, CashRegisterNo = "UB0016026754", Bank = "TEB", TerminalId = "T2", MerchantNo = "M2", CashNo = 3, PaymentTypeNo = 4 },
            new FurpaCashRegisterDetailEntity { Id = 3, CashRegisterNo = "SD0024109036", Bank = "TEB", TerminalId = "T3", MerchantNo = "M3", CashNo = 87, PaymentTypeNo = 4 },
            new FurpaCashRegisterDetailEntity { Id = 4, CashRegisterNo = "UB0016027537", Bank = "TEB", TerminalId = "T4", MerchantNo = "M4", CashNo = 161, PaymentTypeNo = 4 });
        await contexts.Furpa.SaveChangesAsync();
        var service = CreateService(contexts);

        var branch101 = await service.ListBranchCashRegistersAsync(101, CancellationToken.None);
        Assert.Equal("UB00106026138", Assert.Single(branch101, item => item.CashNo == 2).CashFinanceNumber);
        Assert.Equal("UB0016026754", Assert.Single(branch101, item => item.CashNo == 3).CashFinanceNumber);

        var issues = await service.ListCashRegisterDefinitionIssuesAsync(null, CancellationToken.None);
        Assert.Empty(issues);

        var sdLocation = Assert.Single(await service.FindCashRegisterTerminalLocationsAsync("SD0024109036", null, CancellationToken.None));
        Assert.Equal(119, sdLocation.BranchNo);
        Assert.Equal(87, sdLocation.CashNo);

        var ubLocation = Assert.Single(await service.FindCashRegisterTerminalLocationsAsync("UB00106026138", null, CancellationToken.None));
        Assert.Equal(101, ubLocation.BranchNo);
        Assert.Equal(2, ubLocation.CashNo);
    }

    [Fact]
    public async Task TerminalMutations_KeepCashRegistryCashFinanceNumberInSync()
    {
        await using var contexts = CreateContexts();
        contexts.Furpa.BranchDetails.Add(new BranchDetailEntity { BranchNo = 50 });
        contexts.Furpa.CashRegistryDetails.Add(new CashRegistryDetailEntity
        {
            DetailId = 2,
            BranchNo = 50,
            CashRegisterNo = 501,
            CashRegisterType = 0,
            CashFinanceNumber = ""
        });
        await contexts.Furpa.SaveChangesAsync();
        var service = CreateService(contexts);

        // 1) Create cash register with terminal -> populates CashFinanceNumber
        var created = await service.CreateCashRegisterAsync(
            new CreateCashRegisterRequest(
                50,
                500,
                0,
                [new CreateCashRegisterTerminalRequest("PAV500001", "TEB", "T1", "M1")]),
            CancellationToken.None);
        var cash500 = await contexts.Furpa.CashRegistryDetails
            .AsNoTracking()
            .SingleAsync(item => item.BranchNo == 50 && item.CashRegisterNo == 500);
        Assert.Equal("PAV500001", cash500.CashFinanceNumber);

        // 2) Update terminal PAV -> updates CashFinanceNumber
        var terminalId = Assert.Single(created.Terminals).Id;
        await service.UpdateCashRegisterTerminalAsync(
            50,
            500,
            terminalId,
            new CreateCashRegisterTerminalRequest("PAV500002", "TEB", "T1", "M1"),
            CancellationToken.None);
        cash500 = await contexts.Furpa.CashRegistryDetails
            .AsNoTracking()
            .SingleAsync(item => item.BranchNo == 50 && item.CashRegisterNo == 500);
        Assert.Equal("PAV500002", cash500.CashFinanceNumber);

        // 3) Move terminal group to cash 501 -> clears 500 and sets 501
        await service.MoveCashRegisterTerminalGroupAsync(
            50,
            500,
            "PAV500002",
            new MoveCashRegisterTerminalGroupRequest(50, 501),
            CancellationToken.None);
        cash500 = await contexts.Furpa.CashRegistryDetails
            .AsNoTracking()
            .SingleAsync(item => item.BranchNo == 50 && item.CashRegisterNo == 500);
        var cash501 = await contexts.Furpa.CashRegistryDetails
            .AsNoTracking()
            .SingleAsync(item => item.BranchNo == 50 && item.CashRegisterNo == 501);
        Assert.Equal(string.Empty, cash500.CashFinanceNumber);
        Assert.Equal("PAV500002", cash501.CashFinanceNumber);

        // 4) Delete last terminal from 501 -> clears 501
        await service.DeleteCashRegisterTerminalAsync(50, 501, terminalId, CancellationToken.None);
        cash501 = await contexts.Furpa.CashRegistryDetails
            .AsNoTracking()
            .SingleAsync(item => item.BranchNo == 50 && item.CashRegisterNo == 501);
        Assert.Equal(string.Empty, cash501.CashFinanceNumber);

        // 5) Add terminal to empty cash 501 -> populates 501
        await service.CreateCashRegisterTerminalAsync(
            50,
            501,
            new CreateCashRegisterTerminalRequest("PAV501001", "Akbank", "T2", "M2"),
            CancellationToken.None);
        cash501 = await contexts.Furpa.CashRegistryDetails
            .AsNoTracking()
            .SingleAsync(item => item.BranchNo == 50 && item.CashRegisterNo == 501);
        Assert.Equal("PAV501001", cash501.CashFinanceNumber);
    }

    private static AyarlarService CreateService(TestContexts contexts) =>
        new(contexts.Furpa, contexts.FurpaB2B, contexts.Mikro);

    private static async Task SeedCashRegisterAsync(TestContexts contexts)
    {
        await SeedCashRegistryAsync(contexts.Furpa);
        contexts.Furpa.CashRegisterDetails.Add(new FurpaCashRegisterDetailEntity
        {
            Id = 1,
            CashRegisterNo = "UB0016027768",
            Bank = "Is Bankasi",
            TerminalId = "S0ML5F02",
            MerchantNo = "667125132",
            CashNo = 160
        });
        await contexts.Furpa.SaveChangesAsync();
        contexts.Furpa.ChangeTracker.Clear();
    }

    private static async Task SeedCashRegistryAsync(FurpaDbContext furpaDbContext)
    {
        furpaDbContext.CashRegistryDetails.Add(new CashRegistryDetailEntity
        {
            DetailId = 1,
            BranchNo = 160,
            CashRegisterNo = 160,
            CashRegisterType = 0
        });
        await furpaDbContext.SaveChangesAsync();
        furpaDbContext.ChangeTracker.Clear();
    }

    private static TestContexts CreateContexts()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var contexts = new TestContexts(
            new FurpaDbContext(new DbContextOptionsBuilder<FurpaDbContext>()
                .UseInMemoryDatabase($"terminal-furpa-{suffix}")
                .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
                .Options),
            new FurpaB2BDbContext(new DbContextOptionsBuilder<FurpaB2BDbContext>()
                .UseInMemoryDatabase($"terminal-b2b-{suffix}")
                .Options),
            new MikroDbContext(new DbContextOptionsBuilder<MikroDbContext>()
                .UseInMemoryDatabase($"terminal-mikro-read-{suffix}")
                .Options),
            new MikroWriteDbContext(new DbContextOptionsBuilder<MikroWriteDbContext>()
                .UseInMemoryDatabase($"terminal-mikro-{suffix}")
                .Options));

        contexts.Furpa.PaymentTypes.AddRange(
            new PaymentTypeDefinitionEntity { PaymentTypeNo = 1, PaymentName = "Akbank", PaymentGenus = 1, AccountCode = "0001" },
            new PaymentTypeDefinitionEntity { PaymentTypeNo = 4, PaymentName = "TEB", PaymentGenus = 1, AccountCode = "0007" },
            new PaymentTypeDefinitionEntity { PaymentTypeNo = 5, PaymentName = "Is Bankasi", PaymentGenus = 1, AccountCode = "0004" },
            new PaymentTypeDefinitionEntity { PaymentTypeNo = 6, PaymentName = "Yapi Kredi", PaymentGenus = 1, AccountCode = "0011" },
            new PaymentTypeDefinitionEntity { PaymentTypeNo = 7, PaymentName = "Halkbank", PaymentGenus = 1, AccountCode = "0012" });
        contexts.Furpa.SaveChanges();

        return contexts;
    }

    private sealed class TestContexts(
        FurpaDbContext furpa,
        FurpaB2BDbContext furpaB2B,
        MikroDbContext mikro,
        MikroWriteDbContext mikroWrite) : IAsyncDisposable
    {
        public FurpaDbContext Furpa { get; } = furpa;
        public FurpaB2BDbContext FurpaB2B { get; } = furpaB2B;
        public MikroDbContext Mikro { get; } = mikro;
        public MikroWriteDbContext MikroWrite { get; } = mikroWrite;

        public async ValueTask DisposeAsync()
        {
            await Furpa.DisposeAsync();
            await FurpaB2B.DisposeAsync();
            await Mikro.DisposeAsync();
            await MikroWrite.DisposeAsync();
        }
    }
}
