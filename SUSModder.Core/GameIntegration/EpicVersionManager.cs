using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using SUSModder.Core.Utilities;
using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using System.Globalization;
using System.Text;
using SUSModder.Core.Models;
using SUSModder.Core.Services;

namespace SUSModder.Core.GameIntegration
{
    public partial class EpicVersionManager
    {
        private readonly string legendaryPath;
        private readonly string manifestDirectory;
        private readonly string installDirectory;
        private const string EpicAppId = "963137e4c29d4c79a81323b8fab03a40";
        private bool _requireFreeRegistrationBeforeInstall;
        private const string NoBaseUrlsErrorMarker = "No base URLs found";
        private readonly string logFilePath;
        private readonly string legendaryLogFilePath;
        public event Action<string>? LegendaryOutput;
        private readonly object _fileLock = new object();
        public event Action<int, string>? ProgressChanged;
        public event Action<string>? SpeedChanged;
        private double _lastProgressPercentage = 0;
        private string _lastDownloaded = "";
        private string _lastDownloadSpeed = "";
        public event Action<ModConfiguration>? InstallationCompleted;
        private StringBuilder _errorLog = new StringBuilder();
        public event Action<string, string>? EpicLaunchError; // ModName, LogContent

        /// <summary>
        /// Last stable failure code from install/download flows (e.g. download_hash_mismatch).
        /// </summary>
        public string? LastFailureCode { get; protected set; }

        /// <summary>
        /// Katalog zwalidowany, zbackupowany i opróżniony przez <see cref="ModInstallTransaction"/>.
        /// Gdy ustawiony, instalator wolno czyścić wyłącznie ten katalog — inna liczona ścieżka to
        /// odmowa (<c>mod_target_mismatch</c>) przed jakimkolwiek usunięciem. Domyślnie null = zachowanie
        /// bez wiązania (instalacja pierwsza, modpack, ścieżka wywołania bez transakcji).
        /// </summary>
        public string? PreparedInstallTarget { get; set; }

        /// <summary>
        /// Wywoływane tuż przed <c>legendary launch</c> — sygnał do startu obserwacji procesu gry.
        /// </summary>
        public event Action? GameLaunchStarting;
        private bool _hasLaunchError = false;
        private bool _isRetryingInstallation = false;
        private int _retryCount = 0;
        private const int MaxRetryAttempts = 2;

        public void ClearLegendaryLog()
        {
            try
            {
                if (File.Exists(legendaryLogFilePath))
                {
                    File.Delete(legendaryLogFilePath);
                    LogToFile("Legendary log file cleared");
                }
            }
            catch (Exception ex)
            {
                LogToFile($"Failed to clear legendary log: {ex.Message}");
            }
        }
        public string GetErrorLog() => _errorLog.ToString();

        private readonly IDiagnosticsOutput _output;
        private readonly IEpicUserInteraction _userInteraction;
        private readonly LegendaryCommandRunner _commandRunner;
        private readonly LegendaryConfigCommandRunner? _configCommandRunner;
        private readonly string legendaryConfigDirectory;
        private ILegendaryVersionProvider? _versionProvider;

        /// <summary>Katalog konfiguracji, na której ten manager prowadzi operacje (dla managera naprawy — katalog operacji).</summary>
        internal string LegendaryConfigDirectory => legendaryConfigDirectory;

        /// <summary>
        /// Pobranie treści zasobu (transport aplikacji). Testy podstawiają lokalny serwer w miejsce sieci;
        /// produkcja używa domyślnego transportu HTTP.
        /// </summary>
        private Func<string, Task<Stream>>? _downloadContent;

        public EpicVersionManager(
            IDiagnosticsOutput output,
            IEpicUserInteraction userInteraction,
            LegendaryCommandRunner? commandRunner = null,
            string? legendaryConfigDirectory = null,
            string? manifestDirectory = null,
            ILegendaryVersionProvider? versionProvider = null)
            : this(output, userInteraction, commandRunner, legendaryConfigDirectory, manifestDirectory, versionProvider, null)
        {
        }

        /// <summary>
        /// Wariant aplikacji: polecenia na innej konfiguracji (izolowana instalacja gry w naprawie) przechodzą
        /// przez runner aplikacji z jawną konfiguracją procesu — bez własnego klienta i bez globalnego routingu.
        /// </summary>
        internal EpicVersionManager(
            IDiagnosticsOutput output,
            IEpicUserInteraction userInteraction,
            LegendaryCommandRunner? commandRunner,
            string? legendaryConfigDirectory,
            string? manifestDirectory,
            ILegendaryVersionProvider? versionProvider,
            LegendaryConfigCommandRunner? configCommandRunner)
        {
            // BaseDirectory = katalog aplikacji (modów/tooli). ProcessPath przy `dotnet run`
            // wskazuje na dotnet.exe → C:\Program Files\dotnet\ (brak zapisu).
            var appDir = ResolveWritableAppDirectory();
            var logsDir = ResolveWritableLogsDirectory(appDir);

            legendaryPath = LegendaryToolPaths.ExecutablePath;
            this.manifestDirectory = ResolveManifestDirectory(manifestDirectory);
            installDirectory = PathSettings.ModsInstallPath;

            logFilePath = Path.Combine(logsDir, "epic.log.txt");
            legendaryLogFilePath = Path.Combine(logsDir, "legendary.log.txt");

            _output = output;
            _userInteraction = userInteraction;
            _commandRunner = commandRunner ?? RunLegendaryProcessAsync;
            _configCommandRunner = configCommandRunner;
            this.legendaryConfigDirectory = legendaryConfigDirectory ?? LegendaryBaseUrlState.ResolveConfigDirectory();
            _versionProvider = versionProvider;
        }

        private void ShowError(string msg) => _userInteraction?.ShowError(msg);

        /// <summary>
        /// Legendary jest zablokowany do restartu aplikacji (proces przekroczył limit czasu).
        /// Wtedy <see cref="CheckAuthStatusAsync"/> zwraca false, choć brak sesji nie jest potwierdzony.
        /// </summary>
        public bool RequiresAppRestart => LegendaryProcessGuard.IsBlocked();

