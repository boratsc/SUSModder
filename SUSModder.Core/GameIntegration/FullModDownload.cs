using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace SUSModder.Core.GameIntegration
{
    /// <summary>
    /// SUS-52: wspólna pętla pobierania archiwum w potokach instalacji pełnego moda (<see cref="ModManager"/>,
    /// <see cref="EpicVersionManager"/>, w tym legendary i manifesty, oraz <see cref="EpicModInstaller"/>).
    /// Tylko transport i zapis strumienia do pliku. Różnice potoków zostają u wołającego: klient HTTP i jego
    /// timeout, token, ponowienie przez dialog, SHA (także z nagłówka odpowiedzi), plik tymczasowy, mapowanie
    /// postępu, anulowanie i zamiana wyjątków na wynik.
    /// </summary>
    internal static class FullModDownload
    {
        private const int BufferSize = 8192;

        /// <summary>
        /// GET z odczytem samych nagłówków. 404 zwraca null bez wyjątku (potoki traktują go osobno),
        /// inny kod spoza 2xx rzuca <see cref="HttpRequestException"/>.
        /// </summary>
        /// <param name="authorization">Wartość nagłówka Authorization albo null. HttpClient usuwa go przy automatycznym przekierowaniu.</param>
        internal static async Task<HttpResponseMessage?> GetAsync(
            HttpClient client, string url, string? authorization, CancellationToken ct = default)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (authorization != null)
                request.Headers.Add("Authorization", authorization);

            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                response.Dispose();
                return null;
            }

            try
            {
                response.EnsureSuccessStatusCode();
            }
            catch
            {
                response.Dispose();
                throw;
            }
            return response;
        }

        /// <summary>
        /// Zapisuje strumień do pliku (nadpisuje). <paramref name="onProgress"/> dostaje liczbę pobranych bajtów
        /// po fragmencie, nie częściej niż co <paramref name="reportInterval"/> (Zero = po każdym fragmencie).
        /// Wyjątki (zerwane połączenie, anulowanie) przechodzą do wołającego; częściowy plik sprząta wołający.
        /// </summary>
        /// <returns>Liczba zapisanych bajtów.</returns>
        internal static async Task<long> CopyToFileAsync(
            Stream content, string filePath, TimeSpan reportInterval, Action<long>? onProgress, CancellationToken ct = default)
        {
            await using var file = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, useAsync: true);
            var buffer = new byte[BufferSize];
            long written = 0;
            int read;
            var lastReport = DateTime.Now;

            while ((read = await content.ReadAsync(buffer, 0, buffer.Length, ct)) != 0)
            {
                await file.WriteAsync(buffer, 0, read, ct);
                written += read;

                if (onProgress != null && (reportInterval == TimeSpan.Zero || DateTime.Now - lastReport > reportInterval))
                {
                    onProgress(written);
                    lastReport = DateTime.Now;
                }
            }

            return written;
        }
    }
}
