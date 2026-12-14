using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SUSModder.Core.GameIntegration
{
    public partial class EpicVersionManager
    {
        internal const string BlockedCommandMessage = "Poprzedni proces legendary nadal działa - operacja wstrzymana.";

        public async Task LaunchGameAsync()
        {
            GameLaunchStarting?.Invoke();
            string commandArguments = $"launch {EpicAppId} --skip-version-check";
            await RunLegendaryCommandAsync(commandArguments);
        }

        public async Task RunLegendaryCommandAsync(string commandArguments)
        {
            var result = await RunLegendaryCommandCoreAsync(commandArguments);
            HandleFailedLaunch(commandArguments, result);
        }

        private async Task<LegendaryRunResult> RunLegendaryCommandCoreAsync(string commandArguments, TimeSpan? timeout = null)
        {
            try
            {
                Write($"Launching legendary.exe {commandArguments}");

                // Poprzedni proces legendary mógł przeżyć timeout - kolejnych poleceń nie uruchamiamy,
                // dopóki nie potwierdzimy jego zakończenia.
                if (LegendaryProcessGuard.IsBlocked())
                {
                    Write("Poprzedni proces legendary nadal działa - kolejne polecenia legendary są wstrzymane.");
                    return new LegendaryRunResult(
                        -1,
                        new[] { BlockedCommandMessage },
                        timedOut: true);
                }

                var result = await _commandRunner(commandArguments, timeout, ForwardLegendaryOutput);

                if (result.TimedOut)
                {
                    Write($"legendary.exe przekroczył limit czasu - operacja przerwana.");
                    return result;
                }

                var exitMsg = $"Process exited with code {result.ExitCode}";
                LegendaryOutput?.Invoke(exitMsg);
                Write(exitMsg);

                return result;
            }
            catch (Exception ex)
            {
                Write($"ERROR running legendary.exe {commandArguments}: {ex}");
                Write($"Wystąpił błąd podczas uruchamiania legendary.exe: {ex.Message}");
                throw;
            }
        }

        /// <summary>
        /// Uruchamia legendary.exe jako proces. Limit czasu dotyczy wyłącznie operacji odświeżania
        /// metadanych - pełnej instalacji (pobieranie gry) nie ograniczamy arbitralnym timeoutem.
        /// </summary>
        private Task<LegendaryRunResult> RunLegendaryProcessAsync(
            string commandArguments,
            TimeSpan? timeout,
            Action<string, bool>? onOutput)
            => ExecuteLegendaryProcessAsync(legendaryPath, commandArguments, timeout, onOutput);

        /// <summary>
        /// Wykonuje komendę legendary w procesie potomnym.
        /// </summary>
        /// <remarks>
        /// Każde niepotwierdzone zakończenie procesu, który wystartował, oznacza stan niepewny
        /// (drzewo procesów mogło działać dalej) - wtedy blokujemy kolejne komendy legendary.
        /// Proces, który nie wystartował, niczego nie blokuje.
        /// </remarks>
        internal async Task<LegendaryRunResult> ExecuteLegendaryProcessAsync(
            string executablePath,
            string commandArguments,
            TimeSpan? timeout,
            Action<string, bool>? onOutput,
            string? legendaryConfigPath = null)
        {
            // Synchroniczna kontrola zaufania do pliku ÔÇö obcego EXE nie uruchamiamy.
            // Kontrola dotyczy wyłącznie właściwego narzędzia; inne ścieżki (np. testy) są nietknięte.
            bool isTool = IsLegendaryToolPath(executablePath);

            // Bramka chroni moment startu procesu przed równoległą podmianą pliku.
            // Trzymamy ją tylko do chwili rejestracji operacji — długi proces nie blokuje podmiany
            // (podmiana rozpoznaje trwającą operację i odracza się, nie ubijając procesu).
            using var gate = isTool
                ? await LegendaryOperationGate.AcquireAsync(CancellationToken.None)
                : null;

            if (isTool && !await EnsureToolIsRunnableAsync())
            {
                return new LegendaryRunResult(
                    -1,
                    new[] { "legendary.exe nie jest zaufany — proces nie został uruchomiony." });
            }

            var psi = new ProcessStartInfo
            {
                FileName = executablePath,
                Arguments = commandArguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            // Legendary honoruje LEGENDARY_CONFIG_PATH z otoczenia procesu; ustawiamy je tylko procesowi
            // potomnemu. Wartość z otoczenia aplikacji ma pierwszeństwo (ustawiana świadomie przez użytkownika).
            if (!string.IsNullOrWhiteSpace(legendaryConfigPath))
                psi.Environment["LEGENDARY_CONFIG_PATH"] = legendaryConfigPath;

            // Ten sam wariant, co proces produkcyjny: runner aplikacji dostaje konfigurację, na której legendary operuje.
            if (!isTool && _configCommandRunner != null)
            {
                return await _configCommandRunner!(executablePath, commandArguments, timeout, onOutput, legendaryConfigPath);
            }

            using var process = new Process
            {
                StartInfo = psi,
                EnableRaisingEvents = true
            };

            // Zbieraj stderr do analizy błędów
            var stderrLines = new List<string>();

            process.OutputDataReceived += (s, e) =>
            {
                if (string.IsNullOrEmpty(e.Data)) return;

                onOutput?.Invoke(e.Data, false);
            };

            process.ErrorDataReceived += (s, e) =>
            {
                if (string.IsNullOrEmpty(e.Data)) return;

                // Dodaj do kolekcji stderr
                stderrLines.Add(e.Data);

                onOutput?.Invoke(e.Data, true);
            };

            try
            {
                // Kontrola blokady we wspólnej ścieżce, atomowo ze startem: wywołanie mogło przejść
                // wcześniejsze sprawdzenie (albo je pominąć, jak izolowany runner) i czekać na bramkę,
                // gdy inny proces przekroczył limit czasu.
                if (!LegendaryProcessGuard.TryStart(process.Start))
                {
                    Write("Poprzedni proces legendary mógł nie zakończyć się - polecenie nie zostało uruchomione.");
                    return new LegendaryRunResult(
                        -1,
                        new[] { BlockedCommandMessage },
                        timedOut: true);
                }
            }
            catch (Exception ex)
            {
                // Proces nie wystartował - nic nie działa w tle, więc blokada nie jest potrzebna.
                Write($"Nie udało się uruchomić legendary.exe: {ex.Message}");
                return new LegendaryRunResult(-1, stderrLines);
            }

            // Rejestrujemy operację — podmiana pliku w trakcie pracy procesu jest odraczana
            // (ToolBusy), a nie realizowana siłą. Procesu nie ubijamy.
            LegendaryOperationGate.RegisterOperationStart();

            // Proces wystartował i jest zarejestrowany — bramka podmiany może się już zwolnić.
            gate?.Dispose();

            try
            {
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                if (timeout.HasValue)
                {
                    using var cts = new System.Threading.CancellationTokenSource(timeout.Value);
                    try
                    {
                        await process.WaitForExitAsync(cts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        Write($"legendary.exe przekroczył limit {timeout.Value.TotalSeconds:0} s - kończę proces");
                        LegendaryProcessGuard.MarkUnfinished();
                        try
                        {
                            await TerminateLegendaryProcessAsync(process);
                        }
                        catch (Exception ex)
                        {
                            Write($"Nie udało się zakończyć procesu legendary: {ex.Message}");
                        }

                        // Kill nie potwierdza zakończenia potomków - całą operację traktujemy jako niepewną.
                        return new LegendaryRunResult(-1, stderrLines, timedOut: true);
                    }
                }
                else
                {
                    await process.WaitForExitAsync();
                }
            }
            catch (Exception)
            {
                // Proces wystartował, a jego zakończenie jest niepotwierdzone - blokujemy kolejne komendy.
                LegendaryProcessGuard.MarkUnfinished();
                throw;
            }
            finally
            {
                // Operacja zakończona (lub przerwana) — podmiana pliku znów jest możliwa.
                LegendaryOperationGate.RegisterOperationEnd();
            }

            return new LegendaryRunResult(process.ExitCode, stderrLines);
        }

        /// <summary>
        /// Kończy proces legendary po przekroczeniu limitu czasu. Nie czeka bezterminowo -
        /// po nieudanym kill wraca, bo drzewo procesów mogło dalej działać.
        /// </summary>
        internal static async Task TerminateLegendaryProcessAsync(
            Func<bool> hasExited,
            Action kill,
            Func<CancellationToken, Task> waitForExitAsync,
            TimeSpan grace)
        {
            try
            {
                if (!hasExited())
                    kill();
            }
            catch
            {
                // proces mógł zakończyć się sam albo nie da się go ubić
            }

            using var graceTimeout = new CancellationTokenSource(grace);
            try
            {
                await waitForExitAsync(graceTimeout.Token);
            }
            catch (OperationCanceledException)
            {
                // Po nieudanym kill nie czekamy bezterminowo.
            }
            catch (Exception)
            {
                // Wyjątek z oczekiwania na koniec procesu nie może przerwać obsługi timeoutu -
                // i tak nie potwierdza, że drzewo procesów zakończyło pracę.
            }
        }

        private static Task TerminateLegendaryProcessAsync(Process process)
            => TerminateLegendaryProcessAsync(
                () => process.HasExited,
                () => process.Kill(entireProcessTree: true),
                token => process.WaitForExitAsync(token),
                TimeSpan.FromSeconds(5));
    }
}
