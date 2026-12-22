namespace FurpaMerkezApi.Infrastructure.Modules.OperasyonIslemleri.AxataDepoOperasyonlari;

internal static class AxataWarehouseDocumentQuery
{
    private const string Orders = """
        SELECT 'Order' DocumentType,CONCAT('Order:',LTRIM(RTRIM(sm.SMSIPN))) DocumentKey,
          RTRIM(sm.SMSIPN) DocumentNo,sm.SMHARK MovementType,CONVERT(int,sm.SMCRDT) DateValue,
          sm.SMDAGK SourceCode,N'Merkez depo' SourceName,sm.SMBAYK TargetCode,f.CMMUNV TargetName,
          CONVERT(int,sm.SMSPST) Status,
          CASE WHEN sm.SMSPST IN(4,9) THEN 'Completed' WHEN sm.SMSPST=0 THEN 'Pending' ELSE 'Processing' END FlowState,
          CAST(0 AS bit) IsInTransit,CAST(NULL AS nvarchar(100)) VehiclePlate,
          CAST(NULL AS decimal(18,0)) ShipmentYear,CAST(NULL AS decimal(18,0)) ShipmentNo
        FROM dbo.SIPMASTER sm
        LEFT JOIN dbo.FIRMASTER f ON f.CMSKOD=sm.SMSIRK AND f.CMMKOD=sm.SMBAYK
        WHERE sm.SMSIRK=@company AND sm.SMDAGK=@warehouse AND sm.SMCRDT BETWEEN @startDate AND @endDate
        """;

    private const string Shipments = """
        SELECT 'Shipment',CONCAT('Shipment:',CONVERT(int,m.SMSYIL),'/',CONVERT(int,m.SMSNO)),
          CONCAT(CONVERT(int,m.SMSYIL),'/',CONVERT(int,m.SMSNO)),m.SMHKOD,CONVERT(int,m.SMYSTR),
          m.SMAKOD,src.CMMUNV,m.SMBKOD,dst.CMMUNV,CONVERT(int,m.SMSTAT),
          CASE WHEN m.SMSTAT=6 THEN 'Completed' WHEN m.SMSTAT=4 THEN 'Processing' ELSE 'Pending' END,
          CONVERT(bit,CASE WHEN COALESCE(LTRIM(RTRIM(m.SMAKOD)),'')<>@warehouse
            AND LTRIM(RTRIM(m.SMBKOD))=@warehouse AND m.SMSTAT<>6 THEN 1 ELSE 0 END),
          m.SMAPLK,m.SMSYIL,m.SMSNO
        FROM dbo.SEVK_MASTER m
        LEFT JOIN dbo.FIRMASTER src ON src.CMSKOD=m.SMSKOD AND src.CMMKOD=m.SMAKOD
        LEFT JOIN dbo.FIRMASTER dst ON dst.CMSKOD=m.SMSKOD AND dst.CMMKOD=m.SMBKOD
        WHERE m.SMSKOD=@company AND (m.SMAKOD=@warehouse OR m.SMBKOD=@warehouse)
          AND m.SMYSTR BETWEEN @startDate AND @endDate
        """;

    private const string Receivings = """
        SELECT 'Receiving',CONCAT('Receiving:',m.id),RTRIM(m.CMSIPN),m.CMHKOD,
          CONVERT(int,CASE WHEN m.CMIRST BETWEEN @startDate AND @endDate THEN m.CMIRST ELSE m.CMTEST END),
          m.CMFIRM,f.CMMUNV,m.CMDEPO,N'Merkez depo',CONVERT(int,m.CMSTAT),
          CASE WHEN m.CMSTAT=4 THEN 'Completed' WHEN m.CMSTAT=0 THEN 'Pending' ELSE 'Processing' END,
          CAST(0 AS bit),m.CMIRSN,NULL,NULL
        FROM dbo.GSIPMST m
        LEFT JOIN dbo.FIRMASTER f ON f.CMSKOD=m.CMSIRK AND f.CMMKOD=m.CMFIRM
        WHERE m.CMSIRK=@company AND m.CMDEPO=@warehouse
          AND (m.CMIRST BETWEEN @startDate AND @endDate OR m.CMTEST BETWEEN @startDate AND @endDate)
        """;

