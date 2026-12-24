using System.Text.Json;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa.Models;
using Microsoft.EntityFrameworkCore;

namespace FurpaMerkezApi.Infrastructure.Modules.RaporIslemleri.SatisAnalizleri;

internal sealed record SalesAnalysisCatalog(
    IReadOnlyCollection<SalesAnalysisCatalog.PaymentType> PaymentTypes,
    IReadOnlyCollection<SalesAnalysisCatalog.Terminal> Terminals)
{
    internal const string Sql = """
        WITH ReportPaymentTypes AS (
            SELECT * FROM OPENJSON(@reportPaymentTypes) WITH (
                PaymentTypeNo int, PaymentName nvarchar(100),
                PaymentGenus int, AccountCode nvarchar(20)
            )
        ), ReportCashRegisterDetails AS (
            SELECT * FROM OPENJSON(@reportTerminals) WITH (
                BranchNo int, CashNo int, PaymentTypeNo int, Bank nvarchar(100),
                CashRegisterNo nvarchar(40), TerminalId nvarchar(40), MerchantNo nvarchar(40)
            )
        )

        """;

    internal string PaymentTypesJson => JsonSerializer.Serialize(PaymentTypes);
    internal string TerminalsJson => JsonSerializer.Serialize(Terminals);

    internal static async Task<SalesAnalysisCatalog> LoadAsync(
        FurpaDbContext context,
        bool includeTerminals,
        CancellationToken cancellationToken)
    {
        var paymentTypes = await context.PaymentTypes.AsNoTracking()
            .Select(item => new PaymentType(
                item.PaymentTypeNo, item.PaymentName ?? string.Empty,
                item.PaymentGenus, item.AccountCode ?? string.Empty))
            .ToArrayAsync(cancellationToken);

        if (!includeTerminals)
        {
            return new SalesAnalysisCatalog(paymentTypes, []);
        }

        var details = await context.CashRegisterDetails.AsNoTracking().ToArrayAsync(cancellationToken);
        var owners = await context.CashRegistryDetails.AsNoTracking().ToArrayAsync(cancellationToken);
        return new SalesAnalysisCatalog(paymentTypes, ResolveTerminals(paymentTypes, details, owners));
    }

    internal static Terminal[] ResolveTerminals(
        IReadOnlyCollection<PaymentType> paymentTypes,
        IEnumerable<CashRegisterDetailEntity> details,
        IReadOnlyCollection<CashRegistryDetailEntity> owners)
    {
        var paymentsByNumber = paymentTypes.ToDictionary(item => item.PaymentTypeNo);
        var terminals = new List<Terminal>();
        foreach (var detail in details)
        {
            var registerNo = detail.CashRegisterNo?.Trim() ?? string.Empty;
            var bank = detail.Bank ?? string.Empty;
            if (detail.PaymentTypeNo is { } paymentTypeNo)
            {
                if (!paymentsByNumber.TryGetValue(paymentTypeNo, out var payment))
                {
                    continue;
                }

                bank = payment.PaymentName;
            }

            // A physical cash number alone cannot establish ownership when branches reuse it.
            var matches = owners.Where(owner =>
                    (!detail.CashNo.HasValue || owner.CashRegisterNo == detail.CashNo.Value) &&
                    (string.IsNullOrWhiteSpace(owner.CashFinanceNumber)
                        ? detail.CashNo.HasValue
                        : string.Equals(owner.CashFinanceNumber.Trim(), registerNo, StringComparison.OrdinalIgnoreCase)))
                .Select(owner => (owner.BranchNo, CashNo: owner.CashRegisterNo))
                .Distinct()
                .ToArray();

            if (matches.Length != 1)
            {
                continue;
            }

            terminals.Add(new Terminal(
                matches[0].BranchNo, matches[0].CashNo, detail.PaymentTypeNo, bank,
                registerNo, detail.TerminalId?.Trim() ?? string.Empty,
                detail.MerchantNo?.Trim() ?? string.Empty));
        }

        return terminals.Distinct().ToArray();
    }

    internal sealed record PaymentType(int PaymentTypeNo, string PaymentName, int PaymentGenus, string AccountCode);
    internal sealed record Terminal(
        int BranchNo, int CashNo, int? PaymentTypeNo, string Bank,
        string CashRegisterNo, string TerminalId, string MerchantNo);
}
