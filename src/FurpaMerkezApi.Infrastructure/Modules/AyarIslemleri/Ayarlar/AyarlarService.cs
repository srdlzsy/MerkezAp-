using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using FurpaMerkezApi.Application.Modules.AyarIslemleri.Ayarlar;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa.Models;
using FurpaMerkezApi.Infrastructure.Persistence.FurpaB2B;
using FurpaMerkezApi.Infrastructure.Persistence.FurpaB2B.Models;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;
using FurpaCashRegisterDetailEntity = FurpaMerkezApi.Infrastructure.Persistence.Furpa.Models.CashRegisterDetailEntity;

namespace FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.Ayarlar;

public sealed class AyarlarService(
    FurpaDbContext furpaDbContext,
    FurpaB2BDbContext furpaB2BDbContext,
    MikroDbContext mikroDbContext)
    : IAyarlarService
{
    private const int DevicePingTimeoutMilliseconds = 1000;
    private static readonly CultureInfo TurkishCulture = CultureInfo.GetCultureInfo("tr-TR");

    public async Task<BranchSettingsLookupsDto> GetBranchSettingsLookupsAsync(
        CancellationToken cancellationToken) =>
        new(
            await ListScalesTypeOptionsAsync(cancellationToken),
            await ListCashTypeOptionsAsync(cancellationToken));

    public async Task<CashRegisterSettingsLookupsDto> GetCashRegisterSettingsLookupsAsync(
        CancellationToken cancellationToken) =>
        new(
            await ListCashTypeOptionsAsync(cancellationToken),
            await ListTerminalBankOptionsAsync(cancellationToken));

    public async Task<IReadOnlyCollection<DeviceTypeDto>> ListDeviceTypesAsync(
        CancellationToken cancellationToken) =>
        await furpaDbContext.DeviceTypes
            .AsNoTracking()
            .OrderBy(item => item.DeviceName)
            .Select(item => new DeviceTypeDto(
                item.Id,
                item.DeviceName))
            .ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyCollection<DeviceDto>> ListDevicesAsync(
        int? branchNo,
        CancellationToken cancellationToken)
    {
        if (branchNo is <= 0)
        {
            throw new ArgumentException("Branch no must be greater than zero.", nameof(branchNo));
        }

        var devices = furpaDbContext.DeviceDetails
            .AsNoTracking()
            .AsQueryable();

        if (branchNo is { } requestedBranchNo)
        {
            devices = devices.Where(item => item.BranchNo == requestedBranchNo);
        }

        return await devices
            .Join(
                furpaDbContext.DeviceTypes.AsNoTracking(),
                device => device.DeviceTypeId,
                deviceType => deviceType.Id,
                (device, deviceType) => new
                {
                    device.Id,
                    device.BranchNo,
                    device.DeviceTypeId,
                    DeviceTypeName = deviceType.DeviceName,
                    device.IpAddress,
                    device.Description
                })
            .OrderBy(item => item.BranchNo)
            .ThenBy(item => item.DeviceTypeName)
            .ThenBy(item => item.IpAddress)
            .Select(item => new DeviceDto(
                item.Id,
                item.BranchNo,
                item.DeviceTypeId,
                item.DeviceTypeName,
                item.IpAddress,
                item.Description))
            .ToArrayAsync(cancellationToken);
    }

    public async Task<DeviceDto> CreateDeviceAsync(
        CreateDeviceRequest request,
        CancellationToken cancellationToken)
    {
        ValidatePositive(request.BranchNo, nameof(request.BranchNo));
        ValidatePositive(request.DeviceTypeId, nameof(request.DeviceTypeId));
        var ipAddress = NormalizeIpAddress(request.IpAddress);
        var description = NormalizeText(request.Description, 255, nameof(request.Description));

        var deviceType = await furpaDbContext.DeviceTypes
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == request.DeviceTypeId, cancellationToken)
            ?? throw new KeyNotFoundException("Device type was not found.");

        var exists = await furpaDbContext.DeviceDetails
            .AnyAsync(
                item =>
                    item.BranchNo == request.BranchNo &&
                    item.DeviceTypeId == request.DeviceTypeId &&
                    item.IpAddress == ipAddress,
                cancellationToken);

        if (exists)
        {
            throw new InvalidOperationException("Device already exists for the same branch, type and IP address.");
        }

        var entity = new DeviceDetailEntity
        {
            BranchNo = request.BranchNo,
            DeviceTypeId = request.DeviceTypeId,
            IpAddress = ipAddress,
            Description = description
        };

        await furpaDbContext.DeviceDetails.AddAsync(entity, cancellationToken);
        await furpaDbContext.SaveChangesAsync(cancellationToken);

        return new DeviceDto(
            entity.Id,
            entity.BranchNo,
            entity.DeviceTypeId,
            deviceType.DeviceName,
            entity.IpAddress,
            entity.Description);
    }

    public async Task DeleteDeviceAsync(int id, CancellationToken cancellationToken)
    {
        ValidatePositive(id, nameof(id));

        var entity = await furpaDbContext.DeviceDetails
            .FirstOrDefaultAsync(item => item.Id == id, cancellationToken)
            ?? throw new KeyNotFoundException("Device was not found.");

        furpaDbContext.DeviceDetails.Remove(entity);
        await furpaDbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyCollection<DeviceStatusDto>> CheckDeviceStatusAsync(
        int branchNo,
        CancellationToken cancellationToken)
    {
        ValidatePositive(branchNo, nameof(branchNo));

        var devices = await furpaDbContext.DeviceDetails
            .AsNoTracking()
            .Where(item => item.BranchNo == branchNo)
            .Join(
                furpaDbContext.DeviceTypes.AsNoTracking(),
                device => device.DeviceTypeId,
                deviceType => deviceType.Id,
                (device, deviceType) => new
                {
                    device.BranchNo,
                    device.DeviceTypeId,
                    DeviceTypeName = deviceType.DeviceName,
                    device.IpAddress,
                    device.Description
                })
            .OrderBy(item => item.DeviceTypeName)
            .ThenBy(item => item.IpAddress)
            .Select(item => new DeviceStatusSource(
                item.BranchNo,
                item.DeviceTypeId,
                item.DeviceTypeName,
                item.IpAddress,
                item.Description))
            .ToArrayAsync(cancellationToken);

        var result = new List<DeviceStatusDto>(devices.Length);
        foreach (var device in devices)
        {
            cancellationToken.ThrowIfCancellationRequested();
            result.Add(await CheckSingleDeviceStatusAsync(device));
        }

        return result;
    }

    public async Task<IReadOnlyCollection<BranchDetailDto>> ListBranchesAsync(
        CancellationToken cancellationToken)
    {
        var branches = await furpaDbContext.BranchDetails
            .AsNoTracking()
            .OrderBy(item => item.BranchNo)
            .ToArrayAsync(cancellationToken);

        return branches
            .Select(ToBranchDto)
            .ToArray();
    }

    public async Task<BranchDetailDto> GetBranchAsync(
        int branchNo,
        CancellationToken cancellationToken)
    {
        ValidatePositive(branchNo, nameof(branchNo));

        var branch = await furpaDbContext.BranchDetails
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.BranchNo == branchNo, cancellationToken)
            ?? throw new KeyNotFoundException("Branch settings were not found.");

        return ToBranchDto(branch);
    }

    public async Task<BranchDetailDto> CreateBranchAsync(
        CreateBranchSettingsRequest request,
        CancellationToken cancellationToken)
    {
        ValidateBranchRequest(request);
        ValidateCashRegistryRequests(request.CashRegisters);

        var exists = await furpaDbContext.BranchDetails
            .AnyAsync(item => item.BranchNo == request.BranchNo, cancellationToken);

        if (exists)
        {
            throw new InvalidOperationException("Branch settings already exist.");
        }

        if (request.CashRegisters.Count > 0)
        {
            var requestedCashNos = request.CashRegisters
                .Select(item => item.CashNo)
                .Distinct()
                .ToArray();
            var sharedCashConflict = await furpaDbContext.CashRegistryDetails
                .AsNoTracking()
                .Where(item =>
                    requestedCashNos.Contains(item.CashRegisterNo) &&
                    item.BranchNo != request.BranchNo)
                .OrderBy(item => item.CashRegisterNo)
                .Select(item => new { item.CashRegisterNo, item.BranchNo })
                .FirstOrDefaultAsync(cancellationToken);

            if (sharedCashConflict is not null)
            {
                throw new InvalidOperationException(
                    $"Kasa {sharedCashConflict.CashRegisterNo} numarasi zaten sube {sharedCashConflict.BranchNo} altinda tanimli. Her fiziksel kasa numarasi sistemde tekil olmalidir.");
            }
        }

        return await ExecuteFurpaTransactionAsync(
            IsolationLevel.Serializable,
            async () =>
            {
                var entity = new BranchDetailEntity
                {
                    BranchNo = request.BranchNo,
                    BranchIpAddress = NormalizeText(request.BranchIpAddress, 100, nameof(request.BranchIpAddress)),
                    BranchScalesFolderPath = NormalizeText(request.BranchScalesFolderPath, 255, nameof(request.BranchScalesFolderPath)),
                    ScalesType = request.ScalesType,
                    PoskonFolderPath = NormalizeText(request.PoskonFolderPath, 255, nameof(request.PoskonFolderPath)),
                    PosGenelFolderPath = NormalizeText(request.PosGenelFolderPath, 255, nameof(request.PosGenelFolderPath))
                };

                await furpaDbContext.BranchDetails.AddAsync(entity, cancellationToken);

                if (request.CashRegisters.Count > 0)
                {
                    await furpaDbContext.CashRegistryDetails.AddRangeAsync(
                        request.CashRegisters.Select(item => new CashRegistryDetailEntity
                        {
                            BranchNo = request.BranchNo,
                            CashRegisterNo = item.CashNo,
                            CashRegisterType = item.CashType
                        }),
                        cancellationToken);
                }

                await furpaDbContext.SaveChangesAsync(cancellationToken);
                return ToBranchDto(entity);
            },
            cancellationToken);
    }

    public async Task<BranchDetailDto> UpdateBranchAsync(
        int branchNo,
        UpdateBranchSettingsRequest request,
        CancellationToken cancellationToken)
    {
        ValidatePositive(branchNo, nameof(branchNo));
        ValidateScalesType(request.ScalesType, nameof(request.ScalesType));

        var entity = await furpaDbContext.BranchDetails
            .FirstOrDefaultAsync(item => item.BranchNo == branchNo, cancellationToken)
            ?? throw new KeyNotFoundException("Branch settings were not found.");

        entity.BranchIpAddress = NormalizeText(request.BranchIpAddress, 100, nameof(request.BranchIpAddress));
        entity.BranchScalesFolderPath = NormalizeText(request.BranchScalesFolderPath, 255, nameof(request.BranchScalesFolderPath));
        entity.ScalesType = request.ScalesType;
        entity.PoskonFolderPath = NormalizeText(request.PoskonFolderPath, 255, nameof(request.PoskonFolderPath));
        entity.PosGenelFolderPath = NormalizeText(request.PosGenelFolderPath, 255, nameof(request.PosGenelFolderPath));

        await furpaDbContext.SaveChangesAsync(cancellationToken);
        return ToBranchDto(entity);
    }

    public async Task<IReadOnlyCollection<CashRegistryDto>> ListBranchCashRegistersAsync(
        int branchNo,
        CancellationToken cancellationToken)
    {
        ValidatePositive(branchNo, nameof(branchNo));

        var cashRegisters = await furpaDbContext.CashRegistryDetails
            .AsNoTracking()
            .Where(item => item.BranchNo == branchNo)
            .OrderBy(item => item.CashRegisterNo)
            .ToArrayAsync(cancellationToken);

        var cashFinanceNumbers = await ResolveCashFinanceNumbersAsync(
            branchNo,
            cashRegisters.Select(item => item.CashRegisterNo).ToArray(),
            cancellationToken);

        return cashRegisters
            .Select(item => ToCashRegistryDto(
                item,
                cashFinanceNumbers.GetValueOrDefault(item.CashRegisterNo) ?? string.Empty))
            .ToArray();
    }

    public async Task<CashRegisterResponse> CreateCashRegisterAsync(
        CreateCashRegisterRequest request,
        CancellationToken cancellationToken)
    {
        ValidateCreateCashRegisterRequest(request);
        var terminalRequests = await CanonicalizeTerminalBanksAsync(
            NormalizeTerminalRequests(request.Terminals),
            cancellationToken);

        var distinctTerminalNos = terminalRequests
            .Select(item => item.TerminalNo)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (distinctTerminalNos.Length > 1)
        {
            throw new InvalidOperationException(
                $"Kasa {request.CashNo} icin ayni anda birden fazla POS/PAV numarasi tanimlanamaz ({string.Join(", ", distinctTerminalNos)}). Tum banka satirlari ayni POS/PAV numarasina bagli olmalidir.");
        }

        return await ExecuteFurpaTransactionAsync(
            IsolationLevel.Serializable,
            async () =>
            {
                var branchExists = await furpaDbContext.BranchDetails
                    .AsNoTracking()
                    .AnyAsync(item => item.BranchNo == request.BranchNo, cancellationToken);
                if (!branchExists)
                {
                    throw new KeyNotFoundException("Branch settings were not found.");
                }

                var existingCashRegistry = await furpaDbContext.CashRegistryDetails
                    .AsNoTracking()
                    .Where(item => item.CashRegisterNo == request.CashNo)
                    .OrderByDescending(item => item.BranchNo == request.BranchNo)
                    .Select(item => new { item.BranchNo, item.CashRegisterNo })
                    .FirstOrDefaultAsync(cancellationToken);
                if (existingCashRegistry is not null)
                {
                    if (existingCashRegistry.BranchNo == request.BranchNo)
                    {
                        throw new InvalidOperationException("Cash register already exists for this branch.");
                    }

                    throw new InvalidOperationException(
                        $"Kasa {request.CashNo} numarasi zaten sube {existingCashRegistry.BranchNo} altinda tanimli. Her fiziksel kasa numarasi sistemde tekil olmalidir.");
                }

                foreach (var terminal in terminalRequests)
                {
                    await ValidateTerminalScopeAsync(
                        request.BranchNo,
                        request.CashNo,
                        terminal,
                        excludedTerminalId: null,
                        cancellationToken);
                }

                var cashRegistry = new CashRegistryDetailEntity
                {
                    BranchNo = request.BranchNo,
                    CashRegisterNo = request.CashNo,
                    CashRegisterType = request.CashType,
                    CashFinanceNumber = ResolvePrimaryFinanceNumber(
                        terminalRequests.Select(item => item.TerminalNo))
                };

                await furpaDbContext.CashRegistryDetails.AddAsync(cashRegistry, cancellationToken);

                var terminalEntities = terminalRequests
                    .Select(item => new FurpaCashRegisterDetailEntity
                    {
                        CashRegisterNo = item.TerminalNo,
                        Bank = item.Bank,
                        TerminalId = item.TerminalId,
                        MerchantNo = item.MerchantNo,
                        CashNo = request.CashNo,
                        PaymentTypeNo = item.PaymentTypeNo
                    })
                    .ToArray();

                await furpaDbContext.CashRegisterDetails.AddRangeAsync(terminalEntities, cancellationToken);

                await furpaDbContext.SaveChangesAsync(cancellationToken);

                return new CashRegisterResponse(
                    request.BranchNo,
                    request.CashNo,
                    request.CashType,
                    ResolveCashTypeName(request.CashType),
                    ResolveCashTypeDescription(request.CashType),
                    terminalEntities
                        .OrderBy(item => item.CashRegisterNo)
                        .Select(ToTerminalDto)
                        .ToArray());
            },
            cancellationToken);
    }

    public async Task<IReadOnlyCollection<CashRegisterTerminalDto>> ListCashRegisterTerminalsAsync(
        int branchNo,
        int cashNo,
        CancellationToken cancellationToken)
    {
        ValidatePositive(branchNo, nameof(branchNo));
        ValidatePositive(cashNo, nameof(cashNo));

        var selectedRows = await furpaDbContext.CashRegisterDetails
            .AsNoTracking()
            .Where(item =>
                item.CashNo == cashNo &&
                furpaDbContext.CashRegistryDetails.Any(mapping =>
                    mapping.BranchNo == branchNo && mapping.CashRegisterNo == item.CashNo))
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

        selectedRows = await FilterTerminalRowsForBranchAsync(
            branchNo,
            [cashNo],
            selectedRows,
            cancellationToken);

        return selectedRows
            .OrderBy(item => item.CashRegisterNo)
            .ThenBy(item => item.Bank)
            .ThenBy(item => item.TerminalId)
            .Select(ToTerminalDto)
            .ToArray();
    }

    public async Task<CashRegistryDto> UpdateCashRegisterTypeAsync(
        int branchNo,
        int cashNo,
        UpdateCashRegisterTypeRequest request,
        CancellationToken cancellationToken)
    {
        ValidatePositive(branchNo, nameof(branchNo));
        ValidatePositive(cashNo, nameof(cashNo));
        _ = SettingsTypeCatalog.ResolveCashTypeOption(request.CashType);

        var cashRegistry = await furpaDbContext.CashRegistryDetails
            .FirstOrDefaultAsync(
                item => item.BranchNo == branchNo && item.CashRegisterNo == cashNo,
                cancellationToken)
            ?? throw new KeyNotFoundException("Cash register was not found for this branch.");

        cashRegistry.CashRegisterType = request.CashType;
        await furpaDbContext.SaveChangesAsync(cancellationToken);

        var financeNumbers = await ResolveCashFinanceNumbersAsync(
            branchNo,
            [cashNo],
            cancellationToken);
        return ToCashRegistryDto(
            cashRegistry,
            financeNumbers.GetValueOrDefault(cashNo) ?? string.Empty);
    }

    public async Task<CashRegisterTerminalDto> CreateCashRegisterTerminalAsync(
        int branchNo,
        int cashNo,
        CreateCashRegisterTerminalRequest request,
        CancellationToken cancellationToken)
    {
        var terminal = await CanonicalizeTerminalBankAsync(
            NormalizeTerminalRequest(request),
            cancellationToken);

        return await ExecuteFurpaTransactionAsync(
            IsolationLevel.Serializable,
            async () =>
            {
                await EnsureCashRegisterExistsAsync(branchNo, cashNo, cancellationToken);
                await ValidateTerminalScopeAsync(
                    branchNo,
                    cashNo,
                    terminal,
                    excludedTerminalId: null,
                    cancellationToken);

                var entity = new FurpaCashRegisterDetailEntity
                {
                    CashRegisterNo = terminal.TerminalNo,
                    Bank = terminal.Bank,
                    TerminalId = terminal.TerminalId,
                    MerchantNo = terminal.MerchantNo,
                    CashNo = cashNo,
                    PaymentTypeNo = terminal.PaymentTypeNo
                };

                await furpaDbContext.CashRegisterDetails.AddAsync(entity, cancellationToken);
                await furpaDbContext.SaveChangesAsync(cancellationToken);
                await SyncCashRegistryFinanceNumberAsync(branchNo, cashNo, cancellationToken);
                return ToTerminalDto(entity);
            },
            cancellationToken);
    }

    public async Task<CashRegisterTerminalDto> UpdateCashRegisterTerminalAsync(
        int branchNo,
        int cashNo,
        int terminalId,
        CreateCashRegisterTerminalRequest request,
        CancellationToken cancellationToken)
    {
        ValidatePositive(terminalId, nameof(terminalId));
        var terminal = await CanonicalizeTerminalBankAsync(
            NormalizeTerminalRequest(request),
            cancellationToken);

        return await ExecuteFurpaTransactionAsync(
            IsolationLevel.Serializable,
            async () =>
            {
                await EnsureCashRegisterExistsAsync(branchNo, cashNo, cancellationToken);
                var entity = await furpaDbContext.CashRegisterDetails
                    .FirstOrDefaultAsync(
                        item => item.Id == terminalId && item.CashNo == cashNo,
                        cancellationToken)
                    ?? throw new KeyNotFoundException("Terminal detail was not found.");
                var previousTerminalNo = entity.CashRegisterNo ?? string.Empty;

                if (!string.Equals(previousTerminalNo, terminal.TerminalNo, StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrWhiteSpace(previousTerminalNo))
                    {
                        await EnsureTerminalGroupOwnershipAsync(branchNo, cashNo, previousTerminalNo, cancellationToken);
                    }

                    var previousGroupRowCount = await furpaDbContext.CashRegisterDetails
                        .AsNoTracking()
                        .CountAsync(
                            item => item.CashNo == cashNo && item.CashRegisterNo == previousTerminalNo,
                            cancellationToken);
                    if (previousGroupRowCount > 1)
                    {
                        throw new InvalidOperationException(
                            $"{previousTerminalNo} birden fazla banka satiri olan POS/PAV grubudur. Grup numarasi tek satirdan degistirilemez; PAV numarasini toplu duzeltmek icin 'PAV No Duzelt', kasa degisikligi icin 'Dogru Kasaya Tasi' islemini kullanin.");
                    }
                }

                await ValidateTerminalScopeAsync(
                    branchNo,
                    cashNo,
                    terminal,
                    terminalId,
                    cancellationToken,
                    previousTerminalNo);

                ApplyTerminalValues(entity, terminal);
                await furpaDbContext.SaveChangesAsync(cancellationToken);
                await SyncCashRegistryFinanceNumberAsync(branchNo, cashNo, cancellationToken);
                return ToTerminalDto(entity);
            },
            cancellationToken);
    }

    public async Task<IReadOnlyCollection<CashRegisterTerminalLocationDto>> FindCashRegisterTerminalLocationsAsync(
        string? terminalNo,
        int? branchNo,
        CancellationToken cancellationToken)
    {
        var normalizedSearch = string.IsNullOrWhiteSpace(terminalNo)
            ? null
            : NormalizeText(terminalNo, 40, nameof(terminalNo));
        if (branchNo.HasValue)
        {
            ValidatePositive(branchNo.Value, nameof(branchNo));
        }

        return await ResolveTerminalLocationsAsync(
            normalizedSearch,
            branchNo,
            exactMatch: false,
            cancellationToken);
    }

    public async Task<IReadOnlyCollection<CashRegisterDefinitionIssueDto>> ListCashRegisterDefinitionIssuesAsync(
        int? branchNo,
        CancellationToken cancellationToken)
    {
        if (branchNo.HasValue)
        {
            ValidatePositive(branchNo.Value, nameof(branchNo));
        }

        var allRegistryEntries = await furpaDbContext.CashRegistryDetails
            .AsNoTracking()
            .Select(item => new
            {
                item.BranchNo,
                CashNo = item.CashRegisterNo,
                FinanceNumber = (item.CashFinanceNumber ?? string.Empty).Trim()
            })
            .ToArrayAsync(cancellationToken);

        var scopedEntries = (branchNo.HasValue
                ? allRegistryEntries.Where(item => item.BranchNo == branchNo.Value)
                : allRegistryEntries)
            .GroupBy(item => new { item.BranchNo, item.CashNo })
            .Select(group => group.First())
            .OrderBy(item => item.BranchNo)
            .ThenBy(item => item.CashNo)
            .ToArray();

        if (scopedEntries.Length == 0)
        {
            return [];
        }

        var scopedCashNos = scopedEntries
            .Select(item => item.CashNo)
            .Distinct()
            .ToArray();

        var allTerminalRows = await furpaDbContext.CashRegisterDetails
            .AsNoTracking()
            .Where(item => item.CashNo.HasValue && scopedCashNos.Contains(item.CashNo.Value))
            .OrderBy(item => item.CashNo)
            .ThenBy(item => item.Id)
            .Select(item => new CashRegisterTerminalSource(
                item.Id,
                item.CashRegisterNo ?? string.Empty,
                item.Bank ?? string.Empty,
                item.TerminalId ?? string.Empty,
                item.MerchantNo ?? string.Empty,
                item.CashNo,
                item.PaymentTypeNo))
            .ToArrayAsync(cancellationToken);

        var entriesByCashNo = allRegistryEntries
            .GroupBy(item => item.CashNo)
            .ToDictionary(group => group.Key, group => group.ToArray());

        var bankCatalog = await ListTerminalBankCatalogAsync(cancellationToken);
        var catalogKeys = bankCatalog
            .Select(item => NormalizeCatalogKey(item.PaymentName))
            .ToHashSet(StringComparer.Ordinal);
        var issues = new List<CashRegisterDefinitionIssueDto>();
        var selectedTerminalNumbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in scopedEntries)
        {
            var currentBranchNo = entry.BranchNo;
            var cashNo = entry.CashNo;
            var allCashEntries = entriesByCashNo.GetValueOrDefault(cashNo) ?? [];
            var otherBranches = allCashEntries
                .Where(item => item.BranchNo != currentBranchNo)
                .Select(item => item.BranchNo)
                .Distinct()
                .OrderBy(item => item)
                .ToArray();

            if (otherBranches.Length > 0)
            {
                issues.Add(new CashRegisterDefinitionIssueDto(
                    "SHARED_CASH_REGISTER_NO",
                    "error",
                    currentBranchNo,
                    cashNo,
                    null,
                    null,
                    $"Kasa {cashNo} numarasi baska subelerde de tanimli (Sube: {string.Join(", ", otherBranches)}). Fiziksel kasa numarasi sistemde tekil olmalidir."));
            }

            var currentBranchFinanceNumbers = allCashEntries
                .Where(item => item.BranchNo == currentBranchNo && item.FinanceNumber.Length > 0)
                .Select(item => item.FinanceNumber)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var otherBranchFinanceNumbers = allCashEntries
                .Where(item => item.BranchNo != currentBranchNo && item.FinanceNumber.Length > 0)
                .Select(item => item.FinanceNumber)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var cashRows = allTerminalRows
                .Where(row =>
                {
                    if (row.CashNo != cashNo)
                    {
                        return false;
                    }

                    if (otherBranches.Length == 0)
                    {
                        return true;
                    }

                    var terminalNo = row.CashRegisterNo.Trim();
                    if (terminalNo.Length == 0 || currentBranchFinanceNumbers.Contains(terminalNo))
                    {
                        return true;
                    }

                    return !otherBranchFinanceNumbers.Contains(terminalNo);
                })
                .ToArray();

            if (cashRows.Length == 0)
            {
                issues.Add(new CashRegisterDefinitionIssueDto(
                    "MISSING_TERMINAL_GROUP",
                    "warning",
                    currentBranchNo,
                    cashNo,
                    null,
                    null,
                    $"Kasa {cashNo} icin POS/PAV ve banka terminali tanimlanmamis."));
                continue;
            }

            var financeNumbers = cashRows
                .Select(item => item.CashRegisterNo.Trim())
                .Where(item => item.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            foreach (var financeNumber in financeNumbers)
            {
                selectedTerminalNumbers.Add(financeNumber);
            }

            if (financeNumbers.Length > 1)
            {
                issues.Add(new CashRegisterDefinitionIssueDto(
                    "MULTIPLE_TERMINAL_GROUPS",
                    "error",
                    currentBranchNo,
                    cashNo,
                    string.Join(", ", financeNumbers),
                    null,
                    $"Kasa {cashNo} birden fazla POS/PAV grubuna bagli: {string.Join(", ", financeNumbers)}."));
            }

            foreach (var row in cashRows)
            {
                if (string.IsNullOrWhiteSpace(row.CashRegisterNo) ||
                    string.IsNullOrWhiteSpace(row.Bank) ||
                    string.IsNullOrWhiteSpace(row.TerminalId) ||
                    string.IsNullOrWhiteSpace(row.MerchantNo))
                {
                    issues.Add(new CashRegisterDefinitionIssueDto(
                        "INCOMPLETE_TERMINAL_ROW",
                        "error",
                        currentBranchNo,
                        cashNo,
                        NullIfWhiteSpace(row.CashRegisterNo),
                        NullIfWhiteSpace(row.Bank),
                        $"Kasa {cashNo} terminal satirinda PAV, banka, terminal ID veya merchant bilgisi eksik."));
                    continue;
                }

                if (!catalogKeys.Contains(NormalizeCatalogKey(row.Bank)))
                {
                    issues.Add(new CashRegisterDefinitionIssueDto(
                        "UNKNOWN_BANK",
                        "error",
                        currentBranchNo,
                        cashNo,
                        row.CashRegisterNo.Trim(),
                        row.Bank.Trim(),
                        $"{row.Bank.Trim()} bankasi Furpa odeme tipi katalogunda bulunamadi. Terminal satirini gecerli bir banka secerek guncelleyin."));
                }
            }
        }

        if (selectedTerminalNumbers.Count > 0)
        {
            var terminalNumberFilter = selectedTerminalNumbers.ToArray();
            var groupMappings = await furpaDbContext.CashRegisterDetails
                .AsNoTracking()
                .Where(item =>
                    item.CashNo.HasValue &&
                    item.CashRegisterNo != null &&
                    terminalNumberFilter.Contains(item.CashRegisterNo.Trim()))
                .Select(item => new
                {
                    TerminalNo = item.CashRegisterNo!,
                    CashNo = item.CashNo!.Value
                })
                .Distinct()
                .ToArrayAsync(cancellationToken);

            var scopedBranchesByCashNo = scopedEntries
                .GroupBy(item => item.CashNo)
                .ToDictionary(
                    group => group.Key,
                    group => group.Select(item => item.BranchNo).Distinct().ToArray());

            foreach (var group in groupMappings.GroupBy(
                         item => item.TerminalNo.Trim(),
                         StringComparer.OrdinalIgnoreCase))
            {
                var mappedCashNos = group
                    .Select(item => item.CashNo)
                    .Distinct()
                    .OrderBy(item => item)
                    .ToArray();
                if (mappedCashNos.Length <= 1)
                {
                    continue;
                }

                foreach (var cashNo in mappedCashNos)
                {
                    if (!scopedBranchesByCashNo.TryGetValue(cashNo, out var mappedBranches))
                    {
                        continue;
                    }

                    foreach (var mappedBranchNo in mappedBranches)
                    {
                        issues.Add(new CashRegisterDefinitionIssueDto(
                            "TERMINAL_GROUP_SHARED",
                            "error",
                            mappedBranchNo,
                            cashNo,
                            group.Key,
                            null,
                            $"{group.Key} POS/PAV grubu birden fazla fiziksel kasaya bagli: {string.Join(", ", mappedCashNos)}."));
                    }
                }
            }
        }

        return issues
            .GroupBy(item => new
            {
                item.Code,
                item.BranchNo,
                item.CashNo,
                item.TerminalNo,
                item.Bank
            })
            .Select(group => group.First())
            .OrderByDescending(item => item.Severity == "error")
            .ThenBy(item => item.BranchNo)
            .ThenBy(item => item.CashNo)
            .ThenBy(item => item.Code)
            .ThenBy(item => item.Bank)
            .ToArray();
    }

    public async Task<IReadOnlyCollection<CashRegisterTerminalDto>> MoveCashRegisterTerminalGroupAsync(
        int sourceBranchNo,
        int sourceCashNo,
        string terminalNo,
        MoveCashRegisterTerminalGroupRequest request,
        CancellationToken cancellationToken)
    {
        ValidatePositive(sourceBranchNo, nameof(sourceBranchNo));
        ValidatePositive(sourceCashNo, nameof(sourceCashNo));
        ValidatePositive(request.TargetBranchNo, nameof(request.TargetBranchNo));
        ValidatePositive(request.TargetCashNo, nameof(request.TargetCashNo));
        var normalizedTerminalNo = NormalizeText(terminalNo, 40, nameof(terminalNo));

        if (sourceBranchNo == request.TargetBranchNo && sourceCashNo == request.TargetCashNo)
        {
            throw new ArgumentException("Hedef sube ve kasa mevcut konumdan farkli olmalidir.", nameof(request));
        }

        return await ExecuteFurpaTransactionAsync(
            IsolationLevel.Serializable,
            async () =>
            {
                await EnsureCashRegisterExistsAsync(sourceBranchNo, sourceCashNo, cancellationToken);
                await EnsureCashRegisterExistsAsync(request.TargetBranchNo, request.TargetCashNo, cancellationToken);

                var groupRows = await furpaDbContext.CashRegisterDetails
                    .Where(item => item.CashRegisterNo == normalizedTerminalNo)
                    .OrderBy(item => item.Id)
                    .ToArrayAsync(cancellationToken);

                if (groupRows.Length == 0)
                {
                    throw new KeyNotFoundException($"{normalizedTerminalNo} POS/PAV terminal grubu bulunamadi.");
                }

                if (groupRows.Any(item => item.CashNo != sourceCashNo))
                {
                    var locations = await ResolveTerminalLocationsAsync(
                        normalizedTerminalNo,
                        branchNo: null,
                        exactMatch: true,
                        cancellationToken);
                    throw new InvalidOperationException(
                        BuildTerminalLocationConflictMessage(normalizedTerminalNo, locations));
                }

                foreach (var row in groupRows)
                {
                    row.CashNo = request.TargetCashNo;
                }

                await furpaDbContext.SaveChangesAsync(cancellationToken);
                await SyncCashRegistryFinanceNumberAsync(sourceBranchNo, sourceCashNo, cancellationToken);
                await SyncCashRegistryFinanceNumberAsync(request.TargetBranchNo, request.TargetCashNo, cancellationToken);
                return groupRows.Select(ToTerminalDto).ToArray();
            },
            cancellationToken);
    }

    public async Task<IReadOnlyCollection<CashRegisterTerminalDto>> RenameCashRegisterTerminalGroupAsync(
        int branchNo,
        int cashNo,
        string terminalNo,
        RenameCashRegisterTerminalGroupRequest request,
        CancellationToken cancellationToken)
    {
        ValidatePositive(branchNo, nameof(branchNo));
        ValidatePositive(cashNo, nameof(cashNo));
        var currentTerminalNo = NormalizeText(terminalNo, 40, nameof(terminalNo));
        var newTerminalNo = NormalizeText(request.NewTerminalNo, 40, nameof(request.NewTerminalNo));

        if (string.Equals(currentTerminalNo, newTerminalNo, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Yeni POS/PAV numarasi mevcut numaradan farkli olmalidir.", nameof(request));
        }

        return await ExecuteFurpaTransactionAsync(
            IsolationLevel.Serializable,
            async () =>
            {
                await EnsureCashRegisterExistsAsync(branchNo, cashNo, cancellationToken);

                var groupRows = await furpaDbContext.CashRegisterDetails
                    .Where(item => item.CashNo == cashNo && item.CashRegisterNo == currentTerminalNo)
                    .OrderBy(item => item.Id)
                    .ToArrayAsync(cancellationToken);

                if (groupRows.Length == 0)
                {
                    throw new KeyNotFoundException($"{currentTerminalNo} POS/PAV terminal grubu bu kasada bulunamadi.");
                }

                await EnsureTerminalGroupOwnershipAsync(branchNo, cashNo, currentTerminalNo, cancellationToken);

                var usedByAnotherCashRegister = await furpaDbContext.CashRegisterDetails
                    .AsNoTracking()
                    .AnyAsync(
                        item =>
                            item.CashRegisterNo == newTerminalNo &&
                            (!item.CashNo.HasValue || item.CashNo.Value != cashNo),
                        cancellationToken);
                if (usedByAnotherCashRegister)
                {
                    var locations = await ResolveTerminalLocationsAsync(
                        newTerminalNo,
                        branchNo: null,
                        exactMatch: true,
                        cancellationToken);
                    throw new InvalidOperationException(
                        BuildTerminalLocationConflictMessage(newTerminalNo, locations));
                }

                var existingLocations = await ResolveTerminalLocationsAsync(
                    newTerminalNo,
                    branchNo: null,
                    exactMatch: true,
                    cancellationToken);
                if (existingLocations.Any(location => location.BranchNo != branchNo))
                {
                    throw new InvalidOperationException(
                        BuildTerminalLocationConflictMessage(newTerminalNo, existingLocations));
                }

                var otherRowsOnCash = await furpaDbContext.CashRegisterDetails
                    .AsNoTracking()
                    .Where(item => item.CashNo == cashNo && item.CashRegisterNo != currentTerminalNo)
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

                otherRowsOnCash = await FilterTerminalRowsForBranchAsync(
                    branchNo,
                    [cashNo],
                    otherRowsOnCash,
                    cancellationToken);

                var remainingOtherTerminalNos = otherRowsOnCash
                    .Select(item => item.CashRegisterNo.Trim())
                    .Where(item => item.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                if (remainingOtherTerminalNos.Length > 0 &&
                    !remainingOtherTerminalNos.Contains(newTerminalNo, StringComparer.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"Kasa {cashNo} zaten {string.Join(", ", remainingOtherTerminalNos)} POS/PAV grubuna bagli. Grubu mevcut POS/PAV numarasina birlestirebilir veya once diger grubu tasiyabilirsiniz.");
                }

                var targetExistingKeys = otherRowsOnCash
                    .Where(item => string.Equals(item.CashRegisterNo.Trim(), newTerminalNo, StringComparison.OrdinalIgnoreCase))
                    .Select(item => (
                        Bank: item.Bank.Trim(),
                        TerminalId: item.TerminalId.Trim(),
                        MerchantNo: item.MerchantNo.Trim()))
                    .ToHashSet();

                foreach (var row in groupRows)
                {
                    var key = (
                        Bank: (row.Bank ?? string.Empty).Trim(),
                        TerminalId: (row.TerminalId ?? string.Empty).Trim(),
                        MerchantNo: (row.MerchantNo ?? string.Empty).Trim());
                    if (targetExistingKeys.Contains(key))
                    {
                        throw new InvalidOperationException(
                            $"{newTerminalNo} icin ayni banka, terminal ID ve uye isyeri satiri ({key.Bank}) bu kasada zaten var.");
                    }
                }

                foreach (var row in groupRows)
                {
                    row.CashRegisterNo = newTerminalNo;
                }

                await furpaDbContext.SaveChangesAsync(cancellationToken);
                await SyncCashRegistryFinanceNumberAsync(branchNo, cashNo, cancellationToken);
                return groupRows.Select(ToTerminalDto).ToArray();
            },
            cancellationToken);
    }

    public async Task DeleteCashRegisterAsync(
        int branchNo,
        int cashNo,
        CancellationToken cancellationToken)
    {
        ValidatePositive(branchNo, nameof(branchNo));
        ValidatePositive(cashNo, nameof(cashNo));

        _ = await ExecuteFurpaTransactionAsync(
            IsolationLevel.Serializable,
            async () =>
            {
                var cashRegistry = await furpaDbContext.CashRegistryDetails
                    .FirstOrDefaultAsync(
                        item =>
                            item.BranchNo == branchNo &&
                            item.CashRegisterNo == cashNo,
                        cancellationToken)
                    ?? throw new KeyNotFoundException("Cash register was not found for this branch.");

                var terminalDetails = await furpaDbContext.CashRegisterDetails
                    .Where(item => item.CashNo == cashNo)
                    .ToArrayAsync(cancellationToken);
                var usedByAnotherBranch = await furpaDbContext.CashRegistryDetails
                    .AsNoTracking()
                    .AnyAsync(
                        item => item.BranchNo != branchNo && item.CashRegisterNo == cashNo,
                        cancellationToken);

                furpaDbContext.CashRegistryDetails.Remove(cashRegistry);
                if (!usedByAnotherBranch)
                {
                    furpaDbContext.CashRegisterDetails.RemoveRange(terminalDetails);
                }

                await furpaDbContext.SaveChangesAsync(cancellationToken);
                return true;
            },
            cancellationToken);
    }

    public async Task DeleteCashRegisterTerminalAsync(
        int branchNo,
        int cashNo,
        int terminalId,
        CancellationToken cancellationToken)
    {
        ValidatePositive(branchNo, nameof(branchNo));
        ValidatePositive(cashNo, nameof(cashNo));
        ValidatePositive(terminalId, nameof(terminalId));

        _ = await ExecuteFurpaTransactionAsync(
            IsolationLevel.Serializable,
            async () =>
            {
                await EnsureCashRegisterExistsAsync(branchNo, cashNo, cancellationToken);
                var detail = await furpaDbContext.CashRegisterDetails
                    .FirstOrDefaultAsync(
                        item => item.Id == terminalId && item.CashNo == cashNo,
                        cancellationToken)
                    ?? throw new KeyNotFoundException("Terminal detail was not found.");

                furpaDbContext.CashRegisterDetails.Remove(detail);
                await furpaDbContext.SaveChangesAsync(cancellationToken);
                await SyncCashRegistryFinanceNumberAsync(branchNo, cashNo, cancellationToken);
                return true;
            },
            cancellationToken);
    }

    public async Task<IReadOnlyCollection<CashRegisterMessageStatusDto>> ReadCashRegisterMessageStatusAsync(
        int branchNo,
        CancellationToken cancellationToken)
    {
        ValidatePositive(branchNo, nameof(branchNo));

        var branch = await furpaDbContext.BranchDetails
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.BranchNo == branchNo, cancellationToken)
            ?? throw new KeyNotFoundException("Branch settings were not found.");

        var cashRegisters = await furpaDbContext.CashRegistryDetails
            .AsNoTracking()
            .Where(item => item.BranchNo == branchNo)
            .OrderBy(item => item.CashRegisterNo)
            .ToArrayAsync(cancellationToken);

        var result = new List<CashRegisterMessageStatusDto>(cashRegisters.Length);
        foreach (var cashRegister in cashRegisters)
        {
            cancellationToken.ThrowIfCancellationRequested();
            result.Add(await ReadSingleMessageStatusAsync(branch, cashRegister, cancellationToken));
        }

        return result;
    }

    public async Task<IReadOnlyCollection<CashierDto>> ListCashiersAsync(
        CancellationToken cancellationToken) =>
        await furpaDbContext.Cashiers
            .AsNoTracking()
            .OrderBy(item => item.CashierCode)
            .Select(item => new CashierDto(
                item.CashierCode,
                item.CashierName,
                item.CashierAuthorization,
                item.CashierState))
            .ToArrayAsync(cancellationToken);

    public async Task<CashierPasswordDto> GetCashierPasswordAsync(
        int cashierCode,
        CancellationToken cancellationToken)
    {
        ValidatePositive(cashierCode, nameof(cashierCode));

        return await furpaDbContext.Cashiers
            .AsNoTracking()
            .Where(item => item.CashierCode == cashierCode)
            .Select(item => new CashierPasswordDto(
                item.CashierCode,
                item.CashierName,
                item.CashierPassword))
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Cashier was not found.");
    }

    public async Task<CashierPasswordMutationDto> CreateCashierAsync(
        CreateCashierRequest request,
        int currentUserWarehouseNo,
        CancellationToken cancellationToken)
    {
        ValidateNonNegative(currentUserWarehouseNo, nameof(currentUserWarehouseNo));
        var cashierName = NormalizeCashierName(request.CashierName);
        var authorization = NormalizeText(request.CashierAuthorization, 1, nameof(request.CashierAuthorization));

        return await ExecuteFurpaTransactionAsync(
            IsolationLevel.Serializable,
            async () =>
            {
                var lastCode = await furpaDbContext.Cashiers
                    .Select(item => (int?)item.CashierCode)
                    .MaxAsync(cancellationToken) ?? 0;
                var generatedPassword = GenerateNumericPassword();
                var now = DateTime.Now;

                var entity = new CashierEntity
                {
                    CreateUser = currentUserWarehouseNo,
                    CreateDate = now,
                    UpdateUser = currentUserWarehouseNo,
                    UpdateDate = now,
                    CashierCode = lastCode + 1,
                    CashierName = cashierName,
                    CashierPassword = generatedPassword,
                    CashierAuthorization = authorization,
                    CashierState = true
                };

                await furpaDbContext.Cashiers.AddAsync(entity, cancellationToken);
                await furpaDbContext.SaveChangesAsync(cancellationToken);
                await SynchronizeCashierDefinitionAsync(entity, cancellationToken);
                await furpaDbContext.SaveChangesAsync(cancellationToken);

                var cashier = ToCashierDto(entity);
                return new CashierPasswordMutationDto(
                    cashier.CashierCode,
                    generatedPassword,
                    cashier);
            },
            cancellationToken);
    }

    public async Task<CashierDto> UpdateCashierAsync(
        int cashierCode,
        UpdateCashierRequest request,
        int currentUserWarehouseNo,
        CancellationToken cancellationToken)
    {
        ValidatePositive(cashierCode, nameof(cashierCode));
        ValidateNonNegative(currentUserWarehouseNo, nameof(currentUserWarehouseNo));

        return await ExecuteFurpaTransactionAsync(
            IsolationLevel.ReadCommitted,
            async () =>
            {
                var entity = await furpaDbContext.Cashiers
                    .FirstOrDefaultAsync(item => item.CashierCode == cashierCode, cancellationToken)
                    ?? throw new KeyNotFoundException("Cashier was not found.");

                entity.UpdateUser = currentUserWarehouseNo;
                entity.UpdateDate = DateTime.Now;
                entity.CashierName = NormalizeCashierName(request.CashierName);
                entity.CashierAuthorization = NormalizeText(request.CashierAuthorization, 1, nameof(request.CashierAuthorization));
                entity.CashierState = request.CashierState;

                await SynchronizeCashierDefinitionAsync(entity, cancellationToken);
                await furpaDbContext.SaveChangesAsync(cancellationToken);
                return ToCashierDto(entity);
            },
            cancellationToken);
    }

    public async Task<CashierPasswordMutationDto> ResetCashierPasswordAsync(
        int cashierCode,
        int currentUserWarehouseNo,
        CancellationToken cancellationToken)
    {
        ValidatePositive(cashierCode, nameof(cashierCode));
        ValidateNonNegative(currentUserWarehouseNo, nameof(currentUserWarehouseNo));

        return await ExecuteFurpaTransactionAsync(
            IsolationLevel.ReadCommitted,
            async () =>
            {
                var entity = await furpaDbContext.Cashiers
                    .FirstOrDefaultAsync(item => item.CashierCode == cashierCode, cancellationToken)
                    ?? throw new KeyNotFoundException("Cashier was not found.");

                var generatedPassword = GenerateNumericPassword();
                entity.CashierPassword = generatedPassword;
                entity.UpdateUser = currentUserWarehouseNo;
                entity.UpdateDate = DateTime.Now;

                await SynchronizeCashierDefinitionAsync(entity, cancellationToken);
                await furpaDbContext.SaveChangesAsync(cancellationToken);

                var cashier = ToCashierDto(entity);
                return new CashierPasswordMutationDto(
                    cashier.CashierCode,
                    generatedPassword,
                    cashier);
            },
            cancellationToken);
    }

    public async Task<IReadOnlyCollection<B2BBulletinDto>> ListB2BBulletinsAsync(
        string? search,
        int take,
        CancellationToken cancellationToken)
    {
        var normalizedTake = NormalizeTake(take, 100, 500);
        var filter = search?.Trim();

        var query = furpaB2BDbContext.Bulletins.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(filter))
        {
            query = query.Where(item =>
                (item.BultenDefination != null && EF.Functions.Like(item.BultenDefination, $"%{filter}%")) ||
                (item.BultenLink != null && EF.Functions.Like(item.BultenLink, $"%{filter}%")));
        }

        return await query
            .OrderByDescending(item => item.BultenCreateDate)
            .ThenByDescending(item => item.Id)
            .Take(normalizedTake)
            .Select(item => ToB2BBulletinDto(item))
            .ToArrayAsync(cancellationToken);
    }

    public async Task<B2BBulletinDto> CreateB2BBulletinAsync(
        SaveB2BBulletinRequest request,
        CancellationToken cancellationToken)
    {
        var entity = new B2BBulletinEntity
        {
            BultenDefination = NormalizeOptionalText(request.Definition, nameof(request.Definition)),
            BultenLink = NormalizeOptionalText(request.Link, nameof(request.Link)),
            BultenCreateDate = request.CreateDate ?? DateTime.Now
        };

        await furpaB2BDbContext.Bulletins.AddAsync(entity, cancellationToken);
        await furpaB2BDbContext.SaveChangesAsync(cancellationToken);

        return ToB2BBulletinDto(entity);
    }

    public async Task<B2BBulletinDto> UpdateB2BBulletinAsync(
        int id,
        SaveB2BBulletinRequest request,
        CancellationToken cancellationToken)
    {
        ValidatePositive(id, nameof(id));

        var entity = await furpaB2BDbContext.Bulletins
            .FirstOrDefaultAsync(item => item.Id == id, cancellationToken)
            ?? throw new KeyNotFoundException("B2B bulletin was not found.");

        entity.BultenDefination = NormalizeOptionalText(request.Definition, nameof(request.Definition));
        entity.BultenLink = NormalizeOptionalText(request.Link, nameof(request.Link));
        entity.BultenCreateDate = request.CreateDate ?? entity.BultenCreateDate;

        await furpaB2BDbContext.SaveChangesAsync(cancellationToken);

        return ToB2BBulletinDto(entity);
    }

    public async Task DeleteB2BBulletinAsync(int id, CancellationToken cancellationToken)
    {
        ValidatePositive(id, nameof(id));

        var entity = await furpaB2BDbContext.Bulletins
            .FirstOrDefaultAsync(item => item.Id == id, cancellationToken)
            ?? throw new KeyNotFoundException("B2B bulletin was not found.");

        furpaB2BDbContext.Bulletins.Remove(entity);
        await furpaB2BDbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyCollection<B2BUserDto>> ListB2BUsersAsync(
        string? search,
        bool includeInactive,
        int take,
        CancellationToken cancellationToken)
    {
        var normalizedTake = NormalizeTake(take, 100, 500);
        var filter = search?.Trim();

        var query = furpaB2BDbContext.Users.AsNoTracking();

        if (!includeInactive)
        {
            query = query.Where(item => item.Status);
        }

        if (!string.IsNullOrWhiteSpace(filter))
        {
            query = query.Where(item =>
                EF.Functions.Like(item.UserFullName, $"%{filter}%") ||
                EF.Functions.Like(item.UserMail, $"%{filter}%") ||
                (item.Menus != null && EF.Functions.Like(item.Menus, $"%{filter}%")));
        }

        var users = await query
            .OrderBy(item => item.UserFullName)
            .Take(normalizedTake)
            .ToArrayAsync(cancellationToken);

        var userIds = users.Select(item => item.UserId).ToArray();
        var accounts = await furpaB2BDbContext.UserAccounts
            .AsNoTracking()
            .Where(item => userIds.Contains(item.UserId))
            .ToArrayAsync(cancellationToken);

        var accountsByUserId = accounts
            .GroupBy(item => item.UserId)
            .ToDictionary(group => group.Key, group => group.ToArray());

        return users
            .Select(item =>
            {
                var userAccounts = accountsByUserId.GetValueOrDefault(item.UserId) ?? [];
                return ToB2BUserDto(item, userAccounts);
            })
            .ToArray();
    }

    public async Task<B2BUserDetailDto> GetB2BUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await furpaB2BDbContext.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.UserId == userId, cancellationToken)
            ?? throw new KeyNotFoundException("B2B user was not found.");

        return await BuildB2BUserDetailAsync(user, cancellationToken);
    }

    public async Task<B2BUserDetailDto> CreateB2BUserAsync(
        CreateB2BUserRequest request,
        CancellationToken cancellationToken)
    {
        var userFullName = NormalizeText(request.UserFullName, 70, nameof(request.UserFullName));
        var userMail = NormalizeText(request.UserMail, 150, nameof(request.UserMail));
        var (passwordSalt, passwordHash) = CreateB2BPasswordHash(request.Password);
        var normalizedMenus = NormalizeB2BMenus(request.Menus);
        var normalizedAccounts = NormalizeB2BAccountInputs(request.Accounts);

        await EnsureB2BUserMailAvailableAsync(userMail, excludedUserId: null, cancellationToken);
        await EnsureActiveB2BAccountsExistAsync(
            normalizedAccounts.Select(account => account.AccountId),
            cancellationToken);

        var user = new B2BUserEntity
        {
            UserId = Guid.NewGuid(),
            UserFullName = userFullName,
            UserMail = userMail,
            UserPasswordSalt = passwordSalt,
            UserPasswordHash = passwordHash,
            Status = request.Status,
            CreateDate = DateTime.Now,
            Menus = normalizedMenus,
            UserEndDate = request.UserEndDate
        };

        await furpaB2BDbContext.Users.AddAsync(user, cancellationToken);

        if (normalizedAccounts.Count > 0)
        {
            var accountEntities = normalizedAccounts
                .Select(account => new B2BUserAccountEntity
                {
                    UserId = user.UserId,
                    AccountId = account.AccountId,
                    Category = account.Category
                })
                .ToArray();

            await furpaB2BDbContext.UserAccounts.AddRangeAsync(accountEntities, cancellationToken);
        }

        await furpaB2BDbContext.SaveChangesAsync(cancellationToken);

        return await BuildB2BUserDetailAsync(user, cancellationToken);
    }

    public async Task<B2BUserDetailDto> UpdateB2BUserAsync(
        Guid userId,
        UpdateB2BUserRequest request,
        CancellationToken cancellationToken)
    {
        var user = await furpaB2BDbContext.Users
            .FirstOrDefaultAsync(item => item.UserId == userId, cancellationToken)
            ?? throw new KeyNotFoundException("B2B user was not found.");

        var userFullName = NormalizeText(request.UserFullName, 70, nameof(request.UserFullName));
        var userMail = NormalizeText(request.UserMail, 150, nameof(request.UserMail));

        await EnsureB2BUserMailAvailableAsync(userMail, userId, cancellationToken);

        user.UserFullName = userFullName;
        user.UserMail = userMail;
        user.Status = request.Status;
        user.Menus = NormalizeB2BMenus(request.Menus);
        user.UserEndDate = request.UserEndDate;

        if (request.Accounts is not null)
        {
            var normalizedAccounts = NormalizeB2BAccountInputs(request.Accounts);
            var desiredKeys = normalizedAccounts
                .Select(account => (account.AccountId, CategoryKey: account.Category.ToUpperInvariant()))
                .ToHashSet();

            var existingAccounts = await furpaB2BDbContext.UserAccounts
                .Where(item => item.UserId == userId)
                .ToArrayAsync(cancellationToken);

            var existingAccountIds = existingAccounts
                .Select(item => item.AccountId)
                .ToHashSet();
            await EnsureActiveB2BAccountsExistAsync(
                normalizedAccounts
                    .Select(account => account.AccountId)
                    .Where(accountId => !existingAccountIds.Contains(accountId)),
                cancellationToken);

            var accountsToRemove = existingAccounts
                .Where(item => !desiredKeys.Contains((item.AccountId, item.Category.Trim().ToUpperInvariant())))
                .ToArray();

            if (accountsToRemove.Length > 0)
            {
                furpaB2BDbContext.UserAccounts.RemoveRange(accountsToRemove);
            }

            var existingKeys = existingAccounts
                .Select(item => (item.AccountId, CategoryKey: item.Category.Trim().ToUpperInvariant()))
                .ToHashSet();

            var accountsToAdd = normalizedAccounts
                .Where(account => !existingKeys.Contains((account.AccountId, account.Category.ToUpperInvariant())))
                .Select(account => new B2BUserAccountEntity
                {
                    UserId = userId,
                    AccountId = account.AccountId,
                    Category = account.Category
                })
                .ToArray();

            if (accountsToAdd.Length > 0)
            {
                await furpaB2BDbContext.UserAccounts.AddRangeAsync(accountsToAdd, cancellationToken);
            }
        }

        await furpaB2BDbContext.SaveChangesAsync(cancellationToken);

        return await BuildB2BUserDetailAsync(user, cancellationToken);
    }

    public async Task ResetB2BUserPasswordAsync(
        Guid userId,
        ResetB2BUserPasswordRequest request,
        CancellationToken cancellationToken)
    {
        var user = await furpaB2BDbContext.Users
            .FirstOrDefaultAsync(item => item.UserId == userId, cancellationToken)
            ?? throw new KeyNotFoundException("B2B user was not found.");

        var (passwordSalt, passwordHash) = CreateB2BPasswordHash(request.NewPassword);
        user.UserPasswordSalt = passwordSalt;
        user.UserPasswordHash = passwordHash;

        await furpaB2BDbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyCollection<B2BMenuOptionDto>> ListB2BMenusAsync(
        CancellationToken cancellationToken)
    {
        return await furpaB2BDbContext.Menus
            .AsNoTracking()
            .Where(menu => menu.Status)
            .Join(
                furpaB2BDbContext.MenuGroups.AsNoTracking().Where(group => group.Status),
                menu => menu.MenuGroupId,
                group => group.Id,
                (menu, group) => new
                {
                    menu.Id,
                    menu.MenuName,
                    menu.MenuRoute,
                    menu.MenuIcon,
                    menu.MenuGroupId,
                    group.MenuGroupName
                })
            .OrderBy(item => item.MenuGroupId)
            .ThenBy(item => item.Id)
            .Select(item => new B2BMenuOptionDto(
                item.Id,
                item.MenuName,
                item.MenuRoute,
                item.MenuIcon,
                item.MenuGroupId,
                item.MenuGroupName))
            .ToArrayAsync(cancellationToken);
    }

    public async Task<IReadOnlyCollection<B2BAccountLookupDto>> SearchB2BAccountsAsync(
        string? search,
        int take,
        CancellationToken cancellationToken)
    {
        var normalizedTake = NormalizeTake(take, 20, 100);
        var filter = search?.Trim();

        var query = mikroDbContext.CARI_HESAPLARs
            .AsNoTracking()
            .Where(item => !(item.cari_iptal ?? false));

        if (!string.IsNullOrWhiteSpace(filter))
        {
            query = query.Where(item =>
                (item.cari_kod != null && EF.Functions.Like(item.cari_kod, $"%{filter}%")) ||
                (item.cari_unvan1 != null && EF.Functions.Like(item.cari_unvan1, $"%{filter}%")) ||
                (item.cari_unvan2 != null && EF.Functions.Like(item.cari_unvan2, $"%{filter}%")) ||
                (item.cari_vdaire_no != null && EF.Functions.Like(item.cari_vdaire_no, $"%{filter}%")));
        }

        var rows = await query
            .OrderBy(item => item.cari_kod)
            .ThenBy(item => item.cari_unvan1)
            .Take(normalizedTake)
            .Select(item => new
            {
                item.cari_Guid,
                item.cari_kod,
                item.cari_unvan1,
                item.cari_unvan2,
                item.cari_vdaire_no
            })
            .ToArrayAsync(cancellationToken);

        return rows
            .Select(item => new B2BAccountLookupDto(
                item.cari_Guid,
                item.cari_kod?.Trim() ?? string.Empty,
                FormatMikroAccountTitle(item.cari_unvan1, item.cari_unvan2),
                string.IsNullOrWhiteSpace(item.cari_vdaire_no) ? null : item.cari_vdaire_no.Trim()))
            .ToArray();
    }

    private async Task EnsureB2BUserMailAvailableAsync(
        string userMail,
        Guid? excludedUserId,
        CancellationToken cancellationToken)
    {
        var normalizedMailLower = userMail.ToLowerInvariant();
        var exists = await furpaB2BDbContext.Users
            .AsNoTracking()
            .AnyAsync(
                item => item.UserMail.ToLower() == normalizedMailLower &&
                        (!excludedUserId.HasValue || item.UserId != excludedUserId.Value),
                cancellationToken);

        if (exists)
        {
            throw new InvalidOperationException($"Bu e-posta adresi ile kayitli B2B kullanicisi zaten var: {userMail}");
        }
    }

    private async Task EnsureActiveB2BAccountsExistAsync(
        IEnumerable<Guid> accountIds,
        CancellationToken cancellationToken)
    {
        var requestedAccountIds = accountIds
            .Distinct()
            .ToArray();

        if (requestedAccountIds.Length == 0)
        {
            return;
        }

        var activeAccountIds = await mikroDbContext.CARI_HESAPLARs
            .AsNoTracking()
            .Where(item =>
                requestedAccountIds.Contains(item.cari_Guid) &&
                !(item.cari_iptal ?? false))
            .Select(item => item.cari_Guid)
            .Distinct()
            .ToArrayAsync(cancellationToken);

        var missingAccountIds = requestedAccountIds
            .Except(activeAccountIds)
            .ToArray();

        if (missingAccountIds.Length > 0)
        {
            throw new ArgumentException(
                $"B2B kullanicisina baglanacak aktif Mikro carisi bulunamadi: {string.Join(", ", missingAccountIds)}",
                nameof(accountIds));
        }
    }

    private async Task<B2BUserDetailDto> BuildB2BUserDetailAsync(
        B2BUserEntity user,
        CancellationToken cancellationToken)
    {
        var accounts = await furpaB2BDbContext.UserAccounts
            .AsNoTracking()
            .Where(item => item.UserId == user.UserId)
            .OrderBy(item => item.Category)
            .ThenBy(item => item.Id)
            .ToArrayAsync(cancellationToken);

        Dictionary<Guid, (string Code, string Title)> accountInfoById = [];
        if (accounts.Length > 0)
        {
            var accountIds = accounts.Select(item => item.AccountId).Distinct().ToArray();
            var mikroAccounts = await mikroDbContext.CARI_HESAPLARs
                .AsNoTracking()
                .Where(item => accountIds.Contains(item.cari_Guid))
                .Select(item => new
                {
                    item.cari_Guid,
                    item.cari_kod,
                    item.cari_unvan1,
                    item.cari_unvan2
                })
                .ToArrayAsync(cancellationToken);

            accountInfoById = mikroAccounts
                .GroupBy(item => item.cari_Guid)
                .ToDictionary(
                    group => group.Key,
                    group =>
                    {
                        var first = group.First();
                        return (
                            Code: first.cari_kod?.Trim() ?? string.Empty,
                            Title: FormatMikroAccountTitle(first.cari_unvan1, first.cari_unvan2));
                    });
        }

        return ToB2BUserDetailDto(user, accounts, accountInfoById);
    }

    private static (byte[] PasswordSalt, byte[] PasswordHash) CreateB2BPasswordHash(string? password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < 6)
        {
            throw new ArgumentException("Sifre en az 6 karakter olmalidir.", nameof(password));
        }

        if (password.Length > 100)
        {
            throw new ArgumentException("Sifre en fazla 100 karakter olmalidir.", nameof(password));
        }

        using var hmac = new HMACSHA512();
        var salt = hmac.Key;
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(password));
        return (salt, hash);
    }

    private static string? NormalizeB2BMenus(string? menus)
    {
        if (string.IsNullOrWhiteSpace(menus))
        {
            return null;
        }

        var parts = menus
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return parts.Length == 0 ? null : string.Join(",", parts);
    }

    private static IReadOnlyList<B2BUserAccountInput> NormalizeB2BAccountInputs(
        IReadOnlyCollection<B2BUserAccountInput>? accounts)
    {
        if (accounts is null || accounts.Count == 0)
        {
            return [];
        }

        var result = new List<B2BUserAccountInput>(accounts.Count);
        var seen = new HashSet<(Guid AccountId, string CategoryKey)>();

        foreach (var account in accounts)
        {
            if (account.AccountId == Guid.Empty)
            {
                throw new ArgumentException("Bagli hesap kimligi gecersiz.", nameof(accounts));
            }

            var category = string.IsNullOrWhiteSpace(account.Category)
                ? "01"
                : NormalizeText(account.Category, 50, nameof(account.Category));
            var key = (account.AccountId, category.ToUpperInvariant());
            if (seen.Add(key))
            {
                result.Add(new B2BUserAccountInput(account.AccountId, category));
            }
        }

        return result;
    }

    private static string FormatMikroAccountTitle(string? unvan1, string? unvan2)
    {
        var first = unvan1?.Trim();
        var second = unvan2?.Trim();
        if (string.IsNullOrEmpty(first))
        {
            return second ?? string.Empty;
        }

        return string.IsNullOrEmpty(second) ? first : $"{first} {second}";
    }

    private static async Task<DeviceStatusDto> CheckSingleDeviceStatusAsync(DeviceStatusSource device)
    {
        if (string.IsNullOrWhiteSpace(device.IpAddress))
        {
            return new DeviceStatusDto(
                device.BranchNo,
                device.DeviceTypeId,
                device.DeviceTypeName,
                device.IpAddress,
                device.Description,
                false,
                null,
                "IP address is empty.");
        }

        try
        {
            using var ping = new Ping();
            var stopwatch = Stopwatch.StartNew();
            var reply = await ping.SendPingAsync(device.IpAddress, DevicePingTimeoutMilliseconds);
            stopwatch.Stop();

            var online = reply.Status == IPStatus.Success;
            return new DeviceStatusDto(
                device.BranchNo,
                device.DeviceTypeId,
                device.DeviceTypeName,
                device.IpAddress,
                device.Description,
                online,
                online ? reply.RoundtripTime : null,
                online ? null : reply.Status.ToString());
        }
        catch (Exception exception) when (exception is PingException or InvalidOperationException or ArgumentException)
        {
            return new DeviceStatusDto(
                device.BranchNo,
                device.DeviceTypeId,
                device.DeviceTypeName,
                device.IpAddress,
                device.Description,
                false,
                null,
                exception.Message);
        }
    }

    private static async Task<CashRegisterMessageStatusDto> ReadSingleMessageStatusAsync(
        BranchDetailEntity branch,
        CashRegistryDetailEntity cashRegister,
        CancellationToken cancellationToken)
    {
        var filePath = BuildMessageFilePath(branch, cashRegister.CashRegisterNo);

        if (string.IsNullOrWhiteSpace(branch.BranchIpAddress) ||
            string.IsNullOrWhiteSpace(branch.PoskonFolderPath))
        {
            return new CashRegisterMessageStatusDto(
                branch.BranchNo,
                cashRegister.CashRegisterNo,
                cashRegister.CashRegisterType,
                ResolveCashTypeName(cashRegister.CashRegisterType),
                ResolveCashTypeDescription(cashRegister.CashRegisterType),
                null,
                null,
                filePath,
                "Branch IP address or POSKON folder path is empty.");
        }

        try
        {
            await using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                bufferSize: 4096,
                useAsync: true);
            using var reader = new StreamReader(stream);
            var firstLine = await reader.ReadLineAsync(cancellationToken);
            var state = firstLine?.Contains("1071", StringComparison.OrdinalIgnoreCase) == true ? 0 : 1;

            return new CashRegisterMessageStatusDto(
                branch.BranchNo,
                cashRegister.CashRegisterNo,
                cashRegister.CashRegisterType,
                ResolveCashTypeName(cashRegister.CashRegisterType),
                ResolveCashTypeDescription(cashRegister.CashRegisterType),
                state,
                ResolveMessageStateName(state),
                filePath,
                null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new CashRegisterMessageStatusDto(
                branch.BranchNo,
                cashRegister.CashRegisterNo,
                cashRegister.CashRegisterType,
                ResolveCashTypeName(cashRegister.CashRegisterType),
                ResolveCashTypeDescription(cashRegister.CashRegisterType),
                null,
                null,
                filePath,
                exception.Message);
        }
    }

    private static string BuildMessageFilePath(BranchDetailEntity branch, int cashNo)
    {
        var host = branch.BranchIpAddress.Trim().Trim('\\', '/');
        var folder = branch.PoskonFolderPath.Trim().Trim('\\', '/');
        return $@"\\{host}\{folder}\MESAJ.{cashNo.ToString("000", CultureInfo.InvariantCulture)}";
    }

    private async Task<IReadOnlyCollection<SettingsTypeOptionDto>> ListScalesTypeOptionsAsync(
        CancellationToken cancellationToken)
    {
        var configuredValues = await furpaDbContext.BranchDetails
            .AsNoTracking()
            .Select(item => item.ScalesType)
            .Distinct()
            .ToArrayAsync(cancellationToken);

        return MergeTypeOptions(
            SettingsTypeCatalog.GetScalesTypeOptions(),
            configuredValues,
            SettingsTypeCatalog.ResolveScalesTypeOption);
    }

    private async Task<IReadOnlyCollection<SettingsTypeOptionDto>> ListCashTypeOptionsAsync(
        CancellationToken cancellationToken)
    {
        var configuredValues = await furpaDbContext.CashRegistryDetails
            .AsNoTracking()
            .Select(item => item.CashRegisterType)
            .Distinct()
            .ToArrayAsync(cancellationToken);

        return MergeTypeOptions(
            SettingsTypeCatalog.GetCashTypeOptions(),
            configuredValues,
            SettingsTypeCatalog.ResolveCashTypeOption);
    }

    private async Task<IReadOnlyCollection<TerminalBankOptionDto>> ListTerminalBankOptionsAsync(
        CancellationToken cancellationToken)
    {
        var paymentTypes = await furpaDbContext.PaymentTypes
            .AsNoTracking()
            .Where(item => item.PaymentGenus == 1)
            .OrderBy(item => item.PaymentName)
            .Select(item => new
            {
                PaymentName = item.PaymentName ?? string.Empty,
                item.PaymentTypeNo,
                AccountCode = item.AccountCode ?? string.Empty
            })
            .ToArrayAsync(cancellationToken);

        return paymentTypes
            .Where(item => !string.IsNullOrWhiteSpace(item.PaymentName))
            .Select(item => new TerminalBankOptionDto(
                item.PaymentName,
                item.PaymentTypeNo,
                item.AccountCode,
                string.IsNullOrWhiteSpace(item.AccountCode)
                    ? item.PaymentName
                    : item.PaymentName + " - " + item.AccountCode))
            .ToArray();
    }
    private static BranchDetailDto ToBranchDto(BranchDetailEntity item) =>
        new(
            item.BranchNo,
            item.BranchIpAddress,
            item.BranchScalesFolderPath,
            item.ScalesType,
            ResolveScalesTypeName(item.ScalesType),
            ResolveScalesTypeDescription(item.ScalesType),
            item.PoskonFolderPath,
            item.PosGenelFolderPath);

    private async Task<IReadOnlyDictionary<int, string>> ResolveCashFinanceNumbersAsync(
        int branchNo,
        IReadOnlyCollection<int> cashNos,
        CancellationToken cancellationToken)
    {
        if (cashNos.Count == 0)
        {
            return new Dictionary<int, string>();
        }

        var rows = await furpaDbContext.CashRegisterDetails
            .AsNoTracking()
            .Where(item =>
                item.CashNo.HasValue &&
                cashNos.Contains(item.CashNo.Value) &&
                furpaDbContext.CashRegistryDetails.Any(mapping =>
                    mapping.BranchNo == branchNo && mapping.CashRegisterNo == item.CashNo))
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

        rows = await FilterTerminalRowsForBranchAsync(
            branchNo,
            cashNos,
            rows,
            cancellationToken);

        var groupedFinanceNumbers = rows
            .Where(item => item.CashNo.HasValue && !string.IsNullOrWhiteSpace(item.CashRegisterNo))
            .GroupBy(item => item.CashNo!.Value)
            .Select(group => new
            {
                CashNo = group.Key,
                FinanceNumbers = group.Select(item => item.CashRegisterNo.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray()
            })
            .ToArray();

        var financeNumbersByCashNo = groupedFinanceNumbers
            .Where(group => group.FinanceNumbers.Length > 0)
            .ToDictionary(
                group => group.CashNo,
                group => group.FinanceNumbers.Length == 1
                    ? group.FinanceNumbers[0]
                    : string.Join(", ", group.FinanceNumbers),
                EqualityComparer<int>.Default);

        return financeNumbersByCashNo;
    }

    private static CashRegistryDto ToCashRegistryDto(CashRegistryDetailEntity item, string cashFinanceNumber) =>
        new(
            item.DetailId,
            item.BranchNo,
            item.CashRegisterNo,
            item.CashRegisterType,
            ResolveCashTypeName(item.CashRegisterType),
            ResolveCashTypeDescription(item.CashRegisterType),
            cashFinanceNumber);

    private static CashRegisterTerminalDto ToTerminalDto(FurpaCashRegisterDetailEntity item) =>
        new(
            item.Id,
            item.CashRegisterNo ?? string.Empty,
            item.Bank ?? string.Empty,
            item.TerminalId ?? string.Empty,
            item.MerchantNo ?? string.Empty,
            item.CashNo,
            item.PaymentTypeNo);

    private static CashRegisterTerminalDto ToTerminalDto(CashRegisterTerminalSource item) =>
        new(
            item.Id,
            item.CashRegisterNo,
            item.Bank,
            item.TerminalId,
            item.MerchantNo,
            item.CashNo,
            item.PaymentTypeNo);

    private sealed record CashRegisterTerminalSource(
        int Id,
        string CashRegisterNo,
        string Bank,
        string TerminalId,
        string MerchantNo,
        int? CashNo,
        int? PaymentTypeNo);

    private static CashierDto ToCashierDto(CashierEntity item) =>
        new(
            item.CashierCode,
            item.CashierName,
            item.CashierAuthorization,
            item.CashierState);

    private static B2BBulletinDto ToB2BBulletinDto(B2BBulletinEntity item) =>
        new(
            item.Id,
            item.BultenDefination ?? string.Empty,
            item.BultenLink ?? string.Empty,
            item.BultenCreateDate);

    private static B2BUserDto ToB2BUserDto(
        B2BUserEntity item,
        IReadOnlyCollection<B2BUserAccountEntity> accounts) =>
        new(
            item.UserId,
            item.UserFullName,
            item.UserMail,
            item.Status,
            item.CreateDate,
            item.Menus ?? string.Empty,
            item.UserEndDate,
            accounts.Count,
            accounts
                .Select(account => account.Category)
                .Where(category => !string.IsNullOrWhiteSpace(category))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(category => category)
                .ToArray());

    private static B2BUserDetailDto ToB2BUserDetailDto(
        B2BUserEntity item,
        IReadOnlyCollection<B2BUserAccountEntity> accounts,
        IReadOnlyDictionary<Guid, (string Code, string Title)> accountInfoById) =>
        new(
            item.UserId,
            item.UserFullName,
            item.UserMail,
            item.Status,
            item.CreateDate,
            item.Menus ?? string.Empty,
            item.UserEndDate,
            accounts
                .Select(account =>
                {
                    var hasInfo = accountInfoById.TryGetValue(account.AccountId, out var info);
                    return new B2BUserAccountDto(
                        account.Id,
                        account.AccountId,
                        account.Category,
                        hasInfo && !string.IsNullOrEmpty(info.Code) ? info.Code : null,
                        hasInfo && !string.IsNullOrEmpty(info.Title) ? info.Title : null);
                })
                .ToArray(),
            accounts.Count,
            accounts
                .Select(account => account.Category)
                .Where(category => !string.IsNullOrWhiteSpace(category))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(category => category)
                .ToArray());

    private static void ValidateBranchRequest(CreateBranchSettingsRequest request)
    {
        ValidatePositive(request.BranchNo, nameof(request.BranchNo));
        _ = NormalizeText(request.BranchIpAddress, 100, nameof(request.BranchIpAddress));
        _ = NormalizeText(request.BranchScalesFolderPath, 255, nameof(request.BranchScalesFolderPath));
        ValidateScalesType(request.ScalesType, nameof(request.ScalesType));
        _ = NormalizeText(request.PoskonFolderPath, 255, nameof(request.PoskonFolderPath));
        _ = NormalizeText(request.PosGenelFolderPath, 255, nameof(request.PosGenelFolderPath));
    }

    private static void ValidateCashRegistryRequests(IReadOnlyCollection<CreateCashRegistryRequest> cashRegisters)
    {
        var duplicateCashNos = cashRegisters
            .GroupBy(item => item.CashNo)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToArray();

        if (duplicateCashNos.Length > 0)
        {
            throw new InvalidOperationException(
                $"Duplicate cash register numbers were found: {string.Join(", ", duplicateCashNos)}");
        }

        foreach (var cashRegister in cashRegisters)
        {
            ValidatePositive(cashRegister.CashNo, nameof(cashRegister.CashNo));
        }
    }

    private static void ValidateCreateCashRegisterRequest(CreateCashRegisterRequest request)
    {
        ValidatePositive(request.BranchNo, nameof(request.BranchNo));
        ValidatePositive(request.CashNo, nameof(request.CashNo));

        if (request.Terminals.Count == 0)
        {
            throw new ArgumentException("At least one terminal is required.", nameof(request.Terminals));
        }
    }

    private static IReadOnlyCollection<NormalizedTerminalRequest> NormalizeTerminalRequests(
        IReadOnlyCollection<CreateCashRegisterTerminalRequest> terminals)
    {
        var normalized = terminals
            .Select(NormalizeTerminalRequest)
            .ToArray();

        var duplicateRows = normalized
            .GroupBy(
                item => $"{item.TerminalNo}\u001f{item.Bank}\u001f{item.TerminalId}\u001f{item.MerchantNo}",
                StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.First().TerminalNo)
            .ToArray();

        if (duplicateRows.Length > 0)
        {
            throw new InvalidOperationException(
                $"Duplicate terminal bank rows were found: {string.Join(", ", duplicateRows)}");
        }

        return normalized;
    }

    private async Task<IReadOnlyCollection<NormalizedTerminalRequest>> CanonicalizeTerminalBanksAsync(
        IReadOnlyCollection<NormalizedTerminalRequest> terminals,
        CancellationToken cancellationToken)
    {
        var bankCatalog = await ListTerminalBankCatalogAsync(cancellationToken);
        return terminals
            .Select(item => ApplyCanonicalPaymentType(item, bankCatalog))
            .ToArray();
    }

    private async Task<NormalizedTerminalRequest> CanonicalizeTerminalBankAsync(
        NormalizedTerminalRequest terminal,
        CancellationToken cancellationToken)
    {
        var bankCatalog = await ListTerminalBankCatalogAsync(cancellationToken);
        return ApplyCanonicalPaymentType(terminal, bankCatalog);
    }

    private async Task<IReadOnlyCollection<TerminalBankCatalogItem>> ListTerminalBankCatalogAsync(
        CancellationToken cancellationToken) =>
        await furpaDbContext.PaymentTypes
            .AsNoTracking()
            .Where(item => item.PaymentGenus == 1 && item.PaymentName != null && item.PaymentName != string.Empty)
            .OrderBy(item => item.PaymentTypeNo)
            .Select(item => new TerminalBankCatalogItem(
                item.PaymentName ?? string.Empty,
                item.PaymentTypeNo,
                item.AccountCode ?? string.Empty))
            .ToArrayAsync(cancellationToken);

    private static NormalizedTerminalRequest ApplyCanonicalPaymentType(
        NormalizedTerminalRequest terminal,
        IReadOnlyCollection<TerminalBankCatalogItem> bankCatalog)
    {
        var normalizedBank = NormalizeCatalogKey(terminal.Bank);
        var match = bankCatalog.FirstOrDefault(
            item => NormalizeCatalogKey(item.PaymentName) == normalizedBank);

        if (match is null)
        {
            throw new ArgumentException(
                $"'{terminal.Bank}' bankasi Furpa PaymentTypes odeme katalogunda bulunamadi. Bankayi listeden secin.",
                nameof(terminal.Bank));
        }

        return terminal with
        {
            Bank = match.PaymentName.Trim(),
            PaymentTypeNo = match.PaymentTypeNo
        };
    }

    private static string NormalizeCatalogKey(string value) =>
        value.Trim().ToUpper(TurkishCulture);

    private static string? NullIfWhiteSpace(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static NormalizedTerminalRequest NormalizeTerminalRequest(
        CreateCashRegisterTerminalRequest terminal) =>
        new(
            NormalizeText(terminal.TerminalNo, 40, nameof(terminal.TerminalNo)),
            NormalizeText(terminal.Bank, 100, nameof(terminal.Bank)),
            NormalizeText(terminal.TerminalId, 40, nameof(terminal.TerminalId)),
            NormalizeText(terminal.MerchantNo, 40, nameof(terminal.MerchantNo)),
            null);

    private async Task EnsureCashRegisterExistsAsync(
        int branchNo,
        int cashNo,
        CancellationToken cancellationToken)
    {
        ValidatePositive(branchNo, nameof(branchNo));
        ValidatePositive(cashNo, nameof(cashNo));

        var exists = await furpaDbContext.CashRegistryDetails
            .AsNoTracking()
            .AnyAsync(
                item => item.BranchNo == branchNo && item.CashRegisterNo == cashNo,
                cancellationToken);

        if (!exists)
        {
            throw new KeyNotFoundException("Cash register was not found for this branch.");
        }
    }

    private static string ResolvePrimaryFinanceNumber(IEnumerable<string?> terminalNumbers) =>
        terminalNumbers
            .Select(item => item?.Trim() ?? string.Empty)
            .FirstOrDefault(item => item.Length > 0)
        ?? string.Empty;

    private async Task SyncCashRegistryFinanceNumberAsync(
        int branchNo,
        int cashNo,
        CancellationToken cancellationToken)
    {
        var cashRegistry = await furpaDbContext.CashRegistryDetails
            .FirstOrDefaultAsync(
                item => item.BranchNo == branchNo && item.CashRegisterNo == cashNo,
                cancellationToken);
        if (cashRegistry is null)
        {
            return;
        }

        var terminalRows = await furpaDbContext.CashRegisterDetails
            .AsNoTracking()
            .Where(item =>
                item.CashNo == cashNo &&
                item.CashRegisterNo != null &&
                item.CashRegisterNo != string.Empty)
            .OrderBy(item => item.Id)
            .Select(item => new CashRegisterTerminalSource(
                item.Id, item.CashRegisterNo ?? string.Empty, item.Bank ?? string.Empty,
                item.TerminalId ?? string.Empty, item.MerchantNo ?? string.Empty,
                item.CashNo, item.PaymentTypeNo))
            .ToArrayAsync(cancellationToken);

        terminalRows = await FilterTerminalRowsForBranchAsync(branchNo, [cashNo], terminalRows, cancellationToken);
        var nextFinanceNumber = ResolvePrimaryFinanceNumber(terminalRows.Select(item => item.CashRegisterNo));
        if (!string.Equals(
                cashRegistry.CashFinanceNumber?.Trim() ?? string.Empty,
                nextFinanceNumber,
                StringComparison.Ordinal))
        {
            cashRegistry.CashFinanceNumber = nextFinanceNumber;
            await furpaDbContext.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task EnsureTerminalGroupOwnershipAsync(
        int branchNo,
        int cashNo,
        string terminalNo,
        CancellationToken cancellationToken)
    {
        var locations = await ResolveTerminalLocationsAsync(
            terminalNo, branchNo: null, exactMatch: true, cancellationToken);
        if (!locations.Any(location => location.BranchNo == branchNo && location.CashNo == cashNo) ||
            locations.Any(location => location.BranchNo != branchNo || location.CashNo != cashNo))
        {
            throw new InvalidOperationException(BuildTerminalLocationConflictMessage(terminalNo, locations));
        }
    }

    private async Task ValidateTerminalScopeAsync(
        int branchNo,
        int cashNo,
        NormalizedTerminalRequest terminal,
        int? excludedTerminalId,
        CancellationToken cancellationToken,
        string? previousTerminalNo = null)
    {
        var usedByAnotherCashRegister = await furpaDbContext.CashRegisterDetails
            .AsNoTracking()
            .AnyAsync(
                item =>
                    item.CashRegisterNo == terminal.TerminalNo &&
                    (!item.CashNo.HasValue || item.CashNo.Value != cashNo),
                cancellationToken);

        if (usedByAnotherCashRegister)
        {
            var locations = await ResolveTerminalLocationsAsync(
                terminal.TerminalNo,
                branchNo: null,
                exactMatch: true,
                cancellationToken);
            throw new InvalidOperationException(
                BuildTerminalLocationConflictMessage(terminal.TerminalNo, locations));
        }

        var isChangingOrCreatingTerminalNo = !excludedTerminalId.HasValue ||
            !string.Equals(previousTerminalNo?.Trim(), terminal.TerminalNo, StringComparison.OrdinalIgnoreCase);

        if (isChangingOrCreatingTerminalNo)
        {
            var otherRowsOnCash = await furpaDbContext.CashRegisterDetails
                .AsNoTracking()
                .Where(item =>
                    item.CashNo == cashNo &&
                    (!excludedTerminalId.HasValue || item.Id != excludedTerminalId.Value) &&
                    item.CashRegisterNo != null &&
                    item.CashRegisterNo != string.Empty)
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

            otherRowsOnCash = await FilterTerminalRowsForBranchAsync(
                branchNo,
                [cashNo],
                otherRowsOnCash,
                cancellationToken);

            var existingTerminalNos = otherRowsOnCash
                .Select(item => item.CashRegisterNo.Trim())
                .Where(item => item.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (existingTerminalNos.Length > 0 &&
                !existingTerminalNos.Contains(terminal.TerminalNo, StringComparer.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Kasa {cashNo} zaten {string.Join(", ", existingTerminalNos)} POS/PAV grubuna bagli. Ayni kasaya farkli bir POS/PAV numarasi ({terminal.TerminalNo}) eklenemez; mevcut PAV numarasini kullanin veya once mevcut grubu duzeltin/tasiyin.");
            }
        }

        var duplicateExists = await furpaDbContext.CashRegisterDetails
            .AsNoTracking()
            .AnyAsync(
                item =>
                    (!excludedTerminalId.HasValue || item.Id != excludedTerminalId.Value) &&
                    item.CashNo == cashNo &&
                    item.CashRegisterNo == terminal.TerminalNo &&
                    item.Bank == terminal.Bank &&
                    item.TerminalId == terminal.TerminalId &&
                    item.MerchantNo == terminal.MerchantNo,
                cancellationToken);

        if (duplicateExists)
        {
            throw new InvalidOperationException(
                $"{terminal.TerminalNo} icin ayni banka, terminal ID ve uye isyeri satiri bu kasada zaten var.");
        }

        var existingLocations = await ResolveTerminalLocationsAsync(
            terminal.TerminalNo,
            branchNo: null,
            exactMatch: true,
            cancellationToken);
        if (existingLocations.Any(location => location.BranchNo != branchNo))
        {
            throw new InvalidOperationException(
                BuildTerminalLocationConflictMessage(terminal.TerminalNo, existingLocations));
        }
    }

    private async Task<CashRegisterTerminalSource[]> FilterTerminalRowsForBranchAsync(
        int branchNo,
        IReadOnlyCollection<int> cashNos,
        CashRegisterTerminalSource[] rows,
        CancellationToken cancellationToken)
    {
        if (rows.Length == 0 || cashNos.Count == 0)
        {
            return rows;
        }

        var registryEntries = await furpaDbContext.CashRegistryDetails
            .AsNoTracking()
            .Where(item => cashNos.Contains(item.CashRegisterNo))
            .Select(item => new
            {
                item.BranchNo,
                CashNo = item.CashRegisterNo,
                FinanceNumber = item.CashFinanceNumber ?? string.Empty
            })
            .ToArrayAsync(cancellationToken);

        var entriesByCashNo = registryEntries
            .GroupBy(item => item.CashNo)
            .ToDictionary(group => group.Key, group => group.ToArray());

        return rows
            .Where(row =>
            {
                if (!row.CashNo.HasValue || !entriesByCashNo.TryGetValue(row.CashNo.Value, out var entries))
                {
                    return true;
                }

                // Normal case: CashRegisterNo belongs to a single branch.
                if (entries.Select(item => item.BranchNo).Distinct().Count() <= 1)
                {
                    return true;
                }

                var terminalNo = row.CashRegisterNo.Trim();
                if (string.IsNullOrWhiteSpace(terminalNo))
                {
                    return true;
                }

                var currentBranchFinanceNumbers = entries
                    .Where(item => item.BranchNo == branchNo && !string.IsNullOrWhiteSpace(item.FinanceNumber))
                    .Select(item => item.FinanceNumber.Trim())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var otherBranchFinanceNumbers = entries
                    .Where(item => item.BranchNo != branchNo && !string.IsNullOrWhiteSpace(item.FinanceNumber))
                    .Select(item => item.FinanceNumber.Trim())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                if (currentBranchFinanceNumbers.Contains(terminalNo))
                {
                    return true;
                }

                return !otherBranchFinanceNumbers.Contains(terminalNo);
            })
            .ToArray();
    }

    private async Task<IReadOnlyCollection<CashRegisterTerminalLocationDto>> ResolveTerminalLocationsAsync(
        string? terminalSearch,
        int? branchNo,
        bool exactMatch,
        CancellationToken cancellationToken)
    {
        var normalizedSearch = string.IsNullOrWhiteSpace(terminalSearch)
            ? null
            : terminalSearch.Trim();

        var terminalQuery = furpaDbContext.CashRegisterDetails
            .AsNoTracking()
            .Where(item => item.CashNo.HasValue && item.CashRegisterNo != null && item.CashRegisterNo != string.Empty);

        var allTerminalRows = await terminalQuery
            .Select(item => new
            {
                TerminalNo = item.CashRegisterNo!,
                CashNo = item.CashNo!.Value,
                Bank = item.Bank ?? string.Empty
            })
            .ToArrayAsync(cancellationToken);

        var matchingTerminalRows = allTerminalRows
            .Select(item => new
            {
                TerminalNo = item.TerminalNo.Trim(),
                item.CashNo,
                Bank = item.Bank.Trim()
            })
            .Where(item =>
                item.TerminalNo.Length > 0 &&
                (normalizedSearch is null ||
                 (exactMatch
                     ? string.Equals(item.TerminalNo, normalizedSearch, StringComparison.OrdinalIgnoreCase)
                     : item.TerminalNo.Contains(normalizedSearch, StringComparison.OrdinalIgnoreCase))))
            .ToArray();

        var allRegistryEntries = await furpaDbContext.CashRegistryDetails
            .AsNoTracking()
            .Select(item => new
            {
                item.BranchNo,
                CashNo = item.CashRegisterNo,
                FinanceNumber = (item.CashFinanceNumber ?? string.Empty).Trim()
            })
            .ToArrayAsync(cancellationToken);

        var entriesByCashNo = allRegistryEntries
            .GroupBy(item => item.CashNo)
            .ToDictionary(group => group.Key, group => group.ToArray());

        bool IsTerminalOwnedByBranch(int candidateBranchNo, int cashNo, string candidateTerminalNo)
        {
            if (!entriesByCashNo.TryGetValue(cashNo, out var entries) ||
                entries.Select(item => item.BranchNo).Distinct().Count() <= 1)
            {
                return true;
            }

            var currentBranchFinanceNumbers = entries
                .Where(item => item.BranchNo == candidateBranchNo && item.FinanceNumber.Length > 0)
                .Select(item => item.FinanceNumber)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var otherBranchFinanceNumbers = entries
                .Where(item => item.BranchNo != candidateBranchNo && item.FinanceNumber.Length > 0)
                .Select(item => item.FinanceNumber)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (currentBranchFinanceNumbers.Contains(candidateTerminalNo))
            {
                return true;
            }

            return !otherBranchFinanceNumbers.Contains(candidateTerminalNo);
        }

        var results = new List<CashRegisterTerminalLocationDto>();
        var coveredKeys = new HashSet<(string TerminalNo, int BranchNo, int CashNo)>();

        foreach (var group in matchingTerminalRows.GroupBy(
                     item => new { item.CashNo, TerminalKey = item.TerminalNo.ToUpperInvariant() }))
        {
            var representativeTerminalNo = group.First().TerminalNo;
            if (!entriesByCashNo.TryGetValue(group.Key.CashNo, out var mappings))
            {
                continue;
            }

            foreach (var mapping in mappings
                         .Where(item => !branchNo.HasValue || item.BranchNo == branchNo.Value)
                         .GroupBy(item => new { item.BranchNo, item.CashNo })
                         .Select(item => item.First()))
            {
                if (!IsTerminalOwnedByBranch(mapping.BranchNo, mapping.CashNo, representativeTerminalNo))
                {
                    continue;
                }

                var banks = group
                    .Select(item => item.Bank)
                    .Where(item => item.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(item => item)
                    .ToArray();

                results.Add(new CashRegisterTerminalLocationDto(
                    representativeTerminalNo,
                    mapping.BranchNo,
                    mapping.CashNo,
                    group.Count(),
                    banks));
                coveredKeys.Add((group.Key.TerminalKey, mapping.BranchNo, mapping.CashNo));
            }
        }

        // Also surface PAV/IBL/UB0 finance numbers present in CashRegistryDetails without bank rows yet.
        if (!exactMatch)
        {
            foreach (var entry in allRegistryEntries)
            {
                if (entry.FinanceNumber.Length == 0 ||
                    (branchNo.HasValue && entry.BranchNo != branchNo.Value))
                {
                    continue;
                }

                if (normalizedSearch is not null &&
                    !entry.FinanceNumber.Contains(normalizedSearch, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var key = (entry.FinanceNumber.ToUpperInvariant(), entry.BranchNo, entry.CashNo);
                if (coveredKeys.Add(key))
                {
                    results.Add(new CashRegisterTerminalLocationDto(
                        entry.FinanceNumber,
                        entry.BranchNo,
                        entry.CashNo,
                        0,
                        []));
                }
            }
        }

        return results
            .OrderBy(item => item.BranchNo)
            .ThenBy(item => item.CashNo)
            .ThenBy(item => item.TerminalNo, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string BuildTerminalLocationConflictMessage(
        string terminalNo,
        IReadOnlyCollection<CashRegisterTerminalLocationDto> locations)
    {
        if (locations.Count == 0)
        {
            return $"{terminalNo} POS/PAV numarasi Furpa kasa terminal kayitlarinda baska bir eslemeyle kullaniliyor.";
        }

        var locationText = string.Join(
            "; ",
            locations.Select(item =>
                $"{item.BranchNo} sube / {item.CashNo} kasa ({string.Join(", ", item.Banks)})"));
        return $"{terminalNo} POS/PAV numarasi zaten {locationText} altinda tanimli. Mevcut kaydi acip 'Dogru Kasaya Tasi' islemini kullanin.";
    }

    private static void ApplyTerminalValues(
        FurpaCashRegisterDetailEntity entity,
        NormalizedTerminalRequest terminal)
    {
        entity.CashRegisterNo = terminal.TerminalNo;
        entity.Bank = terminal.Bank;
        entity.TerminalId = terminal.TerminalId;
        entity.MerchantNo = terminal.MerchantNo;
        entity.PaymentTypeNo = terminal.PaymentTypeNo;
    }

    private static string NormalizeIpAddress(string value)
    {
        var normalized = NormalizeText(value, 100, nameof(value));
        if (!IPAddress.TryParse(normalized, out _))
        {
            throw new ArgumentException("IP address format is invalid.", nameof(value));
        }

        return normalized;
    }

    private static string NormalizeCashierName(string value) =>
        NormalizeText(value, 100, nameof(value)).ToUpper(TurkishCulture);

    private static int NormalizeTake(int value, int defaultValue, int maxValue)
    {
        if (value <= 0)
        {
            return defaultValue;
        }

        return Math.Min(value, maxValue);
    }

    private static string? NormalizeNullableText(string? value)
    {
        var normalized = value?.Trim();
        return string.IsNullOrWhiteSpace(normalized) ? null : normalized;
    }

    private static string? NormalizeOptionalText(string value, string parameterName)
    {
        if (value is null)
        {
            throw new ArgumentException("Value is required.", parameterName);
        }

        return NormalizeNullableText(value);
    }

    private static string NormalizeText(string value, int maxLength, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Value is required.", parameterName);
        }

        var normalized = value.Trim();
        if (normalized.Length > maxLength)
        {
            throw new ArgumentException($"Value can not be longer than {maxLength} characters.", parameterName);
        }

        return normalized;
    }

    private static void ValidatePositive(int value, string parameterName)
    {
        if (value <= 0)
        {
            throw new ArgumentException("Value must be greater than zero.", parameterName);
        }
    }

    private static void ValidateNonNegative(int value, string parameterName)
    {
        if (value < 0)
        {
            throw new ArgumentException("Value can not be negative.", parameterName);
        }
    }

    private static void ValidateScalesType(byte value, string parameterName)
    {
        if (!SettingsTypeCatalog.GetScalesTypeOptions().Any(item => item.Value == value))
        {
            throw new ArgumentException("Scales type must be 0 (CAS 16) or 1 (CAS 500).", parameterName);
        }
    }

    private static string ResolveScalesTypeName(byte value) =>
        SettingsTypeCatalog.ResolveScalesTypeOption(value).Name;

    private static string ResolveScalesTypeDescription(byte value) =>
        SettingsTypeCatalog.ResolveScalesTypeOption(value).Description;

    private static string ResolveCashTypeName(byte value) =>
        SettingsTypeCatalog.ResolveCashTypeOption(value).Name;

    private static string ResolveCashTypeDescription(byte value) =>
        SettingsTypeCatalog.ResolveCashTypeOption(value).Description;


    private static IReadOnlyCollection<SettingsTypeOptionDto> MergeTypeOptions(
        IReadOnlyCollection<SettingsTypeOptionDto> defaultOptions,
        IEnumerable<byte> configuredValues,
        Func<byte, SettingsTypeOptionDto> resolveOption) =>
        defaultOptions
            .Select(item => item.Value)
            .Concat(configuredValues)
            .Distinct()
            .OrderBy(item => item)
            .Select(resolveOption)
            .ToArray();

    private static string? ResolveMessageStateName(int? state) =>
        state switch
        {
            0 => "1071 bulundu",
            1 => "1071 bulunmadi",
            _ => null
        };

    private static string GenerateNumericPassword()
    {
        Span<char> chars = stackalloc char[6];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = (char)('0' + RandomNumberGenerator.GetInt32(0, 10));
        }

        return new string(chars);
    }

    private async Task<T> ExecuteFurpaTransactionAsync<T>(
        IsolationLevel isolationLevel,
        Func<Task<T>> operation,
        CancellationToken cancellationToken)
    {
        var executionStrategy = furpaDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            furpaDbContext.ChangeTracker.Clear();
            await using var transaction = await furpaDbContext.Database.BeginTransactionAsync(
                isolationLevel,
                cancellationToken);

            var result = await operation();
            await transaction.CommitAsync(cancellationToken);
            return result;
        });
    }

    private async Task SynchronizeCashierDefinitionAsync(
        CashierEntity cashier,
        CancellationToken cancellationToken)
    {
        var definition = await furpaDbContext.CashierDefinitions
            .FirstOrDefaultAsync(item => item.CashierId == cashier.CashierId, cancellationToken);
        var (firstName, lastName) = SplitCashierName(cashier.CashierName);

        if (definition is null)
        {
            definition = new CashierDefinitionEntity
            {
                CashierId = cashier.CashierId,
                Address = string.Empty,
                Phone = string.Empty
            };
            await furpaDbContext.CashierDefinitions.AddAsync(definition, cancellationToken);
        }

        definition.CreatedByUser = cashier.CreateUser.ToString(CultureInfo.InvariantCulture);
        definition.CreatedAt = cashier.CreateDate;
        definition.UpdatedByUser = cashier.UpdateUser.ToString(CultureInfo.InvariantCulture);
        definition.UpdatedAt = cashier.UpdateDate;
        definition.CashierCode = cashier.CashierCode.ToString(CultureInfo.InvariantCulture);
        definition.FirstName = firstName;
        definition.LastName = lastName;
        definition.Password = cashier.CashierPassword;
        definition.Authorization = cashier.CashierAuthorization;
        definition.IsActive = cashier.CashierState;
    }

    private static (string FirstName, string LastName) SplitCashierName(string cashierName)
    {
        var normalizedName = cashierName.Trim();
        var lastSpaceIndex = normalizedName.LastIndexOf(' ');

        return lastSpaceIndex > 0
            ? (normalizedName[..lastSpaceIndex].Trim(), normalizedName[(lastSpaceIndex + 1)..].Trim())
            : (normalizedName, string.Empty);
    }

    private sealed record DeviceStatusSource(
        int BranchNo,
        int DeviceTypeId,
        string DeviceTypeName,
        string IpAddress,
        string Description);

    private sealed record NormalizedTerminalRequest(
        string TerminalNo,
        string Bank,
        string TerminalId,
        string MerchantNo,
        int? PaymentTypeNo);

    private sealed record TerminalBankCatalogItem(
        string PaymentName,
        int PaymentTypeNo,
        string AccountCode);
}
