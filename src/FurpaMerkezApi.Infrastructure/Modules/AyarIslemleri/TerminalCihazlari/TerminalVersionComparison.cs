using System.Text.RegularExpressions;

namespace FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.TerminalCihazlari;

internal sealed partial class TerminalVersionComparison(TerminalVersionManifest? manifest)
{
    private const int AbiBuildOffset = 1000;
    private readonly AppVersion? current = Parse(manifest?.Version);
    private readonly int? currentBuild = manifest?.BuildNumber is > 0 ? manifest.BuildNumber : null;

    internal bool CanCompare => current is not null || currentBuild.HasValue;

    internal bool? IsCurrent(string appVersion, int buildNumber)
    {
        if (current is not null && Parse(appVersion) is { } installed)
        {
            var order = installed.Number.CompareTo(current.Number);
            if (order == 0) order = ComparePrerelease(installed.Prerelease, current.Prerelease);
            if (order != 0) return order > 0;

            // Universal and split APKs of one release can report e.g. 2120 and 4120.
            if (currentBuild is not int target || buildNumber <= 0) return true;
            return buildNumber % AbiBuildOffset >= target % AbiBuildOffset;
        }

        // Legacy builds are ordered only within a single APK range.
        if (currentBuild is int build && buildNumber > 0 && buildNumber / AbiBuildOffset == build / AbiBuildOffset)
            return buildNumber >= build;

        return null;
    }

    internal int? CountOutdated(IEnumerable<bool?> statuses)
    {
        if (!CanCompare) return null;
        var any = false;
        var known = false;
        var outdated = 0;
        foreach (var status in statuses)
        {
            any = true;
            known |= status.HasValue;
            if (status == false) outdated++;
        }
        return any && !known ? null : outdated;
    }

    private static AppVersion? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var match = VersionPattern().Match(value.Trim());
        if (!match.Success || !Version.TryParse(match.Groups[1].Value, out var number)) return null;
        return new AppVersion(number, match.Groups[2].Value);
    }

    [GeneratedRegex(@"\A[vV]?([0-9]+(?:\.[0-9]+){1,3})(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z")]
    private static partial Regex VersionPattern();

    private static int ComparePrerelease(string left, string right)
    {
        if (left == right) return 0;
        if (left.Length == 0) return 1;
        if (right.Length == 0) return -1;

        var a = left.Split('.');
        var b = right.Split('.');
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            var aNumeric = a[i].All(char.IsAsciiDigit);
            var bNumeric = b[i].All(char.IsAsciiDigit);
            if (aNumeric != bNumeric) return aNumeric ? -1 : 1;
            if (aNumeric && a[i].Length != b[i].Length) return a[i].Length.CompareTo(b[i].Length);
            var order = string.CompareOrdinal(a[i], b[i]);
            if (order != 0) return order;
        }
        return a.Length.CompareTo(b.Length);
    }

    private sealed record AppVersion(Version Number, string Prerelease);
}
