using System;
using System.Linq;

namespace SUSModder.Core.Utilities;

internal static class VersionComparison
{
    internal static bool IsNewer(string? candidate, string? baseline)
    {
        if (!TryParse(candidate, out var candidateParts, out var candidatePre, out var candidateSuffix) ||
            !TryParse(baseline, out var baselineParts, out var baselinePre, out var baselineSuffix))
            return false;

        for (var i = 0; i < Math.Max(candidateParts.Length, baselineParts.Length); i++)
        {
            var comparison = CompareNumbers(i < candidateParts.Length ? candidateParts[i] : "0",
                i < baselineParts.Length ? baselineParts[i] : "0");
            if (comparison != 0)
                return comparison > 0;
        }

        // Suffixes like 3b may be hotfixes or prereleases; equal numeric versions have no safe ordering.
        if (candidateSuffix || baselineSuffix)
            return false;

        if (candidatePre == null || baselinePre == null)
            return candidatePre == null && baselinePre != null;

        for (var i = 0; i < Math.Min(candidatePre.Length, baselinePre.Length); i++)
        {
            var leftNumeric = candidatePre[i].All(IsDigit);
            var rightNumeric = baselinePre[i].All(IsDigit);
            var comparison = leftNumeric && rightNumeric
                ? CompareNumbers(candidatePre[i], baselinePre[i])
                : leftNumeric != rightNumeric
                    ? (leftNumeric ? -1 : 1)
                    : string.Compare(candidatePre[i], baselinePre[i], StringComparison.OrdinalIgnoreCase);
            if (comparison != 0)
                return comparison > 0;
        }
        return candidatePre.Length > baselinePre.Length;
    }

    private static bool TryParse(string? value, out string[] parts, out string[]? prerelease, out bool attachedSuffix)
    {
        parts = Array.Empty<string>();
        prerelease = null;
        attachedSuffix = false;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var version = value.Trim();
        if (version[0] is 'v' or 'V')
            version = version[1..];

        var metadataIndex = version.IndexOf('+');
        if (metadataIndex >= 0)
        {
            if (!ValidIdentifiers(version[(metadataIndex + 1)..]))
                return false;
            version = version[..metadataIndex];
        }

        var prereleaseIndex = version.IndexOf('-');
        if (prereleaseIndex >= 0)
        {
            var suffix = version[(prereleaseIndex + 1)..];
            if (!ValidIdentifiers(suffix))
                return false;
            prerelease = suffix.Split('.');
            version = version[..prereleaseIndex];
        }

        parts = version.Split('.');
        if (parts.Length < 2 || parts.Any(part => part.Length == 0))
            return false;

        var last = parts[^1];
        var digitCount = 0;
        while (digitCount < last.Length && IsDigit(last[digitCount]))
            digitCount++;
        if (digitCount > 0 && digitCount < last.Length
            && (last[digitCount] is >= 'a' and <= 'z' or >= 'A' and <= 'Z')
            && last[digitCount..].All(c => IsDigit(c) || c is >= 'a' and <= 'z' or >= 'A' and <= 'Z'))
        {
            attachedSuffix = true;
            parts[^1] = last[..digitCount];
        }

        return parts.All(part => part.All(IsDigit));
    }

    private static bool ValidIdentifiers(string value) => value.Split('.').All(part =>
        part.Length > 0 && part.All(c => IsDigit(c) || c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or '-'));

    private static bool IsDigit(char c) => c is >= '0' and <= '9';

    private static int CompareNumbers(string left, string right)
    {
        left = left.TrimStart('0');
        right = right.TrimStart('0');
        var lengthComparison = left.Length.CompareTo(right.Length);
        return lengthComparison != 0 ? lengthComparison : string.CompareOrdinal(left, right);
    }
}
