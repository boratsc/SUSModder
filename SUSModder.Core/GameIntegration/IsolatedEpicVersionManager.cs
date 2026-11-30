using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.GameIntegration;

/// <summary>Izolowana instalacja przypiętej gry Epic — punkt styku naprawy (fake w testach, manager produkcyjny).</summary>
internal interface IIsolatedEpicGameInstaller
{
    /// <summary>Katalog konfiguracji legendary, na którym wykonuje operacje (musi być konfiguracją naprawy).</summary>
    string LegendaryConfigDirectory { get; }

    string? LastFailureCode { get; }

    /// <summary>true tylko przy pełnym sukcesie; false/null = porażka z kodem w <see cref="LastFailureCode"/>.</summary>
    Task<bool?> InstallIsolatedPinnedGameAsync(
        string amongVersion,
        string targetInstallPath,
        string isolatedConfigDirectory,
        CancellationToken ct = default);
}

/// <summary>
/// EpicVersionManager, który izolowaną instalację przypiętej gry wykonuje na WŁASNEJ konfiguracji legendary
/// (<c>LEGENDARY_CONFIG_PATH</c> w otoczeniu procesu), żeby nie odwołać ani nie zmienić instalacji
/// zarejestrowanej w konfiguracji użytkownika. Używany wyłącznie przez naprawę modpacków.
/// </summary>
/// <remarks>
/// Sesji Epic nie przenosimy: świeża konfiguracja nie ma poświadczeń, a naprawa nie ma interaktywnego
/// logowania. Brak bezpiecznej konfiguracji procesu (wykryteny z góry) kończy operację kodem
/// <see cref="DownloadVerificationCodes.IsolatedSessionMissing"/> bez uruchamiania legendary.
/// </remarks>
internal sealed class IsolatedEpicVersionManager : EpicVersionManager, IIsolatedEpicGameInstaller
{
    private readonly string _processConfigDirectory;
    private readonly LegendaryConfigCommandRunner? _configCommandRunner;
    private readonly IDiagnosticsOutput? _diagnostics;

    /// <summary>Kod porażki ustalony już przy tworzeniu (np. kopia sesji do konfiguracji operacji nie powiodła się).</summary>
    private string? _creationFailureCode;

    public IsolatedEpicVersionManager(
        IDiagnosticsOutput output,
        string manifestDirectory,
        LegendaryCommandRunner commandRunner,
        string legendaryConfigDirectory)
        : base(output, null!, commandRunner, legendaryConfigDirectory, manifestDirectory)
    {
        _processConfigDirectory = legendaryConfigDirectory;
        _diagnostics = output;
    }

    /// <summary>
    /// Ten sam kontrakt, ale runner otrzymuje jawną konfigurację procesu (LEGENDARY_CONFIG_PATH), tak jak
    /// proces uruchamiany produkcyjnie - runner bez konfiguracji nie wie, na czym operuje.
    /// </summary>
    internal IsolatedEpicVersionManager(
        IDiagnosticsOutput output,
        string manifestDirectory,
        LegendaryConfigCommandRunner configCommandRunner,
        string legendaryConfigDirectory)
        : this(
            output,
            manifestDirectory,
            (arguments, timeout, onOutput) => configCommandRunner(
                LegendaryToolPaths.ExecutablePath, arguments, timeout, onOutput, legendaryConfigDirectory),
            legendaryConfigDirectory)
    {
        _configCommandRunner = configCommandRunner;
    }

    /// <summary>
    /// Wariant z powodem porażki znanym już przy tworzeniu (np. nieskopiowana sesja): każda instalacja kończy się
    /// nim, zanim cokolwiek uruchomi legendary.
    /// </summary>
    internal IsolatedEpicVersionManager(
        IDiagnosticsOutput output,
        string manifestDirectory,
        LegendaryConfigCommandRunner configCommandRunner,
        string legendaryConfigDirectory,
        string? creationFailureCode)
        : this(output, manifestDirectory, configCommandRunner, legendaryConfigDirectory)
        => _creationFailureCode = creationFailureCode;

    Task<bool?> IIsolatedEpicGameInstaller.InstallIsolatedPinnedGameAsync(
        string amongVersion,
        string targetInstallPath,
        string isolatedConfigDirectory,
        CancellationToken ct)
        => InstallIsolatedPinnedGameAsync(amongVersion, targetInstallPath, isolatedConfigDirectory, ct);

