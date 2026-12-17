using System;
using System.Linq;

namespace SUSModder.ViewModels;

internal static class GameVersionText
{
        internal static string? NormalizeVersion(string? version)
        {
            if (string.IsNullOrWhiteSpace(version))
                return null;

            var value = version.Trim();
            return value.Equals("unknown", StringComparison.OrdinalIgnoreCase) ||
                   value.Equals("nieznana", StringComparison.OrdinalIgnoreCase) ||
                   value.Equals("latest", StringComparison.OrdinalIgnoreCase)
                ? null
                : value;
        }

        internal static bool SameVersion(string? left, string? right)
        {
            var normalizedLeft = NormalizeVersion(left)?.TrimStart('v', 'V');
            var normalizedRight = NormalizeVersion(right)?.TrimStart('v', 'V');
            return normalizedLeft != null && normalizedRight != null &&
                   string.Equals(normalizedLeft, normalizedRight, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Tylko do porównania: ta sama wersja gry zapisana kropkami albo myślnikami jest równa.
        /// Zapis z mieszanymi separatorami (np. "2026.11-20") jest niejednoznaczny → zwraca null.
        /// </summary>
        internal static string? NormalizeGameVersion(string? version)
        {
            var value = NormalizeVersion(version);
            if (value == null || value.Length > 50 ||
                value.IndexOfAny(['/', '\\', '?', '#']) >= 0 ||
                value.Any(char.IsControl))
                return null;

            var separator = value.Contains('.') ? '.' : '-';
            if ((separator == '.' && value.Contains('-')) || (separator == '-' && value.Contains('.')))
                return null;

            var parts = value.Split(separator, StringSplitOptions.None);
            if (parts.Length is < 2 or > 4 ||
                parts[0].Length != 4 ||
                parts.Any(part => part.Length == 0 || part.Any(character => !char.IsAsciiDigit(character))) ||
                !int.TryParse(parts[0], out var year) || year is < 1 or > 9999 ||
                !int.TryParse(parts[1], out var month) || month is < 1 or > 12)
                return null;

            if (parts.Length >= 3 &&
                (!int.TryParse(parts[2], out var day) || day is < 1 || day > DateTime.DaysInMonth(year, month)))
                return null;

            return value;
        }

        internal static bool SameGameVersion(string? left, string? right)
        {
            var normalizedLeft = NormalizeGameVersion(left);
            var normalizedRight = NormalizeGameVersion(right);
            if (normalizedLeft == null || normalizedRight == null)
                return false;

            static string Canonical(string value)
            {
                var parts = value.Split(['.', '-'], StringSplitOptions.None).Select(part =>
                {
                    var normalized = part.TrimStart('0');
                    return normalized.Length == 0 ? "0" : normalized;
                });
                return string.Join('.', parts);
            }

            return string.Equals(Canonical(normalizedLeft), Canonical(normalizedRight), StringComparison.Ordinal);
        }

}
