namespace FurpaMerkezApi.Infrastructure.Modules.Common;

internal static class CompanyProductCompatibilitySql
{
    internal static bool ShouldIncludePurchaseHistory(
        string? operationType,
        string? supplierCode)
    {
        if (string.IsNullOrWhiteSpace(supplierCode))
        {
            return false;
        }

        return operationType?.Trim().ToLowerInvariant() is
            "return" or "iade" or "iadeler" or "firma-iadeleri" or "giden-depo-iadeleri";
    }

    internal static string BuildMatchPredicate(
        string stockAlias,
        string customerParameter,
        string warehouseParameter,
        bool includePurchaseHistory,
        bool useNoLock)
    {
        var readHint = useNoLock ? " WITH (NOLOCK)" : string.Empty;
        var purchaseHistoryPredicate = includePurchaseHistory
            ? $$"""
                OR
                (
                    {{customerParameter}} IS NOT NULL
                    AND EXISTS
                    (
                        SELECT 1
                        FROM dbo.STOK_HAREKETLERI AS purchaseMovement{{readHint}}
                        WHERE purchaseMovement.sth_stok_kod = {{stockAlias}}.sto_kod
                          AND purchaseMovement.sth_cari_kodu = {{customerParameter}}
                          AND purchaseMovement.sth_cari_cinsi = 0
                          AND purchaseMovement.sth_tip = 0
                          AND purchaseMovement.sth_cins IN (0, 16)
                          AND purchaseMovement.sth_evraktip IN (3, 13)
                          AND purchaseMovement.sth_normal_iade = 0
                          AND ISNULL(purchaseMovement.sth_iptal, 0) = 0
                          AND purchaseMovement.sth_miktar > 0
                          AND purchaseMovement.sth_tarih < DATEADD(DAY, 1, CONVERT(date, GETDATE()))
                    )
                )
                """
            : string.Empty;

        return $$"""
            (
                (
                    {{customerParameter}} IS NOT NULL
                    AND
                    (
                        LTRIM(RTRIM(ISNULL({{stockAlias}}.sto_sat_cari_kod, N''))) = {{customerParameter}}
                        OR EXISTS
                        (
                            SELECT 1
                            FROM dbo.STOK_DEPO_DETAYLARI AS supplierWarehouse{{readHint}}
                            WHERE supplierWarehouse.sdp_depo_kod = {{stockAlias}}.sto_kod
                              AND supplierWarehouse.sdp_depo_no = {{warehouseParameter}}
                              AND LTRIM(RTRIM(ISNULL(supplierWarehouse.sdp_sat_cari_kod, N''))) = {{customerParameter}}
                        )
                    )
                )
                OR EXISTS
                (
                    SELECT 1
                    FROM dbo.SATINALMA_SARTLARI AS purchaseTerm{{readHint}}
                    WHERE purchaseTerm.sas_stok_kod = {{stockAlias}}.sto_kod
                      AND ({{customerParameter}} IS NULL OR purchaseTerm.sas_cari_kod = {{customerParameter}})
                      AND ISNULL(purchaseTerm.sas_iptal, 0) = 0
                      AND (purchaseTerm.sas_depo_no IS NULL OR purchaseTerm.sas_depo_no IN (0, {{warehouseParameter}}))
                      AND (purchaseTerm.sas_basla_tarih IS NULL OR purchaseTerm.sas_basla_tarih <= GETDATE())
                      AND
                      (
                          purchaseTerm.sas_bitis_tarih IS NULL
                          OR purchaseTerm.sas_bitis_tarih <= CONVERT(date, '19000101', 112)
                          OR purchaseTerm.sas_bitis_tarih >= CONVERT(date, GETDATE())
                      )
                )
                {{purchaseHistoryPredicate}}
            )
            """;
    }
}