    internal override Task<bool?> InstallIsolatedPinnedGameAsync(
        string amongVersion,
        string targetInstallPath,
        string isolatedConfigDirectory,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        LastFailureCode = null;

        // Kopia sesji użytkownika do konfiguracji operacji nie powiodła się przy tworzeniu: brak sesji.
        if (_creationFailureCode != null)
        {
            LastFailureCode = _creationFailureCode;
            return Task.FromResult<bool?>(false);
        }

        if (string.IsNullOrWhiteSpace(targetInstallPath) || !Path.IsPathRooted(targetInstallPath) ||
            string.IsNullOrWhiteSpace(isolatedConfigDirectory) || !Path.IsPathRooted(isolatedConfigDirectory))
            return Task.FromResult<bool?>(false);

        // Bezpieczna konfiguracja: nie konfiguracja użytkownika, poświadczenia nie są czytane ani kopiowane.
        string isolated;
        string userConfig;
        try
        {
            isolated = SafeFullPath(isolatedConfigDirectory);
            userConfig = SafeFullPath(LegendaryBaseUrlState.ResolveConfigDirectory());
        }
        catch (Exception)
        {
            return Task.FromResult<bool?>(false);
        }

        // Fail closed: sesja Epic nie może być przeniesiona do izolowanej konfiguracji, a bez niej
        // legendary nie pobierze buildów. Wykryte z góry, żeby nie startować procesu i nie tworzyć stanu.
        if (string.Equals(isolated, userConfig, StringComparison.OrdinalIgnoreCase) ||
            !Directory.Exists(isolated) ||
            !File.Exists(Path.Combine(isolated, "metadata", $"{EpicAppId}.json")))
        {
            // A fresh isolated config has no Epic session. Creating one requires the user's interactive login,
            // which this manager deliberately does not have; list-games cannot authenticate an empty config.
            LastFailureCode = DownloadVerificationCodes.IsolatedSessionMissing;
            return Task.FromResult<bool?>(false);
        }

        // Ten manager działa tylko na WŁASNEJ konfiguracji (tą trafił do procesu legendary). Inny argument mógłby
        // wskazać konfigurację użytkownika albo katalog, który nigdy nie dostał kopii sesji — odmowa.
        if (!PathsEqual(isolated, SafeFullPath(_processConfigDirectory)))
        {
            LastFailureCode = DownloadVerificationCodes.IsolatedConfigMissing;
            return Task.FromResult<bool?>(false);
        }

        // Metadane same nie dowodzą sesji: bez pliku sesji Epic legendary nie pobierze buildów.
        if (!File.Exists(Path.Combine(isolated, "user.json")) &&
            !File.Exists(Path.Combine(isolated, "device_auth.json")))
        {
            LastFailureCode = DownloadVerificationCodes.IsolatedSessionMissing;
            return Task.FromResult<bool?>(false);
        }

        if (!TryFormatExactManifestVersion(amongVersion, out var amongVersionFormatted))
        {
            LastFailureCode = DownloadVerificationCodes.ManifestMissing;
            return Task.FromResult<bool?>(false);
        }

        // Katalog gry musi dać się odciąć: instalacja do wnętrza konfiguracji operacji pisałaby po sesji/konfiguracji.
        bool targetInsideConfig;
        try
        {
            targetInsideConfig = IsSameOrChildPath(isolated, SafeFullPath(targetInstallPath));
        }
        catch (Exception)
        {
            return Task.FromResult<bool?>(false);
        }

        if (targetInsideConfig)
        {
            LastFailureCode = DownloadVerificationCodes.IsolatedConfigMissing;
            return Task.FromResult<bool?>(false);
        }

        return InstallIsolatedCoreAsync(amongVersionFormatted, targetInstallPath, isolated, ct);
    }

