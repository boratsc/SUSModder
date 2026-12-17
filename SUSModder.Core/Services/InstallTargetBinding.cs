namespace SUSModder.Core.Services;

/// <summary>
/// Wiązanie katalogu, który <see cref="ModInstallTransaction"/> zwalidował, zbackupował i opróżnił,
/// z katalogiem, który instalator policyje własnoręcznie (globalny <c>PathSettings.ModsInstallPath</c>
/// plus <c>modConfig.InstallPath</c>/<c>ModName</c>). Oba są liczone w różnych chwilach i z różnych
/// stanów, więc przy rozjechaniu instalator skasowałby katalog, którego transakcja nigdy nie widziała
/// — stąd obowiązkowa weryfikacja przed każdym <c>Directory.Delete</c> po stronie instalatora.
/// </summary>
internal static class InstallTargetBinding
{
    /// <summary>Zezwolenie na operacje na katalogu policzonym przez instalator.</summary>
    internal enum TargetAction
    {
        /// <summary>Brak wiązania z transakcją — dzisiejsze zachowanie: kasuj istniejący katalog i twórz nowy.</summary>
        Unbound,

        /// <summary>Liczony katalog to nie ten, który przygotowała transakcja — nie wolno nic kasować ani tworzyć.</summary>
        Refuse,

        /// <summary>To ten sam katalog — transakcja już go opróżniła, więc instalator nie kasuje powtórnie.</summary>
        UsePrepared
    }

    /// <summary>
    /// Jedna implementacja normalizacji ścieżek dla całego kodu instalatora: pełna ścieżka bez końcowego
    /// separatora, porównanie <see cref="StringComparison.OrdinalIgnoreCase"/>. Ścieżki, której nie da się
    /// znormalizować, nigdy nie uznajemy za zgodne (fail closed).
    /// </summary>
    internal static bool Matches(string computedPath, string? preparedTarget)
    {
        if (string.IsNullOrWhiteSpace(computedPath) || string.IsNullOrWhiteSpace(preparedTarget))
            return false;

        try
        {
            return string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(computedPath)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(preparedTarget!)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Decyzja przed usunięciem katalogu liczonego przez instalator. Puste wiązanie oznacza instalację
    /// bez transakcji (np. pierwsza instalacja, modpack) i zachowanie bez zmian.
    /// </summary>
    internal static TargetAction Decide(string? preparedTarget, string computedPath)
    {
        if (string.IsNullOrWhiteSpace(preparedTarget))
            return TargetAction.Unbound;

        return Matches(computedPath, preparedTarget) ? TargetAction.UsePrepared : TargetAction.Refuse;
    }
}
