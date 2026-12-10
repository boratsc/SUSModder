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

                // Poprzedni proces legendary m├│g┼é prze┼╝y─ç timeout - kolejnych polece┼ä nie uruchamiamy,
                // dop├│ki nie potwierdzimy jego zako┼äczenia.
                if (LegendaryProcessGuard.IsBlocked())
                {
                    Write("Poprzedni proces legendary nadal dzia┼éa - kolejne polecenia legendary s─ů wstrzymane.");
                    return new LegendaryRunResult(
                        -1,
                        new[] { "Poprzedni proces legendary nadal dzia┼éa - operacja wstrzymana." },
                        timedOut: true);
                }

                var result = await _commandRunner(commandArguments, timeout, ForwardLegendaryOutput);

                if (result.TimedOut)
                {
                    Write($"legendary.exe przekroczy┼é limit czasu - operacja przerwana.");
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
                Write($"Wyst─ůpi┼é b┼é─ůd podczas uruchamiania legendary.exe: {ex.Message}");
                throw;
            }
        }

        /// <summary>
        /// Uruchamia legendary.exe jako proces. Limit czasu dotyczy wy┼é─ůcznie operacji od┼Ťwie┼╝ania
        /// metadanych - pe┼énej instalacji (pobieranie gry) nie ograniczamy arbitralnym timeoutem.
        /// </summary>
        private Task<LegendaryRunResult> RunLegendaryProcessAsync(
            string commandArguments,
            TimeSpan? timeout,
            Action<string, bool>? onOutput)
            => ExecuteLegendaryProcessAsync(legendaryPath, commandArguments, timeout, onOutput);

        /// <summary>
        /// Wykonuje komend─Ö legendary w procesie potomnym.
        /// </summary>
        /// <remarks>
        /// Ka┼╝de niepotwierdzone zako┼äczenie procesu, kt├│ry wystartowa┼é, oznacza stan niepewny
        /// (drzewo proces├│w mog┼éo dzia┼éa─ç dalej) - wtedy blokujemy kolejne komendy legendary.
        /// Proces, kt├│ry nie wystartowa┼é, niczego nie blokuje.
        /// </remarks>
        internal async Task<LegendaryRunResult> ExecuteLegendaryProcessAsync(
            string executablePath,
            string commandArguments,
            TimeSpan? timeout,
            Action<string, bool>? onOutput,
            string? legendaryConfigPath = null)
        {
            // Synchroniczna kontrola zaufania do pliku ÔÇö obcego EXE nie uruchamiamy.
            // Kontrola dotyczy wy┼é─ůcznie w┼éa┼Ťciwego narz─Ödzia; inne ┼Ťcie┼╝ki (np. testy) s─ů nietkni─Öte.
            bool isTool = IsLegendaryToolPath(executablePath);

            // Bramka chroni moment startu procesu przed r├│wnoleg┼é─ů podmian─ů pliku.
            // Trzymamy j─ů tylko do chwili rejestracji operacji ÔÇö d┼éugi proces nie blokuje podmiany
            // (podmiana rozpoznaje trwaj─ůc─ů operacj─Ö i odracza si─Ö, nie ubijaj─ůc procesu).
            using var gate = isTool
                ? await LegendaryOperationGate.AcquireAsync(CancellationToken.None)
                : null;

            if (isTool && !await EnsureToolIsRunnableAsync())
            {
                return new LegendaryRunResult(
                    -1,
                    new[] { "legendary.exe nie jest zaufany ÔÇö proces nie zosta┼é uruchomiony." });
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
            // potomnemu. Warto┼Ť─ç z otoczenia aplikacji ma pierwsze┼ästwo (ustawiana ┼Ťwiadomie przez u┼╝ytkownika).
            if (!string.IsNullOrWhiteSpace(legendaryConfigPath))
                psi.Environment["LEGENDARY_CONFIG_PATH"] = legendaryConfigPath;

            // Ten sam wariant, co proces produkcyjny: runner aplikacji dostaje konfiguracj─Ö, na kt├│rej legendary operuje.
            if (!isTool && _configCommandRunner != null)
            {
                return await _configCommandRunner!(executablePath, commandArguments, timeout, onOutput, legendaryConfigPath);
            }

            using var process = new Process
            {
                StartInfo = psi,
                EnableRaisingEvents = true
            };

            // Zbieraj stderr do analizy b┼é─Öd├│w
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
                process.Start();
            }
            catch (Exception ex)
            {
                // Proces nie wystartowa┼é - nic nie dzia┼éa w tle, wi─Öc blokada nie jest potrzebna.
                Write($"Nie uda┼éo si─Ö uruchomi─ç legendary.exe: {ex.Message}");
                return new LegendaryRunResult(-1, stderrLines);
            }

            // Rejestrujemy operacj─Ö ÔÇö podmiana pliku w trakcie pracy procesu jest odraczana
            // (ToolBusy), a nie realizowana si┼é─ů. Procesu nie ubijamy.
            LegendaryOperationGate.RegisterOperationStart();

            // Proces wystartowa┼é i jest zarejestrowany ÔÇö bramka podmiany mo┼╝e si─Ö ju┼╝ zwolni─ç.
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
                        Write($"legendary.exe przekroczy┼é limit {timeout.Value.TotalSeconds:0} s - ko┼äcz─Ö proces");
                        LegendaryProcessGuard.MarkUnfinished();
                        try
                        {
                            await TerminateLegendaryProcessAsync(process);
                        }
                        catch (Exception ex)
                        {
                            Write($"Nie uda┼éo si─Ö zako┼äczy─ç procesu legendary: {ex.Message}");
                        }

                        // Kill nie potwierdza zako┼äczenia potomk├│w - ca┼é─ů operacj─Ö traktujemy jako niepewn─ů.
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
                // Proces wystartowa┼é, a jego zako┼äczenie jest niepotwierdzone - blokujemy kolejne komendy.
                LegendaryProcessGuard.MarkUnfinished();
                throw;
            }
            finally
            {
                // Operacja zako┼äczona (lub przerwana) ÔÇö podmiana pliku zn├│w jest mo┼╝liwa.
                LegendaryOperationGate.RegisterOperationEnd();
            }

            return new LegendaryRunResult(process.ExitCode, stderrLines);
        }

        /// <summary>
        /// Ko┼äczy proces legendary po przekroczeniu limitu czasu. Nie czeka bezterminowo -
        /// po nieudanym kill wraca, bo drzewo proces├│w mog┼éo dalej dzia┼éa─ç.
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
                // proces m├│g┼é zako┼äczy─ç si─Ö sam albo nie da si─Ö go ubi─ç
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
                // Wyj─ůtek z oczekiwania na koniec procesu nie mo┼╝e przerwa─ç obs┼éugi timeoutu -
                // i tak nie potwierdza, ┼╝e drzewo proces├│w zako┼äczy┼éo prac─Ö.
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