    /// <summary>
    /// Dokładna, rzeczywista data wersji (4-cyfrowy rok, 1–2 cyfry miesiąca i dnia) na postać nazwy manifestu
    /// <c>R.M.D</c>; wszystko inne (ścieżki, separatory, przedrostki, nierealna data) = odmowa, zanim cokolwiek
    /// trafi do nazwy pliku.
    /// </summary>
    internal static bool TryFormatExactManifestVersion(string? amongVersion, out string formatted)
    {
        formatted = string.Empty;

        // Walidacja surowego wejścia: normalizacja helpera sklejałaby "2026--8--18" albo "2026-08.18" w poprawną
        // datę, więc dopuszczamy wyłącznie dokładnie `yyyy-M-d` albo `yyyy.M.d`.
        if (amongVersion == null || amongVersion.Length is < 6 or > 10)
            return false;

        var separator = amongVersion[4];
        if (separator is not ('-' or '.'))
            return false;

        var parts = amongVersion.Split(separator);
        if (parts.Length != 3)
            return false;

        // Rok musi mieć dokładnie 4 cyfry ASCII, miesiąc i dzień 1–2; data musi istnieć w kalendarzu.
        if (parts[0].Length != 4 ||
            parts[1].Length is < 1 or > 2 ||
            parts[2].Length is < 1 or > 2 ||
            !parts.All(part => part.All(char.IsAsciiDigit)))
            return false;

        if (!int.TryParse(parts[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var year) ||
            !int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var month) ||
            !int.TryParse(parts[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var day))
            return false;

        if (year < 1 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
            return false;

        // Wspólna postać nazwy pliku (bez zer wiodących) — ta sama co w ścieżce gry.
        formatted = $"{year}.{month}.{day}";
        return true;
    }

    /// <summary>Przypięta instalacja wyłącznie na własnej konfiguracji; import ani uninstall nie są wykonywane.</summary>
    private async Task<bool?> InstallIsolatedCoreAsync(
        string amongVersionFormatted,
        string targetInstallPath,
        string isolatedConfigDirectory,
        CancellationToken ct)
    {
        // Import (nawet pomocniczy) nie ma czego odświeżać w świeżej metadanych, a install może przejąć
        // ścieżkę z installed.json - metadane z base_urls muszą już istnieć, inaczej fail closed.
        bool can = LegendaryBaseUrlState.HasBaseUrlsInMetadata(isolatedConfigDirectory, EpicAppId);
        if (!can)
        {
            LastFailureCode = DownloadVerificationCodes.IsolatedConfigMissing;
            return false;
        }

        if (!await DownloadManifestAsync(amongVersionFormatted))
            return false;

        var manifestFilePath = Path.Combine(ManifestDirectory, $"{EpicAppId}_{amongVersionFormatted}.manifest");

        Directory.CreateDirectory(targetInstallPath);
        var commandArguments = $"install {EpicAppId} -y --manifest \"{manifestFilePath}\" --base-path \"{targetInstallPath}\"";

        ct.ThrowIfCancellationRequested();
        if (IsRegisteredInConfig(isolatedConfigDirectory))
        {
            LastFailureCode = DownloadVerificationCodes.GameRegistered;
            return false;
        }

        LegendaryRunResult result;
        if (_configCommandRunner != null)
        {
            // Runner dostaje konfigurację, na której legendary operuje. Surowe stdout/stderr mogą zawierać
            // dane sesji, więc callback jest celowo pusty — użytkownik dostaje tylko neutralny status.
            _diagnostics?.Write("[IsolatedEpic] Instalacja gry na izolowanej konfiguracji; wyjście legendary pominięte.");
            result = await _configCommandRunner(
                LegendaryToolPaths.ExecutablePath,
                commandArguments,
                null,
                static (_, _) => { },
                isolatedConfigDirectory);
        }
        else
        {
            result = await RunIsolatedCommandAsync(commandArguments, isolatedConfigDirectory);
        }

        if (result.TimedOut || result.ExitCode != 0)
            return false;

        ct.ThrowIfCancellationRequested();
        var gameExePath = EpicInstallPathResolver.GetExpectedGameExePath(targetInstallPath);
        return File.Exists(gameExePath) && new FileInfo(gameExePath).Length > 0;
    }

    /// <summary>
    /// Uruchomienie na konfiguracji tego managera bez użycia wstrzykniętego przez aplikację runnera naprawy.
    /// Bez zaufanego runnera procesu nie startujemy (fail closed) - zasada dotyczy każdego polecenia legendary.
    /// </summary>
    private async Task<LegendaryRunResult> RunIsolatedCommandAsync(string arguments, string configDirectory)
    {
        _diagnostics?.Write($"[IsolatedEpic] legendary {arguments.Split(' ')[0]} na izolowanej konfiguracji.");
        var result = await ExecuteLegendaryProcessAsync(
            LegendaryToolPaths.ExecutablePath, arguments, null, null, configDirectory);

        // Wyjście procesu nie jest logowane - może zawierać dane sesji.
        if (result.ExitCode != 0 && result.StandardError.Count > 0)
            _diagnostics?.Write("[IsolatedEpic] legendary zakończył się błędem; szczegóły pominięte (mogą zawierać dane sesji).");
        return result;
    }

    private static string SafeFullPath(string path)
        => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary><paramref name="candidate"/> leży w <paramref name="root"/> albo nim jest (Windows, bez wielkości liter).</summary>
    private static bool IsSameOrChildPath(string candidate, string root) =>
        string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase) ||
        candidate.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Porównanie pełnych ścieżek Windows (bez rozróżniania wielkości liter); błąd ścieżki = brak zgodności.</summary>
    private static bool PathsEqual(string left, string right)
    {
        try
        {
            return string.Equals(SafeFullPath(left), SafeFullPath(right), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Ten sam appId, dla którego base manager liczy rejestrację i metadane.</summary>
    private const string EpicAppId = "963137e4c29d4c79a81323b8fab03a40";

    /// <summary>Katalog konfiguracji, na którym manager wykonuje operacje (wstrzyknięty przy tworzeniu).</summary>
    string IIsolatedEpicGameInstaller.LegendaryConfigDirectory => _processConfigDirectory;

    /// <summary>Katalog konfiguracji, na którym manager wykonuje operacje (wstrzyknięty przy tworzeniu).</summary>
    internal new string LegendaryConfigDirectory => _processConfigDirectory;
}