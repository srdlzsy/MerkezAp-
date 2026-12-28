namespace FurpaMerkezApi.WebApi.Logging;

public sealed class FileLoggingOptions
{
    public bool Enabled { get; init; } = true;

    public string BasePath { get; init; } = "logs";

    public string InformationFilePrefix { get; init; } = "information";

    public string WarningFilePrefix { get; init; } = "warnings";

    public string ErrorFilePrefix { get; init; } = "errors";

    public LogLevel MinimumLevel { get; init; } = LogLevel.Information;

    public int FastReadThresholdMs { get; init; }
    public bool UseBackgroundWriter { get; init; }
    public bool MaintenanceEnabled { get; init; }
    public int InformationRetentionDays { get; init; } = 7;
    public int WarningRetentionDays { get; init; } = 14;
    public int ErrorRetentionDays { get; init; } = 30;
    public int MaxFileSizeMb { get; init; } = 50;
    public int MaxFolderSizeMb { get; init; } = 2048;
    public bool CompressOldFiles { get; init; } = true;
    public int DiskWarningPercent { get; init; } = 80;

    internal string ResolveRoot(IHostEnvironment environment) =>
        Path.GetFullPath(BasePath, environment.ContentRootPath);
}