        /// <summary>
        /// Czy dalsze polecenia legendary są zablokowane po niepewnym zakończeniu procesu (timeout).
        /// </summary>
        private bool IsLegendaryBlocked()
        {
            if (!LegendaryProcessGuard.IsBlocked())
                return false;

            Write("Poprzednia operacja legendary zakończyła się niepewnie (timeout) - dalsze polecenia legendary " +
                  "są zablokowane do restartu aplikacji (upewnij się, że legendary nie działa).");
            return true;
        }

        private async Task<string?> ShowEpicAuthDialogAsync(string browserUrl)
        {
            if (_userInteraction == null)
                return null;

            return await _userInteraction.ShowEpicAuthDialogAsync(browserUrl);
        }

        /// <summary>
        /// Sprawdza czy użytkownik posiada Among Us na koncie Epic Games przez legendary list-games.
        /// Wymaga zalogowania w legendary. Zwraca true jeśli gra jest na koncie, false w przeciwnym razie.
        /// </summary>
        public async Task<bool> CheckIsGameOwnedAsync()
        {
            try
            {
                if (IsLegendaryBlocked())
                    return false;

                if (!File.Exists(legendaryPath))
                {
                    Write("[GameOwned] legendary.exe nie istnieje - nie można sprawdzić posiadania gry");
                    return false;
                }

                Write("[GameOwned] Sprawdzanie posiadania Among Us przez legendary list-games --json...");

                var psi = new ProcessStartInfo
                {
                    FileName = legendaryPath,
                    Arguments = "list-games --json",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using var tracked = await StartTrackedLegendaryAsync(psi);
                var proc = tracked?.Process;
                if (proc == null)
                {
                    Write("[GameOwned] Nie udało się uruchomić legendary.exe");
                    return false;
                }

                // Timeout 30 sekund - serwery Epic mogą być wolne
                using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(30));
                string stdout = string.Empty;
                string stderr = string.Empty;

                try
                {
                    var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                    var stderrTask = proc.StandardError.ReadToEndAsync();
                    await proc.WaitForExitAsync(cts.Token);
                    stdout = await stdoutTask;
                    stderr = await stderrTask;
                }
                catch (OperationCanceledException)
                {
                    Write("[GameOwned] Timeout podczas oczekiwania na legendary list-games (30s)");
                    LegendaryProcessGuard.MarkUnfinished();
                    try { proc.Kill(); } catch { }
                    return false;
                }

                if (string.IsNullOrWhiteSpace(stdout))
                {
                    Write("[GameOwned] legendary list-games zwrócił pustą odpowiedź - prawdopodobnie użytkownik nie jest zalogowany");
                    return false;
                }

                List<OwnedGame> games;
                try
                {
                    games = JsonSerializer.Deserialize<List<OwnedGame>>(stdout) ?? new List<OwnedGame>();
                }
                catch (JsonException jsonEx)
                {
                    Write($"[GameOwned] Błąd parsowania JSON z legendary list-games: {jsonEx.Message}");
                    return false;
                }

                var amongUs = games.FirstOrDefault(g =>
                    g.app_name.Equals(EpicAppId, StringComparison.OrdinalIgnoreCase) ||
                    g.app_title.Contains("Among Us", StringComparison.OrdinalIgnoreCase));

                if (amongUs != null)
                {
                    Write($"[GameOwned] Among Us znaleziony na koncie Epic: app_name={amongUs.app_name}, title={amongUs.app_title}");
                    return true;
                }

                Write($"[GameOwned] Among Us NIE znaleziony na koncie Epic (sprawdzono {games.Count} gier)");
                return false;
            }
            catch (Exception ex)
            {
                Write($"[GameOwned] ERROR w CheckIsGameOwnedAsync: {ex.Message}");
                return false;
            }
        }

