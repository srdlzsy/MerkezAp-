namespace FurpaMerkezApi.Infrastructure.Modules.OperasyonIslemleri.AxataDepoOperasyonlari;

internal static class AxataFillRateQuery
{
    // GROUPING SETS produces the summary, store and SKU aggregates from the same order-line relation.
    internal const string Sql = """
        ;WITH OrderLines AS (
          SELECT sd.SDSIRK,sd.SDSIPN,sd.SDKALN,sm.SMBAYK,sd.SDSTKD,sd.SDMIKI,
            CASE WHEN COALESCE(SUM(d.SDGMIK),0)>sd.SDMIKI THEN sd.SDMIKI ELSE COALESCE(SUM(d.SDGMIK),0) END FulfilledQty
          FROM dbo.SIPMASTER sm
          INNER JOIN dbo.SIPDETAIL sd ON sd.SDSIRK=sm.SMSIRK AND sd.SDSIPN=sm.SMSIPN
          LEFT JOIN dbo.SEVK_LINK l ON l.SDLSKOD=sd.SDSIRK AND l.SDLSIPN=sd.SDSIPN AND l.SDLKALN=sd.SDKALN
          LEFT JOIN dbo.SEVK_DETAIL d ON d.SDSKOD=l.SDLSKOD AND d.SDSYIL=l.SDLSYIL AND d.SDSNO=l.SDLSNO AND d.SDSRNO=l.SDLSIRA
          WHERE sm.SMSIRK=@company AND sm.SMDAGK=@warehouse AND sm.SM_ISCANCEL=0 AND sm.SMSPST<>9
            AND sm.SMCRDT BETWEEN @startDate AND @endDate AND (@store IS NULL OR sm.SMBAYK=@store)
          GROUP BY sd.SDSIRK,sd.SDSIPN,sd.SDKALN,sm.SMBAYK,sd.SDSTKD,sd.SDMIKI
        ), Totals AS (
          SELECT SDSIRK,
            CASE WHEN GROUPING(SMBAYK)=0 THEN 'Store' WHEN GROUPING(SDSTKD)=0 THEN 'Sku' ELSE 'Summary' END Kind,
            CASE WHEN GROUPING(SMBAYK)=0 THEN SMBAYK ELSE SDSTKD END Code,
            COUNT(DISTINCT SDSIPN) OrderCount,COUNT(1) LineCount,
            COALESCE(SUM(CASE WHEN FulfilledQty>=SDMIKI THEN 1 ELSE 0 END),0) FullLines,
            COALESCE(SUM(CASE WHEN FulfilledQty>0 AND FulfilledQty<SDMIKI THEN 1 ELSE 0 END),0) PartialLines,
            COALESCE(SUM(CASE WHEN FulfilledQty=0 THEN 1 ELSE 0 END),0) EmptyLines,
            COALESCE(SUM(SDMIKI),0) OrderedQty,COALESCE(SUM(FulfilledQty),0) FulfilledQty,
            COALESCE(SUM(SDMIKI-FulfilledQty),0) MissingQty
          FROM OrderLines GROUP BY GROUPING SETS((),(SDSIRK,SMBAYK),(SDSIRK,SDSTKD))
        ), Ranked AS (
          SELECT *,ROW_NUMBER() OVER(PARTITION BY Kind ORDER BY MissingQty DESC,Code) Position
          FROM Totals WHERE Kind<>'Sku' OR MissingQty>0
        )
        SELECT a.Kind,a.Code,CASE WHEN a.Kind='Store' THEN f.CMMUNV ELSE sku.MAMADA END Name,
          a.OrderCount,a.LineCount,a.FullLines,a.PartialLines,a.EmptyLines,a.OrderedQty,a.FulfilledQty,a.MissingQty
        FROM Ranked a
        LEFT JOIN dbo.FIRMASTER f ON a.Kind='Store' AND f.CMSKOD=a.SDSIRK AND f.CMMKOD=a.Code
        LEFT JOIN dbo.SKUMASTER sku ON a.Kind='Sku' AND sku.MSIRKD=a.SDSIRK AND sku.MAMAUA=a.Code
        WHERE a.Kind='Summary' OR a.Position<=@take
        ORDER BY a.Kind,a.Position;
        """;
}