    internal static string Build(string? documentType)
    {
        var branches = new List<string>();
        if (documentType is null or "Order") branches.Add(Orders);
        if (documentType is null or "Shipment") branches.Add(Shipments);
        if (documentType is null or "Receiving") branches.Add(Receivings);
        if (branches.Count == 0) throw new ArgumentException("Unknown AXATA document type.", nameof(documentType));
        var source = string.Join("\nUNION ALL\n", branches);
        var cte = $$"""
            ;WITH Documents (DocumentType,DocumentKey,DocumentNo,MovementType,DateValue,
              SourceCode,SourceName,TargetCode,TargetName,Status,FlowState,IsInTransit,VehiclePlate,ShipmentYear,ShipmentNo)
            AS ({{source}}), Filtered AS (
              SELECT * FROM Documents
              WHERE (@documentType IS NULL OR DocumentType=@documentType)
                AND (@movement IS NULL OR MovementType COLLATE Latin1_General_100_CI_AS=@movement)
                AND (@status IS NULL OR @status='all'
                  OR (@status='pending' AND FlowState='Pending')
                  OR (@status='processing' AND FlowState='Processing')
                  OR (@status='completed' AND FlowState='Completed')
                  OR (@status='in-transit' AND IsInTransit=1)
                  OR (@status='action-required' AND FlowState='ActionRequired')
                  OR CONVERT(varchar(20),Status)=@status)
                AND (@search IS NULL
                  OR CHARINDEX(@search,DocumentNo COLLATE Latin1_General_100_CI_AS)>0
                  OR CHARINDEX(@search,DocumentKey COLLATE Latin1_General_100_CI_AS)>0
                  OR CHARINDEX(@search,SourceCode COLLATE Latin1_General_100_CI_AS)>0
                  OR CHARINDEX(@search,SourceName COLLATE Latin1_General_100_CI_AS)>0
                  OR CHARINDEX(@search,TargetCode COLLATE Latin1_General_100_CI_AS)>0
                  OR CHARINDEX(@search,TargetName COLLATE Latin1_General_100_CI_AS)>0
                  OR CHARINDEX(@search,VehiclePlate COLLATE Latin1_General_100_CI_AS)>0)
            )
            """;
        // Count headers only; aggregate detail quantities only for the selected page.
        return cte + "SELECT COUNT(1) FROM Filtered;\n" + cte + """
            , Page AS (
              SELECT * FROM Filtered ORDER BY DateValue DESC,DocumentKey COLLATE Latin1_General_100_BIN2 DESC
              OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY
            )
            SELECT p.DocumentType,p.DocumentKey,p.DocumentNo,p.MovementType,p.DateValue,
              p.SourceCode,p.SourceName,p.TargetCode,p.TargetName,p.Status,p.FlowState,p.IsInTransit,p.VehiclePlate,
              CASE p.DocumentType WHEN 'Order' THEN o.LineCount WHEN 'Shipment' THEN s.LineCount ELSE r.LineCount END,
              CASE p.DocumentType WHEN 'Order' THEN o.Quantity WHEN 'Shipment' THEN s.Quantity ELSE r.Quantity END
            FROM Page p
            OUTER APPLY (
              SELECT COUNT(d.SDKALN) LineCount,COALESCE(SUM(d.SDMIKI),0) Quantity FROM dbo.SIPDETAIL d
              WHERE p.DocumentType='Order' AND d.SDSIRK=@company AND d.SDSIPN=p.DocumentNo
            ) o
            OUTER APPLY (
              SELECT COUNT(d.SDSRNO) LineCount,COALESCE(SUM(d.SDGMIK),0) Quantity FROM dbo.SEVK_DETAIL d
              WHERE p.DocumentType='Shipment' AND d.SDSKOD=@company AND d.SDSYIL=p.ShipmentYear AND d.SDSNO=p.ShipmentNo
            ) s
            OUTER APPLY (
              SELECT COUNT(g.CSID) LineCount,COALESCE(SUM(CASE WHEN g.CSAMIK>0 THEN g.CSAMIK ELSE g.CSSIPMIK END),0) Quantity
              FROM dbo.GSIPMASTER g WHERE p.DocumentType='Receiving'
                AND g.CSSKOD=@company AND g.CSHARK=p.MovementType AND g.CSBNUM=p.DocumentNo
            ) r
            ORDER BY p.DateValue DESC,p.DocumentKey COLLATE Latin1_General_100_BIN2 DESC;
            """;
    }
}