        public async Task<bool> ModifyEpicAsync(ModConfiguration modConfig)
        {
            LastFailureCode = null;

            if (modConfig == null)
            {
                ShowError("Konfiguracja moda jest nieprawidłowa.");
                return false;
            }

            var downloadResolution = await ModDownloadUrlBuilder.ResolveWithHashAsync(modConfig, "epic");
            string downloadUrl = downloadResolution.Url;

            Write($"[CDN] URL pobierania moda Epic '{modConfig.ModName}': {downloadUrl}");
            if (!string.IsNullOrWhiteSpace(downloadResolution.ExpectedSha256))
                Write($"[CDN] Expected SHA256: {downloadResolution.ExpectedSha256}");
            else
                Write("[CDN] WARNING: brak SHA256 w metadanych — kontynuuję bez twardej weryfikacji (download_hash_missing).");

            string baseDirectory = installDirectory;
            
            // Unikalna nazwa katalogu temp dla każdej instalacji, aby uniknąć konfliktów przy równoczesnych instalacjach
            string uniqueTempId = Guid.NewGuid().ToString("N");
            string tempDirectory = Path.Combine(baseDirectory, "temp", uniqueTempId);
            Directory.CreateDirectory(tempDirectory);
            string modFile = Path.Combine(tempDirectory, "mod.zip");
            // Katalog roboczy pierwszej instalacji (bez transakcji): pliki trafiają do celu dopiero po pełnym kopiowaniu.
            string? stagingPath = null;

            try
            {
            ProgressChanged?.Invoke(10, "Rozpoczynam pobieranie moda...");

            Write($"Rozpoczynam pobieranie moda '{modConfig.ModName}' z: {downloadUrl}");
            if (!await DownloadFileAsync(downloadUrl, modFile, _downloadContent))
            {
                Write($"ERROR: Nie udało się pobrać moda z {downloadUrl}");
                ShowError($"Nie udało się pobrać moda z {downloadUrl}.");
                return false;
            }

            Write($"Pomyślnie pobrano mod do: {modFile}");

            if (Sha256Verifier.IsWellFormedHash(downloadResolution.ExpectedSha256))
            {
                ProgressChanged?.Invoke(38, "Weryfikacja sumy kontrolnej...");
                var actualHash = await Sha256Verifier.ComputeFileHexAsync(modFile);
                if (!string.Equals(actualHash, downloadResolution.ExpectedSha256!.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    Write($"ERROR: SHA256 mismatch for Epic mod: expected {downloadResolution.ExpectedSha256}, got {actualHash}");
                    try { File.Delete(modFile); } catch { /* best effort */ }
                    LastFailureCode = DownloadVerificationCodes.HashMismatch;
                    ShowError(DownloadVerificationCodes.HashMismatch);
                    return false;
                }

                Write($"SHA256 OK for Epic mod '{modConfig.ModName}'");
            }
            else if (!string.IsNullOrWhiteSpace(downloadResolution.ExpectedSha256))
            {
                Write($"[CDN] WARNING: malformed expected SHA256 '{downloadResolution.ExpectedSha256}' — treating as missing.");
            }

            ProgressChanged?.Invoke(40, "Pobieranie zakończone, przygotowywanie instalacji...");

            // Verify-before-replace: only delete target AmongUs after successful download (+ hash when available).
            string gameBasePath = Path.GetDirectoryName(EpicInstallPathResolver.GetExpectedGameExePath(ResolveEpicBaseInstallDirectory(modConfig)))!;

            // Ścieżka jest liczona z globalnego PathSettings.ModsInstallPath (przechwyconego też w
            // konstruktorze) i z modConfig, a transakcja zwalidowała inny katalog we wcześniejszej
            // chwili. Rozjazd = kasowanie danych, których transakcja nie widziała i nie zbackupowała.
            var targetAction = InstallTargetBinding.Decide(PreparedInstallTarget, gameBasePath);
            if (targetAction == InstallTargetBinding.TargetAction.Refuse)
            {
                // Write() zapisuje też do epic.log.txt, więc obie ścieżki zostają w śladzie dla wsparcia;
                // komunikat dla użytkownika mapuje UI z LastFailureCode.
                Write($"[{DownloadVerificationCodes.TargetMismatch}] Odmowa czyszczenia: instalator policzył katalog '{gameBasePath}', " +
                      $"a transakcja przygotowała '{PreparedInstallTarget}' — nic nie usunięto.");
                LastFailureCode = DownloadVerificationCodes.TargetMismatch;
                return false;
            }

            if (targetAction == InstallTargetBinding.TargetAction.Unbound)
            {
                // Bez transakcji nie wolno zastąpić istniejących danych użytkownika.
                // shortcut: kontrola-jest-przed-działaniem, więc podmiana katalogu między nimi omija straż; pełny staging z uchwytami poza zakresem.
                if (File.Exists(gameBasePath))
                {
                    Write($"[{DownloadVerificationCodes.TargetUndeclared}] Odmowa instalacji: w miejscu katalogu '{gameBasePath}' jest plik — nic nie usunięto.");
                    LastFailureCode = DownloadVerificationCodes.TargetUndeclared;
                    return false;
                }
                if (Directory.Exists(gameBasePath))
                {
                    bool empty;
                    try
                    {
                        empty = !Directory.EnumerateFileSystemEntries(gameBasePath).Any();
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                    {
                        // Szczegóły (ścieżka, wyjątek) tylko do loga; komunikat dla użytkownika mapuje UI z LastFailureCode.
                        Write($"[{DownloadVerificationCodes.TargetUndeclared}] Odmowa instalacji w nieczytelnym katalogu '{gameBasePath}': {ex.Message} — nic nie usunięto.");
                        LastFailureCode = DownloadVerificationCodes.TargetUndeclared;
                        return false;
                    }

                    if (!empty)
                    {
                        Write($"[{DownloadVerificationCodes.TargetUndeclared}] Odmowa czyszczenia: w katalogu '{gameBasePath}' " +
                              "są już pliki, a żadna transakcja nie przygotowała tego celu — nic nie usunięto.");
                        LastFailureCode = DownloadVerificationCodes.TargetUndeclared;
                        return false;
                    }
                }

                // Bez transakcji nie ma kopii do wycofania: przerwane kopiowanie (np. brak miejsca)
                // zostawiłoby częściowe pliki w celu i każde ponowienie trafiłoby na odmowę powyżej.
                // Kopiujemy do katalogu obok celu (ten sam wolumin) i publikujemy go jednym przeniesieniem.
                stagingPath = gameBasePath + ".staging-" + Guid.NewGuid().ToString("N");
            }
            else
            {
                Directory.CreateDirectory(gameBasePath);
            }
            string tempExtractPath = Path.Combine(tempDirectory, "extractMod");

            ProgressChanged?.Invoke(50, "Rozpakowywanie archiwum...");

            try
            {
                await InstallPathWriteHelper.PrepareExtractionDirectoryAsync(tempExtractPath, _output);
            }
            catch (Exception ex) when (InstallPathWriteHelper.IsAccessDeniedException(ex))
            {
                Write($"ERROR podczas przygotowania katalogu rozpakowania: {ex.Message}");
                ShowError(InstallPathWriteHelper.FormatExtractionAccessDeniedMessage(tempExtractPath, baseDirectory));
                return false;
            }

            try
            {
                Write($"Rozpakowuję archiwum moda: {modFile} do {tempExtractPath}");

                var extractionProgress = new Progress<ExtractionProgress>(p =>
                {
                    int pct;
                    if (p.PercentComplete.HasValue)
                    {
                        pct = (int)p.PercentComplete.Value;
                    }
                    else if (p.TotalBytes > 0)
                    {
                        pct = (int)(p.BytesExtracted * 100 / p.TotalBytes);
                    }
                    else
                    {
                        ProgressChanged?.Invoke(60,
                            $"Rozpakowywanie... ({p.BytesExtracted} B)");
                        return;
                    }

                    string currentFile = !string.IsNullOrEmpty(p.CurrentFile)
                        ? $" ({Path.GetFileName(p.CurrentFile)})"
                        : "";
                    int mapped = 50 + (pct * 20 / 100); // 50-70% overall
                    ProgressChanged?.Invoke(mapped,
                        $"Rozpakowywanie: {pct}%{currentFile}");
                });

                var extractor = new SharpCompressExtractor();
                await extractor.ExtractAsync(modFile, tempExtractPath, progress: extractionProgress);

                Write("Pomyślnie rozpakowano archiwum moda");
            }
            catch (Exception ex)
            {
                Write($"ERROR podczas rozpakowywania: {ex.Message}");
                if (InstallPathWriteHelper.IsAccessDeniedException(ex))
                {
                    var blockedPath = InstallPathWriteHelper.TryGetBlockedPathFromException(ex);
                    ShowError(InstallPathWriteHelper.FormatExtractionAccessDeniedMessage(blockedPath, baseDirectory));
                }
                else
                {
                    ShowError($"Błąd podczas rozpakowywania archiwum: {ex.Message}");
                }

                return false;
            }

            ProgressChanged?.Invoke(70, "Kopiowanie plików...");

            string? sourcePath = ModOverlayLayout.ResolveSourcePath(tempExtractPath);

            if (string.IsNullOrEmpty(sourcePath))
            {
                Write("ERROR: Nie znaleziono plików do skopiowania");
                ShowError("Nie znaleziono plików do skopiowania.");
                return false;
            }

            Write($"Kopiuję pliki z {sourcePath} do {stagingPath ?? gameBasePath}");
            if (stagingPath != null)
            {
                Directory.CreateDirectory(stagingPath);
                FileSystemUtilities.CopyDirectoryContents(sourcePath, stagingPath);
                // Pusty cel (np. po wcześniejszej nieudanej próbie) usuwamy bez rekurencji: jeśli w międzyczasie
                // pojawiły się w nim pliki, Delete rzuci wyjątek i nic nie zostanie nadpisane.
                if (Directory.Exists(gameBasePath))
                    Directory.Delete(gameBasePath);
                Directory.Move(stagingPath, gameBasePath);
                stagingPath = null;
            }
            else
            {
                FileSystemUtilities.CopyDirectoryContents(sourcePath, gameBasePath);
            }

            ProgressChanged?.Invoke(90, "Aktualizowanie konfiguracji...");

            // Tylko stan instalacji tego moda na aktualnym wierszu (zapis całej listy cofałby dane
            // zapisane w międzyczasie przez synchronizację katalogu).
            ConfigManager.UpdateMods(rows => ModManager.InstallStateRow(rows, modConfig, gameBasePath, DateTime.Now));
            Write($"Zaktualizowano konfigurację moda: {modConfig.ModName}");

            // === NOWY KOD: Stwórz Installation Map ===
            try
            {
                var installationMap = new InstallationMap
                {
                    InstalledAt = DateTime.Now,
                    InstalledBy = $"SUSModder v{SUSModder.Core.Services.AppVersionInfo.GetAppVersion()}",
                    Platform = "epic",
                    FullMod = new FullModInstallation
                    {
                        ModId = modConfig.Id,
                        ModName = modConfig.ModName,
                        ModVersion = modConfig.ModVersion ?? "unknown",
                        AmongVersion = modConfig.AmongVersion ?? "unknown",
                        InstallPath = gameBasePath,
                        InstalledFrom = downloadUrl,
                        LastUpdated = DateTime.Now
                    },
                    InstalledDlls = new List<DllModInstallation>()
                };

                await InstallationMapManager.SaveInstallationMapAsync(gameBasePath, installationMap);
                Write($"[InstallationMap] Zapisano mapę instalacji w: {gameBasePath}");
            }
            catch (Exception ex)
            {
                Write($"[WARNING] Nie udało się zapisać Installation Map: {ex.Message}");
                // Nie przerywamy instalacji jeśli zapis mapy się nie powiódł
            }
            // === KONIEC NOWEGO KODU ===

            ProgressChanged?.Invoke(100, "Instalacja zakończona!");

            // DODAJ DEBUGOWANIE
            Write($"🔍 DEBUG: ModifyEpicAsync kończy się - przed GC.Collect()");

            GC.Collect();
            GC.WaitForPendingFinalizers();
            InstallationCompleted?.Invoke(modConfig);
            return true;
            }
            finally
            {
                ModsStorageCleanupService.TryDeleteInstallTempDirectory(tempDirectory, Write);
                // Nieopublikowany katalog roboczy zawiera wyłącznie pliki tej próby.
                if (stagingPath != null && Directory.Exists(stagingPath))
                {
                    try { Directory.Delete(stagingPath, true); }
                    catch (Exception ex) { Write($"[WARNING] Nie udało się usunąć katalogu roboczego '{stagingPath}': {ex.Message}"); }
                }
            }
        }
        /// <summary>
        /// Ścieżka narzędzia legendary.exe używanego przez aplikację.
        /// </summary>
        public string LegendaryToolPath => legendaryPath;

        /// <summary>
        /// Sprawdza czy użytkownik jest aktualnie zalogowany do Epic Games Store
        /// bez otwierania żadnych dialogów.
        /// Używa legendary status --json do weryfikacji sesji.
        /// </summary>
        /// <returns>True jeśli użytkownik jest zalogowany, false w przeciwnym razie</returns>
        public async Task<bool> CheckAuthStatusAsync()
        {
            try
            {
                if (IsLegendaryBlocked())
                    return false;

                if (!File.Exists(legendaryPath))
                {
                    Write("Legendary.exe nie znaleziony – nie można sprawdzić statusu auth.");
                    return false;
                }

                Write("Sprawdzanie statusu logowania do Epic Games...");

                var psi = new ProcessStartInfo
                {
                    FileName = legendaryPath,
                    Arguments = "status --json",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using var tracked = await StartTrackedLegendaryAsync(psi);
                var process = tracked?.Process;
                if (process == null)
                {
                    Write("Nie udało się uruchomić legendary.exe do sprawdzenia statusu.");
                    return false;
                }

                var result = await ReadLegendaryProcessAsync(process, TimeSpan.FromSeconds(30));
                if (result.TimedOut)
                    return false;
                // Nie bramkujemy na ExitCode: status --json może zakończyć się niezerowo mimo
                // poprawnej sesji, a poniżej jest jeszcze fallback tekstowy i próba auth --import.
                var stdout = result.Stdout;
                var stderr = result.Stderr;

                // Próba parsowania JSON z legendaryStatus
                if (!string.IsNullOrWhiteSpace(stdout))
                {
                    try
                    {
                        using var jsonDoc = JsonDocument.Parse(stdout);
                        var root = jsonDoc.RootElement;

                        // legendary status --json zwraca pole "account" gdy zalogowany
                        if (root.TryGetProperty("account", out var accountElem))
                        {
                            var account = accountElem.GetString();
                            if (!string.IsNullOrWhiteSpace(account))
                            {
                                var normalized = account.Trim().ToLowerInvariant();

                                // legendary bywa niespójne i potrafi zwrócić np. "<not logged in>".
                                // Traktuj takie wartości jako BRAK sesji.
                                if (normalized is "none" or "<not logged in>" or "not logged in" or "null" or "n/a")
                                {
                                    Write("✗ Użytkownik niezalogowany (account placeholder).");
                                    return false;
                                }

                                Write("✓ Użytkownik zalogowany do Epic Games.");
                                return true;
                            }
                        }

                        // Pole "logged_in" (alternatywny format)
                        if (root.TryGetProperty("logged_in", out var loggedInElem))
                        {
                            bool loggedIn = loggedInElem.GetBoolean();
                            Write(loggedIn ? "✓ Użytkownik zalogowany (logged_in=true)" : "✗ Użytkownik niezalogowany (logged_in=false)");
                            return loggedIn;
                        }
                    }
                    catch
                    {
                        // JSON parse failed – sprawdź przez tekst
                    }
                }

                // Fallback: sprawdź przez stderr i exit code
                // legendary status wypisuje "Epic account: <name>" lub "Epic account: None"
                var combined = stdout + stderr;
                if (combined.Contains("Epic account: None") ||
                    combined.Contains("<not logged in>", StringComparison.OrdinalIgnoreCase) ||
                    combined.Contains("Not logged in") ||
                    combined.Contains("No saved credentials") ||
                    combined.Contains("not logged"))
                {
                    Write("✗ Użytkownik nie jest zalogowany do Epic Games.");
                    return false;
                }

                if (result.ExitCode == 0 && (combined.Contains("Epic account:") || combined.Contains("account_id:")))
                {
                    Write("✓ Użytkownik jest zalogowany do Epic Games.");
                    return true;
                }

                // Dodatkowy fallback: próba legendary auth --import (cicha weryfikacja)
                Write("Fallback: próba weryfikacji przez auth --import...");

                var importPsi = new ProcessStartInfo
                {
                    FileName = legendaryPath,
                    Arguments = "auth --import",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using var trackedImport = await StartTrackedLegendaryAsync(importPsi);
                var importProcess = trackedImport?.Process;
                if (importProcess != null)
                {
                    var importResult = await ReadLegendaryProcessAsync(importProcess, TimeSpan.FromSeconds(30));
                    if (importResult.TimedOut)
                        return false;
                    var importStderr = importResult.Stderr;
                    var importStdout = importResult.Stdout;

                    if (importResult.ExitCode == 0 &&
                        !importStderr.Contains("ERROR") &&
                        !importStderr.Contains("No EGS login session found"))
                    {
                        Write("✓ Sesja zaimportowana pomyślnie.");
                        return true;
                    }

                    // Jeśli import mówi "already logged in" to też OK
                    if (importStderr.Contains("already") || importStdout.Contains("already"))
                    {
                        Write("✓ Już zalogowany (import: already logged in).");
                        return true;
                    }
                }

                Write("✗ Nie można zweryfikować statusu logowania.");
                return false;
            }
            catch (Exception ex)
            {
                Write($"Błąd podczas sprawdzania statusu auth: {ex.Message}");
                return false;
            }
        }

        public async Task HandleEpicGameAsync(ModConfiguration modConfig)
        {
            if (modConfig == null || string.IsNullOrEmpty(modConfig.AmongVersion))
            {
                Write("Konfiguracja gry jest nieprawidłowa.");
                return;
            }

            // Blokada po niepewnym timeoutcie - sprawdzamy na samym wejściu, przed uwierzytelnieniem
            // i przed jakimikolwiek operacjami na plikach gry.
            if (IsLegendaryBlocked())
            {
                ReportEpicFailure(modConfig,
                    "BŁĄD: poprzedni proces legendary mógł nie zakończyć się - restart aplikacji wymagany.");
                return;
            }

            // Legendary trzyma jedną rejestrację gry, a polecenia (uninstall, install, launch) idą po samym
            // identyfikatorze. Całą operację od sprawdzenia wpisu do startu gry trzymamy pod jedną blokadą:
            // inaczej drugi zestaw mógłby przepiąć wpis między sprawdzeniem a destrukcyjnym uninstall.
            // Druga operacja nie czeka (instalacja może trwać długo) - dostaje czytelny błąd.
            // Aplikacja ma jedną instancję (mutex w Program.cs), więc blokada w procesie wystarcza.
            if (!await EpicGameOperationLock.WaitAsync(0))
            {
                ReportEpicFailure(modConfig,
                    "BŁĄD: trwa inna operacja Epic (instalacja lub uruchomienie innego zestawu) - poczekaj na jej zakończenie i spróbuj ponownie.");
                return;
            }

            try
            {
                await HandleEpicGameLockedAsync(modConfig);
            }
            finally
            {
                EpicGameOperationLock.Release();
            }
        }

        /// <summary>Jedna operacja Epic na legendary naraz w całej aplikacji (SUS-65).</summary>
        internal static readonly System.Threading.SemaphoreSlim EpicGameOperationLock = new(1, 1);

        private async Task HandleEpicGameLockedAsync(ModConfiguration modConfig)
        {
            if (!File.Exists(legendaryPath))
            {
                // Ręcznie wybrane wydanie ma pierwszeństwo — przypięta wersja go nie nadpisuje.
                var provider = _versionProvider ??= CreateDefaultVersionProvider();
                if (provider != null)
                {
                    var prepared = await provider.EnsureInstalledAsync();
                    if (!prepared.Success)
                    {
                        LastFailureCode = DownloadVerificationCodes.ToolDownloadFailed;
                        Write($"[Legendary] Nie udało się pobrać legendary.exe ({prepared.ErrorCode}).");
                        ReportEpicFailure(modConfig, "Nie udało się pobrać legendary.exe.");
                        return;
                    }
                }
                else
                {
                    await DownloadLegendaryAsync();
                }
            }

            // Sprawdź czy użytkownik jest już zalogowany (sesja persisted przez legendary).
            // Jeśli tak – pomijamy AuthenticateAsync, unikając zbędnego auth --import
            // który może pokazywać WebView przy każdym odpaleniu moda.
            bool isLoggedIn = await CheckAuthStatusAsync();
            if (!isLoggedIn)
            {
                Write("Brak aktywnej sesji Epic Games – próba uwierzytelnienia...");

                // Uwierzytelnij użytkownika (spróbuj import, jeśli nie uda się - WebView dialog)
                bool authenticated = await AuthenticateAsync();
                if (!authenticated)
                {
                    Write("Nie udało się uwierzytelnić użytkownika. Przerywam operację.");
                    return;
                }
            }

            string installDirectory;
            int? lastLaunchId = GetLastLaunchId();
            if (lastLaunchId == null)
            {
                // Błąd odczytu to nie zmiana moda: ścieżka instalacji zwalnia rejestrację legendary
                // i może odinstalować pliki działającej gry. Przerywamy, użytkownik ponowi start.
                ShowError("Nie udało się odczytać ustawień aplikacji. Spróbuj uruchomić grę ponownie.");
                return;
            }
            Write($"Epic launch: modId={modConfig.Id}, lastLaunchId={lastLaunchId}, installPath={modConfig.InstallPath}");

            if (modConfig.Id == lastLaunchId)
            {
                // Sprawdź czy InstallPath nie jest null
                if (string.IsNullOrEmpty(modConfig.InstallPath))
                {
                    ShowError("Ścieżka instalacji moda jest nieprawidłowa.");
                    return;
                }

                installDirectory = ResolveEpicBaseInstallDirectory(modConfig);

                try
                {
                    // Resetuj licznik retry na początku nowej sesji uruchomienia
                    _retryCount = 0;
                    _hasLaunchError = false;

                    // Weryfikuj czy pliki gry faktycznie istnieją przed importem
                    string gameExePath = ResolveEpicGameExePath(installDirectory);
                    if (!File.Exists(gameExePath))
                    {
                        Write($"OSTRZEŻENIE: Plik gry nie istnieje w {installDirectory}");
                        Write("Wymuszanie pełnej reinstalacji zamiast importu...");
                        
                        // Wymuś pełną reinstalację zamiast importu
                        _retryCount++;
                        await PerformReinstallationSequence(modConfig);
                        return;
                    }

                    EnsureEpicPayloadInsideGameDirectory(installDirectory);

                    await RunLegendaryCommandAsync($"import 963137e4c29d4c79a81323b8fab03a40 \"{installDirectory}\" -y");
                    await LaunchGameAsync();

                    // Jeśli wystąpił błąd uruchamiania i nie przekroczyliśmy limitu prób
                    if (_hasLaunchError && !_isRetryingInstallation && _retryCount < MaxRetryAttempts)
                    {
                        Write($"Wykryto błąd uruchamiania - próba automatycznej reinstalacji ({_retryCount + 1}/{MaxRetryAttempts})...");
                        _isRetryingInstallation = true;
                        _retryCount++;

                        // Wykonaj sekwencję reinstalacji
                        await PerformReinstallationSequence(modConfig);

                        _isRetryingInstallation = false;
                    }
                    else if (_hasLaunchError && _retryCount >= MaxRetryAttempts)
                    {
                        Write($"Przekroczono limit prób reinstalacji ({MaxRetryAttempts}). Zgłaszanie błędu...");
                        string logContent = GetLegendaryLogContent();
                        EpicLaunchError?.Invoke(modConfig.ModName, logContent);
                    }
                }
                catch (Exception ex)
                {
                    Write($"Błąd podczas uruchamiania: {ex.Message}");

                    // Jeśli nie przekroczyliśmy limitu prób reinstalacji
                    if (!_isRetryingInstallation && _retryCount < MaxRetryAttempts)
                    {
                        Write($"Próba automatycznej reinstalacji po błędzie ({_retryCount + 1}/{MaxRetryAttempts})...");
                        _isRetryingInstallation = true;
                        _retryCount++;

                        try
                        {
                            await PerformReinstallationSequence(modConfig);
                        }
                        catch (Exception reinstallEx)
                        {
                            Write($"Błąd podczas reinstalacji: {reinstallEx.Message}");
                            
                            // Jeśli przekroczyliśmy limit, zgłoś błąd
                            if (_retryCount >= MaxRetryAttempts)
                            {
                                Write($"Przekroczono limit prób reinstalacji ({MaxRetryAttempts}). Zgłaszanie błędu...");
                                string logContent = GetLegendaryLogContent();
                                EpicLaunchError?.Invoke(modConfig.ModName, logContent);
                            }
                        }
                        finally
                        {
                            _isRetryingInstallation = false;
                        }
                    }
                    else if (_retryCount >= MaxRetryAttempts)
                    {
                        Write($"Przekroczono limit prób ({MaxRetryAttempts}). Zgłaszanie błędu...");
                        string logContent = GetLegendaryLogContent();
                        EpicLaunchError?.Invoke(modConfig.ModName, logContent);
                    }
                }

                return;
            }

            bool installed = await PerformEpicInstallFlowAsync(modConfig);
            if (installed)
                SaveLastLaunchId(modConfig.Id);
        }

        /// <summary>
        /// Instalacja gry (vanilla lub moda) przez legendary: import katalogu, instalacja
        /// z przypiętym manifestem, destrukcyjny uninstall i start gry.
        /// </summary>
        /// <remarks>
        /// Wydzielone z <see cref="HandleEpicGameAsync"/>, bo ten etap wymaga zalogowania
        /// do Epic Games i realnego legendary - dzięki wydzieleniu da się go przetestować
        /// na symulowanym runnerze.
        /// </remarks>
        /// <returns>true gdy instalacja i start przeszły pomyślnie.</returns>
        internal async Task<bool> PerformEpicInstallFlowAsync(ModConfiguration modConfig)
        {
            if (modConfig.Id == 0 && string.IsNullOrEmpty(modConfig.InstallPath))
            {
                Write("Ścieżka instalacji dla Vanilla Among Us jest nieprawidłowa.");
                return false;
            }

            string installDirectory = ResolveEpicBaseInstallDirectory(modConfig);

            // Uninstall usuwa wpis z installed.json wraz z zapisanymi tam adresami CDN.
            // Jeżeli są tylko w installed.json, najpierw zabezpieczamy je w istniejących metadanych.
            // Dotyczy ścieżki moda - vanilla instaluje się z CDN i nie potrzebuje base_urls.
            if (modConfig.Id != 0
                && LegendaryBaseUrlState.HasBaseUrlsOnlyInInstalledJson(legendaryConfigDirectory, EpicAppId)
                && !LegendaryBaseUrlState.PreserveInstalledBaseUrls(legendaryConfigDirectory, EpicAppId))
            {
                Write("[BaseUrls] Adresy CDN istnieją tylko w installed.json, który uninstall usunie - operacja przerwana.");
                ReportEpicFailure(modConfig,
                    "BŁĄD: adresy CDN istnieją tylko w installed.json - operacja przerwana przed usunięciem.");
                return false;
            }

            await RunLegendaryCommandAsync("uninstall 963137e4c29d4c79a81323b8fab03a40 --keep-files -y");

            // uninstall --keep-files musi usunąć wpis z installed.json - inaczej destrukcyjny
            // uninstall poniżej mógłby skasować pliki nieznanej instalacji.
            if (!IsRegistrationRemoved())
            {
                ReportEpicFailure(modConfig,
                    "BŁĄD: wpis instalacji w legendary nie zniknął po uninstall --keep-files - operacja przerwana.");
                return false;
            }

            // Odświeżenie base_urls wykonujemy po odinstalowaniu (bez usuwania plików), gdy gra nie jest
            // już zarejestrowana w legendary - wtedy import nie dotyka istniejącej instalacji użytkownika.
            // Gdy proces odświeżania może jeszcze żyć, przerywamy przed dalszymi krokami.
            if (modConfig.Id != 0 && await EnsureLegendaryBaseUrlsAsync() == BaseUrlState.Uncertain)
            {
                ReportEpicFailure(modConfig,
                    "BŁĄD: odświeżanie base_urls przekroczyło limit czasu - instalacja moda przerwana.");
                return false;
            }

            await RunLegendaryCommandAsync($"import 963137e4c29d4c79a81323b8fab03a40 \"{installDirectory}\" -y");

            // Import rejestruje instalację tylko wtedy, gdy katalog zawiera pliki gry.
            // Świeża instalacja (katalog pusty) zostawia więc brak wpisu - to nie jest błąd,
            // przechodzimy do instalacji. Obca ścieżka i niepewny stan blokują operację.
            var importStatus = CheckRegisteredInstallPath(installDirectory);
            if (importStatus == RegisteredInstallPathStatus.Unknown)
            {
                Write("[Preflight] Nie udało się ustalić stanu instalacji w legendary - operacja przerwana.");
                ReportEpicFailure(modConfig,
                    "BŁĄD: nie udało się ustalić stanu instalacji w legendary - operacja przerwana.");
                return false;
            }

            if (importStatus == RegisteredInstallPathStatus.Mismatch)
            {
                Write("[Preflight] Zarejestrowana ścieżka instalacji wskazuje na inny katalog - operacja przerwana.");
                ReportEpicFailure(modConfig,
                    "BŁĄD: legendary zarejestrował inną ścieżkę instalacji - operacja przerwana.");
                return false;
            }

            if (importStatus == RegisteredInstallPathStatus.Missing)
            {
                Write("[Preflight] Brak wpisu instalacji w legendary (świeża instalacja) - przechodzę do instalacji.");
            }

            string amongVersionFormatted = modConfig.AmongVersion?.Replace("-", ".") ?? string.Empty;

            // Manifest musi istnieć przed pierwszą próbą instalacji z --manifest (fallback poniżej).
            // Bez niego nie wolno odinstalowywać gry - pobranie musi zakończyć się sukcesem.
            if (modConfig.Id != 0 && !await DownloadManifestAsync(amongVersionFormatted))
            {
                ReportEpicFailure(modConfig,
                    "BŁĄD: nie udało się pobrać manifestu gry - operacja przerwana.");
                return false;
            }

            if (importStatus == RegisteredInstallPathStatus.Missing)
            {
                if (!await InstallGameAsync(modConfig, amongVersionFormatted))
                {
                    ReportEpicFailure(modConfig, "BŁĄD: instalacja gry nie powiodła się - operacja przerwana.");
                    return false;
                }
                if (CheckRegisteredInstallPath(installDirectory) != RegisteredInstallPathStatus.Matches)
                {
                    ReportEpicFailure(modConfig, "BŁĄD: nie udało się potwierdzić ścieżki instalacji gry.");
                    return false;
                }
                await LaunchGameAsync();
                return true;
            }

            // Preflight przed destrukcyjnym uninstall: upewniamy się, że zarejestrowana
            // w legendary ścieżka instalacji to nasz katalog gry.
            var preflightStatus = CheckRegisteredInstallPath(installDirectory);
            if (preflightStatus == RegisteredInstallPathStatus.Mismatch
                || preflightStatus == RegisteredInstallPathStatus.Unknown)
            {
                Write("[Preflight] Zarejestrowana ścieżka instalacji nie zgadza się z katalogiem gry - operacja przerwana.");
                ReportEpicFailure(modConfig,
                    "BŁĄD: ścieżka instalacji w legendary nie zgadza się z katalogiem gry - operacja przerwana.");
                return false;
            }

            // Destrukcyjny uninstall kasuje pliki gry i wpis z installed.json wraz z adresami CDN.
            // Bez pewnych adresów w metadanych gra nie da się odtworzyć - przerywamy (fail closed).
            if (preflightStatus == RegisteredInstallPathStatus.Matches && modConfig.Id != 0 && !HasRecoverableBaseUrls())
            {
                Write("[BaseUrls] Brak adresów CDN w metadanych legendary - destrukcyjny uninstall przerwany.");
                ReportEpicFailure(modConfig,
                    "BŁĄD: brak adresów CDN w metadanych legendary - destrukcyjna instalacja przerwana.");
                return false;
            }

            if (preflightStatus == RegisteredInstallPathStatus.Matches)
            {
                await UninstallGameAsync();
            }
            else
            {
                // Brak wpisu w legendary - nie ma czego kasować, przechodzimy do instalacji.
                Write("[Preflight] Brak wpisu instalacji w legendary - pomijam uninstall i przechodzę do instalacji.");
            }

            if (modConfig.Id == 0)
            {
                bool vanillaInstalled = await InstallGameAsync(modConfig, amongVersionFormatted);
                if (!vanillaInstalled)
                    Write("OSTRZEŻENIE: instalacja vanilla zakończyła się błędem - uruchamiam grę zgodnie z dotychczasowym przebiegiem.");
                await LaunchGameAsync();
            }
            else
            {
                if (!await InstallGameAsync(modConfig, amongVersionFormatted))
                {
                    ReportEpicFailure(modConfig, "BŁĄD: instalacja gry nie powiodła się - operacja przerwana.");
                    return false;
                }
                await LaunchGameAsync();
            }

            return true;
        }

        /// <summary>
        /// Instaluje grę (z przypiętym manifestem dla modów).
        /// </summary>
        /// <returns>
        /// true gdy instalacja zakończyła się powodzeniem. Ścieżka vanilla zachowuje dotychczasowe
        /// zachowanie - start gry następuje także po nieudanej instalacji, bo mechanizm automatycznej
        /// reinstalacji opiera się na nieudanym starcie.
        /// </returns>
        public async Task<bool> InstallGameAsync(ModConfiguration modConfig, string amongVersionFormatted)
        {
            // Blokada po niepewnym timeoutcie - nie wykonujemy operacji na plikach gry.
            if (IsLegendaryBlocked())
                return false;

            string installDirectory;
            if (modConfig.Id == 0)
            {
                if (string.IsNullOrEmpty(modConfig.InstallPath))
                {
                    Write("Ścieżka instalacji dla Vanilla Among Us jest nieprawidłowa.");
                    return false;
                }

                installDirectory = ResolveEpicBaseInstallDirectory(modConfig);
            }
            else
            {
                installDirectory = ResolveEpicBaseInstallDirectory(modConfig);
            }
            Directory.CreateDirectory(installDirectory);
            string commandArguments;
            bool usesPinnedManifest = false;

            if (modConfig.Id == 0)
            {
                commandArguments = $"install {EpicAppId} --base-path \"{installDirectory}\" -y";
            }
            else
            {
                string manifestFilePath = Path.Combine(manifestDirectory, $"{EpicAppId}_{amongVersionFormatted}.manifest");
                if (!File.Exists(manifestFilePath))
                {
                    Write($"Nie znaleziono manifestu: {manifestFilePath}.");
                    return false;
                }
                commandArguments = $"install {EpicAppId} -y --manifest \"{manifestFilePath}\" --base-path \"{installDirectory}\"";
                usesPinnedManifest = true;
            }

            bool installed;
            if (usesPinnedManifest)
            {
                installed = await RunPinnedManifestInstallAsync(commandArguments);

                // Nieudana instalacja z przypiętym manifestu - nie przenosimy payloadu i nie kontynuujemy.
                if (!installed)
                    return false;
            }
            else
            {
                // Vanilla: zachowujemy dotychczasowe zachowanie (start gry następuje także po nieudanej
                // instalacji, bo mechanizm automatycznej reinstalacji opiera się na nieudanym starcie).
                if (!IsInstallTargetStillFree())
                    return false;

                var result = await RunLegendaryCommandCoreAsync(commandArguments);
                HandleFailedLaunch(commandArguments, result);
                installed = result.ExitCode == 0;
            }

            if (modConfig.Id != 0)
                EnsureEpicPayloadInsideGameDirectory(installDirectory);
             
            // Weryfikacja czy instalacja się powiodła
            string gameExePath = ResolveEpicGameExePath(installDirectory);
            if (!File.Exists(gameExePath))
            {
                Write($"OSTRZEŻENIE: Plik gry nie został znaleziony po instalacji: {gameExePath}");
                Write($"Instalacja mogła się nie powieść. Sprawdź logi legendary.");
            }
            else
            {
                Write($"Weryfikacja instalacji OK: {gameExePath}");
            }

            return installed;
        }

        /// <summary>Katalog przypiętych manifestów gry — wspólny dla managerów zależnych (np. naprawa).</summary>
        internal string ManifestDirectory => manifestDirectory;

        /// <summary>
        /// Pobranie treści zasobu (transport aplikacji). Test podstawia lokalny serwer zamiast sieci; wynik jest
        /// dziedziczony przez manager naprawy, więc cała ścieżka korzysta z jednego transportu.
        /// </summary>
        internal Func<string, Task<Stream>>? ContentFetcher
        {
            set => _downloadContent = value;
        }

        // Dodaj właściwość do sprawdzania czy wystąpił błąd
        public bool HasLaunchError => _hasLaunchError;

        // Dodaj metodę do resetowania flagi błędu
        public void ResetErrorState()
        {
            _hasLaunchError = false;
        }

    }
}
