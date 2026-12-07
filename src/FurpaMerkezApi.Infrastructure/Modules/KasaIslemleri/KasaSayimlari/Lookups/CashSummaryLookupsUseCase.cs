using FurpaMerkezApi.Application.Modules.AyarIslemleri.Ayarlar;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaSayimlari;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaSayimlari.Lookups;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;

namespace FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KasaSayimlari.Lookups;

public sealed class CashSummaryLookupsUseCase(
    MikroDbContext mikroDbContext,
    FurpaDbContext furpaDbContext)
    : ICashSummaryLookupsUseCase
{
    public async Task<IReadOnlyCollection<CashierItemDto>> GetCashierAndManagerAsync(
        CashierPairRequest request,
        CancellationToken cancellationToken)
    {
        ValidatePositive(request.CashierCode, nameof(request.CashierCode));
        ValidatePositive(request.ManagerCode, nameof(request.ManagerCode));

        var requestedCodes = new[] { request.CashierCode, request.ManagerCode };

        return await furpaDbContext.Cashiers
            .AsNoTracking()
            .Where(item => requestedCodes.Contains(item.CashierCode))
            .OrderBy(item => item.CashierCode)
            .Select(item => new CashierItemDto(
                item.CashierId,
                item.CreateUser,
                item.CreateDate,
                item.UpdateUser,
                item.UpdateDate,
                item.CashierCode,
                item.CashierName,
                item.CashierPassword,
                item.CashierAuthorization,
                item.CashierState))
            .ToArrayAsync(cancellationToken);
    }

    public async Task<IReadOnlyCollection<CashRegistryItemDto>> GetCashRegistriesAsync(
        CashRegistryRequest request,
        CancellationToken cancellationToken)
    {
        ValidatePositive(request.BranchNo, nameof(request.BranchNo));

        var cashRegisters = await furpaDbContext.CashRegistryDetails
            .AsNoTracking()
            .Where(item => item.BranchNo == request.BranchNo)
            .OrderBy(item => item.CashRegisterNo)
            .Select(item => new
            {
                item.DetailId,
                item.BranchNo,
                item.CashRegisterNo,
                item.CashRegisterType
            })
            .ToArrayAsync(cancellationToken);

        return cashRegisters
            .Select(item =>
            {
                var option = SettingsTypeCatalog.ResolveCashTypeOption(item.CashRegisterType);
                return new CashRegistryItemDto(
                    item.DetailId,
                    item.BranchNo,
                    item.CashRegisterNo,
                    item.CashRegisterType,
                    option.Name,
                    option.Description);
            })
            .ToArray();
    }

    public async Task<CashRegisterDetailDto?> GetCashRegisterDetailAsync(
        CashRegisterLookupRequest request,
        CancellationToken cancellationToken)
    {
        if (request.CashNo is <= 0 && string.IsNullOrWhiteSpace(request.CashRegisterNo))
        {
            throw new ArgumentException("Either cash no or cash register no must be provided.");
        }

        CashRegisterTerminalSource? detail;
        if (!string.IsNullOrWhiteSpace(request.CashRegisterNo))
        {
            var cashRegisterNo = request.CashRegisterNo.Trim();
            detail = await GetFurpaCashRegisterDetailByRegisterNoAsync(
                cashRegisterNo,
                request.BranchNo,
                cancellationToken);
        }
        else
        {
            var cashNo = request.CashNo!.Value;
            detail = await GetFurpaCashRegisterDetailByCashNoAsync(
                cashNo,
                request.BranchNo,
                cancellationToken);
        }

        return detail is null ? null : ToCashRegisterDetailDto(detail);
    }

    public async Task<IReadOnlyCollection<CashierSearchItemDto>> SearchCashiersAsync(
        CashierSearchRequest request,
        CancellationToken cancellationToken)
    {
        var filter = request.Filter?.Trim();

        if (string.IsNullOrWhiteSpace(filter))
        {
            throw new ArgumentException("Filter is required.", nameof(request.Filter));
        }

        return await furpaDbContext.Cashiers
            .AsNoTracking()
            .Where(item =>
                EF.Functions.Like(item.CashierName, $"%{filter}%") ||
                item.CashierCode.ToString().Contains(filter))
            .OrderBy(item => item.CashierName)
            .Select(item => new CashierSearchItemDto(
                item.CashierCode,
                item.CashierName,
                item.CashierPassword,
                item.CashierAuthorization,
                item.CashierState))
            .ToArrayAsync(cancellationToken);
    }

    public async Task<IReadOnlyCollection<BanknoteTypeItemDto>> ListBanknoteTypesAsync(
        CancellationToken cancellationToken) =>
        await mikroDbContext.BanknoteTypes
            .AsNoTracking()
            .OrderBy(item => item.Value)
            .Select(item => new BanknoteTypeItemDto(
                item.Value,
                0d,
                0d,
                item.BanknoteType))
            .ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyCollection<GiftCheckTypeItemDto>> ListGiftCheckTypesAsync(
        CancellationToken cancellationToken) =>
        await mikroDbContext.GiftCheckTypes
            .AsNoTracking()
            .OrderBy(item => item.Value)
            .Select(item => new GiftCheckTypeItemDto(
                item.Value,
                0d,
                0d,
                item.GiftCheckType))
            .ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyCollection<PaymentTypeItemDto>> ListBankPaymentTypesAsync(
        BankPaymentTypeRequest request,
        CancellationToken cancellationToken)
    {
        if (request.CashNo is <= 0)
        {
            throw new ArgumentException("Cash no must be greater than zero.", nameof(request.CashNo));
        }

        if (request.CashNo.HasValue && request.BranchNo is not > 0)
        {
            throw new ArgumentException("Branch no is required when cash no is provided.", nameof(request.BranchNo));
        }

        if (!request.CashNo.HasValue && string.IsNullOrWhiteSpace(request.CashRegisterNo))
        {
            throw new ArgumentException("Cash no or cash register no must be provided.");
        }

        var terminals = request.CashNo.HasValue
            ? await ListFurpaCashRegisterDetailsByCashNoAsync(
                request.CashNo.Value,
                request.BranchNo!.Value,
                request.CashRegisterNo,
                cancellationToken)
            : await ListFurpaCashRegisterDetailsByRegisterNoAsync(
                request.CashRegisterNo!.Trim(),
                request.BranchNo,
                cancellationToken);

        var terminalPaymentTypeNos = terminals
            .Where(item => item.PaymentTypeNo.HasValue &&
                           !CashSummaryCategoryMatcher.IsHalkbankPaymentType(item.PaymentTypeNo.Value))
            .Select(item => item.PaymentTypeNo!.Value)
            .Distinct()
            .ToArray();
        var legacyTerminalBanks = terminals
            .Where(item => !item.PaymentTypeNo.HasValue)
            .Select(item => item.Bank)
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (terminalPaymentTypeNos.Length == 0 && legacyTerminalBanks.Length == 0)
        {
            return [];
        }

        var paymentTypeRows = await furpaDbContext.PaymentTypes
            .AsNoTracking()
            .Where(item =>
                item.PaymentGenus == 1 &&
                item.PaymentTypeNo != CashSummaryCategoryMatcher.HalkbankPaymentTypeNo &&
                (terminalPaymentTypeNos.Contains(item.PaymentTypeNo) ||
                 (item.PaymentName != null && legacyTerminalBanks.Contains(item.PaymentName))))
            .Select(item => new
            {
                PaymentName = item.PaymentName ?? string.Empty,
                item.PaymentTypeNo,
                item.PaymentGenus,
                AccountCode = item.AccountCode ?? string.Empty
            })
            .ToArrayAsync(cancellationToken);

        var paymentTypesByName = paymentTypeRows.ToLookup(
            item => item.PaymentName.Trim(),
            StringComparer.OrdinalIgnoreCase);

        var paymentTypes = terminals
            .Where(item => (item.PaymentTypeNo.HasValue || !string.IsNullOrWhiteSpace(item.Bank)) &&
                           (!item.PaymentTypeNo.HasValue || !CashSummaryCategoryMatcher.IsHalkbankPaymentType(item.PaymentTypeNo.Value)))
            .SelectMany(
                cashRegister => cashRegister.PaymentTypeNo.HasValue
                    ? paymentTypeRows.Where(item => item.PaymentTypeNo == cashRegister.PaymentTypeNo.Value)
                    : paymentTypesByName[cashRegister.Bank.Trim()],
                (cashRegister, paymentType) => new
                {
                    paymentType.PaymentName,
                    paymentType.PaymentTypeNo,
                    paymentType.PaymentGenus,
                    paymentType.AccountCode,
                    cashRegister.TerminalId
                })
            .Where(item => !CashSummaryCategoryMatcher.IsHalkbankPaymentType(item.PaymentTypeNo))
            .OrderBy(item => item.PaymentName)
            .ThenBy(item => item.TerminalId)
            .ToArray();

        return paymentTypes
            .Select(item => new PaymentTypeItemDto(
                item.PaymentName,
                item.PaymentTypeNo,
                item.TerminalId,
                item.AccountCode,
                0,
                0d,
                item.PaymentGenus))
            .ToArray();
    }

    public async Task<IReadOnlyCollection<PaymentTypeItemDto>> ListFoodCheckPaymentTypesAsync(
        CancellationToken cancellationToken) =>
        await ListPaymentTypesByGenusAsync(2, cancellationToken);

    public async Task<IReadOnlyCollection<PaymentTypeItemDto>> ListOnlineSalesPaymentTypesAsync(
        CancellationToken cancellationToken)
    {
        var paymentTypes = await furpaDbContext.PaymentTypes
            .AsNoTracking()
            .Where(item =>
                item.PaymentGenus == 5 ||
                (item.PaymentName != null && item.PaymentName.ToLower().Contains("online")))
            .OrderBy(item => item.PaymentTypeNo)
            .Select(item => new
            {
                PaymentName = item.PaymentName ?? string.Empty,
                item.PaymentTypeNo,
                item.PaymentGenus,
                AccountCode = item.AccountCode ?? string.Empty
            })
            .ToArrayAsync(cancellationToken);

        return paymentTypes
            .Select(item => new PaymentTypeItemDto(
                item.PaymentName,
                item.PaymentTypeNo,
                string.Empty,
                item.AccountCode,
                0,
                0d,
                item.PaymentGenus))
            .ToArray();
    }

    public async Task<IReadOnlyCollection<PaymentTypeItemDto>> ListExpenseCompassPaymentTypesAsync(
        CancellationToken cancellationToken)
    {
        var paymentTypes = await ListPaymentTypesByPredicateAsync(
            CashSummaryCategoryMatcher.IsExpenseCompassPaymentType,
            cancellationToken);

        return paymentTypes.Count > 0
            ? paymentTypes
            :
            [
                new PaymentTypeItemDto(
                    "Gider Pusulası",
                    100,
                    string.Empty,
                    string.Empty,
                    0,
                    0d)
            ];
    }

    public async Task<IReadOnlyCollection<PaymentTypeItemDto>> ListStoreExpensePaymentTypesAsync(
        CancellationToken cancellationToken) =>
        await ListPaymentTypesByNumberRangeAsync(110, 113, cancellationToken);

    public async Task<IReadOnlyCollection<CashRegisterDetailDto>> ListOnlineCashRegistersAsync(
        CancellationToken cancellationToken)
    {
        var rows = await furpaDbContext.CashRegisterDetails
            .AsNoTracking()
            .Where(item => item.Bank != null && item.Bank.ToLower().Contains("online"))
            .OrderBy(item => item.CashRegisterNo)
            .Select(item => new CashRegisterTerminalSource(
                item.Id,
                item.CashRegisterNo ?? string.Empty,
                item.Bank ?? string.Empty,
                item.TerminalId ?? string.Empty,
                item.MerchantNo ?? string.Empty,
                item.CashNo,
                item.PaymentTypeNo))
            .ToArrayAsync(cancellationToken);

        return rows
            .Select(ToCashRegisterDetailDto)
            .ToArray();
    }

    private async Task<IReadOnlyCollection<PaymentTypeItemDto>> ListPaymentTypesByPredicateAsync(
        Func<string?, bool> predicate,
        CancellationToken cancellationToken)
    {
        var paymentTypes = await furpaDbContext.PaymentTypes
            .AsNoTracking()
            .OrderBy(item => item.PaymentName)
            .Select(item => new
            {
                PaymentName = item.PaymentName ?? string.Empty,
                item.PaymentTypeNo,
                item.PaymentGenus,
                AccountCode = item.AccountCode ?? string.Empty
            })
            .ToArrayAsync(cancellationToken);

        return paymentTypes
            .Where(item => predicate(item.PaymentName))
            .Select(item => new PaymentTypeItemDto(
                item.PaymentName,
                item.PaymentTypeNo,
                string.Empty,
                item.AccountCode ?? string.Empty,
                0,
                0d,
                item.PaymentGenus))
            .ToArray();
    }

    private async Task<IReadOnlyCollection<PaymentTypeItemDto>> ListPaymentTypesByGenusAsync(
        int paymentGenus,
        CancellationToken cancellationToken)
    {
        var paymentTypes = await furpaDbContext.PaymentTypes
            .AsNoTracking()
            .Where(item => item.PaymentGenus == paymentGenus && item.PaymentTypeNo != 51 && item.PaymentTypeNo != 53)
            .OrderBy(item => item.PaymentName)
            .Select(item => new
            {
                PaymentName = item.PaymentName ?? string.Empty,
                item.PaymentTypeNo,
                item.PaymentGenus,
                AccountCode = item.AccountCode ?? string.Empty
            })
            .ToArrayAsync(cancellationToken);

        return paymentTypes
            .Select(item => new PaymentTypeItemDto(
                item.PaymentName,
                item.PaymentTypeNo,
                string.Empty,
                item.AccountCode ?? string.Empty,
                0,
                0d,
                item.PaymentGenus))
            .ToArray();
    }

    private async Task<IReadOnlyCollection<PaymentTypeItemDto>> ListPaymentTypesByNumberRangeAsync(
        int start,
        int end,
        CancellationToken cancellationToken)
    {
        var paymentTypes = await furpaDbContext.PaymentTypes
            .AsNoTracking()
            .Where(item => item.PaymentTypeNo >= start && item.PaymentTypeNo <= end)
            .OrderBy(item => item.PaymentTypeNo)
            .Select(item => new
            {
                PaymentName = item.PaymentName ?? string.Empty,
                item.PaymentTypeNo,
                item.PaymentGenus,
                AccountCode = item.AccountCode ?? string.Empty
            })
            .ToArrayAsync(cancellationToken);

        return paymentTypes
            .Select(item => new PaymentTypeItemDto(
                item.PaymentName,
                item.PaymentTypeNo,
                string.Empty,
                item.AccountCode ?? string.Empty,
                0,
                0d,
                item.PaymentGenus))
            .ToArray();
    }

    private static void ValidatePositive(int value, string paramName)
    {
        if (value <= 0)
        {
            throw new ArgumentException("Value must be greater than zero.", paramName);
        }
    }

    private async Task<CashRegisterTerminalSource?> GetFurpaCashRegisterDetailByRegisterNoAsync(
        string cashRegisterNo,
        int? branchNo,
        CancellationToken cancellationToken)
    {
        if (!branchNo.HasValue)
        {
            return await furpaDbContext.CashRegisterDetails
                .AsNoTracking()
                .Where(item => item.CashRegisterNo == cashRegisterNo)
                .OrderBy(item => item.Id)
                .Select(item => new CashRegisterTerminalSource(
                    item.Id,
                    item.CashRegisterNo ?? string.Empty,
                    item.Bank ?? string.Empty,
                    item.TerminalId ?? string.Empty,
                    item.MerchantNo ?? string.Empty,
                    item.CashNo,
                    item.PaymentTypeNo))
                .FirstOrDefaultAsync(cancellationToken);
        }

        return (await ListOwnedFurpaCashRegisterDetailsAsync(
                branchNo.Value,
                cashNo: null,
                cashRegisterNo,
                cancellationToken))
            .FirstOrDefault();
    }

    private async Task<CashRegisterTerminalSource?> GetFurpaCashRegisterDetailByCashNoAsync(
        int cashNo,
        int? branchNo,
        CancellationToken cancellationToken)
    {
        var details = branchNo.HasValue
            ? await ListOwnedFurpaCashRegisterDetailsAsync(
                branchNo.Value,
                cashNo,
                cashRegisterNo: null,
                cancellationToken)
            : await furpaDbContext.CashRegisterDetails
                .AsNoTracking()
                .Where(item => item.CashNo == cashNo)
                .OrderBy(item => item.Id)
                .Select(item => new CashRegisterTerminalSource(
                    item.Id,
                    item.CashRegisterNo ?? string.Empty,
                    item.Bank ?? string.Empty,
                    item.TerminalId ?? string.Empty,
                    item.MerchantNo ?? string.Empty,
                    item.CashNo,
                    item.PaymentTypeNo))
                .ToArrayAsync(cancellationToken);

        var financeNumbers = details
            .Select(item => item.CashRegisterNo.Trim())
            .Where(item => item.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (financeNumbers.Length > 1)
        {
            var branchDescription = branchNo.HasValue
                ? $"sube {branchNo.Value}, "
                : string.Empty;
            throw new InvalidOperationException(
                $"{branchDescription}kasa {cashNo} icin birden fazla finans/PAV numarasi tanimli: {string.Join(", ", financeNumbers)}. Kasa-POS terminal eslesmelerini duzeltmeden icmal kaydi olusturulamaz.");
        }

        return details.FirstOrDefault();
    }

    private async Task<CashRegisterTerminalSource[]> ListFurpaCashRegisterDetailsByRegisterNoAsync(
        string cashRegisterNo,
        int? branchNo,
        CancellationToken cancellationToken) =>
        branchNo.HasValue
            ? await ListOwnedFurpaCashRegisterDetailsAsync(
                branchNo.Value,
                cashNo: null,
                cashRegisterNo,
                cancellationToken)
            : await furpaDbContext.CashRegisterDetails
                .AsNoTracking()
                .Where(item => item.CashRegisterNo == cashRegisterNo)
                .OrderBy(item => item.Id)
                .Select(item => new CashRegisterTerminalSource(
                    item.Id,
                    item.CashRegisterNo ?? string.Empty,
                    item.Bank ?? string.Empty,
                    item.TerminalId ?? string.Empty,
                    item.MerchantNo ?? string.Empty,
                    item.CashNo,
                    item.PaymentTypeNo))
                .ToArrayAsync(cancellationToken);

    private async Task<CashRegisterTerminalSource[]> ListFurpaCashRegisterDetailsByCashNoAsync(
        int cashNo,
        int branchNo,
        string? cashRegisterNo,
        CancellationToken cancellationToken) =>
        await ListOwnedFurpaCashRegisterDetailsAsync(
            branchNo,
            cashNo,
            cashRegisterNo,
            cancellationToken);

    private async Task<CashRegisterTerminalSource[]> ListOwnedFurpaCashRegisterDetailsAsync(
        int branchNo,
        int? cashNo,
        string? cashRegisterNo,
        CancellationToken cancellationToken)
    {
        var registries = await furpaDbContext.CashRegistryDetails
            .AsNoTracking()
            .Where(item => item.BranchNo == branchNo &&
                           (!cashNo.HasValue || item.CashRegisterNo == cashNo.Value))
            .Select(item => new
            {
                item.DetailId,
                CashNo = item.CashRegisterNo,
                FinanceNumber = item.CashFinanceNumber ?? string.Empty
            })
            .ToArrayAsync(cancellationToken);
        if (registries.Length == 0)
        {
            return [];
        }

        var storageKeys = registries
            .SelectMany(item => new[] { item.DetailId, item.CashNo })
            .Distinct()
            .ToArray();
        var normalizedRegisterNo = cashRegisterNo?.Trim();
        var rows = await furpaDbContext.CashRegisterDetails
            .AsNoTracking()
            .Where(item =>
                item.CashNo.HasValue &&
                storageKeys.Contains(item.CashNo.Value) &&
                (string.IsNullOrWhiteSpace(normalizedRegisterNo) ||
                 item.CashRegisterNo == normalizedRegisterNo))
            .OrderBy(item => item.Id)
            .Select(item => new CashRegisterTerminalSource(
                item.Id,
                item.CashRegisterNo ?? string.Empty,
                item.Bank ?? string.Empty,
                item.TerminalId ?? string.Empty,
                item.MerchantNo ?? string.Empty,
                item.CashNo,
                item.PaymentTypeNo))
            .ToArrayAsync(cancellationToken);

        var physicalCashNos = registries.Select(item => item.CashNo).Distinct().ToArray();
        var registryOwners = await furpaDbContext.CashRegistryDetails
            .AsNoTracking()
            .Where(item => physicalCashNos.Contains(item.CashRegisterNo))
            .Select(item => new { item.CashRegisterNo, item.BranchNo })
            .ToArrayAsync(cancellationToken);
        var sharedPhysicalCashNos = registryOwners
            .GroupBy(item => item.CashRegisterNo)
            .Where(group => group.Select(item => item.BranchNo).Distinct().Count() > 1)
            .Select(group => group.Key)
            .ToHashSet();

        return rows
            .Select(row => new
            {
                Row = row,
                ExactRegistry = registries.FirstOrDefault(registry => registry.DetailId == row.CashNo),
                LegacyRegistry = registries.FirstOrDefault(registry => registry.CashNo == row.CashNo)
            })
            .Where(item =>
                item.ExactRegistry is not null ||
                (item.LegacyRegistry is not null &&
                 (!sharedPhysicalCashNos.Contains(item.LegacyRegistry.CashNo) ||
                  string.Equals(
                      item.Row.CashRegisterNo.Trim(),
                      item.LegacyRegistry.FinanceNumber.Trim(),
                      StringComparison.OrdinalIgnoreCase))))
            .Select(item => item.Row with
            {
                CashNo = item.ExactRegistry?.CashNo ?? item.LegacyRegistry!.CashNo
            })
            .ToArray();
    }

    private static CashRegisterDetailDto ToCashRegisterDetailDto(CashRegisterTerminalSource item) =>
        new(
            item.Id,
            item.CashRegisterNo,
            item.Bank,
            item.TerminalId,
            item.MerchantNo,
            item.CashNo);

    private sealed record CashRegisterTerminalSource(
        int Id,
        string CashRegisterNo,
        string Bank,
        string TerminalId,
        string MerchantNo,
        int? CashNo,
        int? PaymentTypeNo);
}
