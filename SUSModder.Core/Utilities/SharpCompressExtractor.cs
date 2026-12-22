using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace SUSModder.Core.Utilities;

/// <summary>
/// Ekstrakcja archiwów oparta na SharpCompress.
/// Obsługuje 7z (z hasłem), ZIP, RAR i inne formaty.
/// </summary>
/// <remarks>
/// <para>
/// Ekstrakcja jest w pełni synchroniczna (CPU-bound LZMA), uruchamiana na ThreadPool
/// przez <c>Task.Run</c>. Wybór ścieżki zależy od <c>archive.IsSolid</c>:
/// </para>
/// <list type="bullet">
///   <item><description><b>Solid (7z)</b> — <c>ExtractAllEntries()</c> zwraca <c>IReader</c>,
///   który utrzymuje jeden kontekst dekompresji (O(n)).</description></item>
///   <item><description><b>Non-solid (ZIP)</b> — iteracja <c>archive.Entries</c> z per-entry
///   <c>WriteToDirectory</c>, każdy wpis niezależny (O(n)).</description></item>
///   <item><description><b>Skompresowany TAR</b> — <c>ReaderFactory.OpenReader</c>,
///   osobny przebieg dla sum postępu i osobny dla ekstrakcji (O(n)).</description></item>
///   <item><description>W obu ścieżkach progres raportowany per-plik z bajtami
///   i licznikiem plików.</description></item>
/// </list>
/// <para>
/// Unikamy per-entry <c>archive.Entries[i].WriteToDirectory</c> dla solid 7z, bo to
/// O(n²) — każdy wpis dekompresuje od początku bloku.
/// </para>
/// </remarks>
public class SharpCompressExtractor
{
    // Od SharpCompress 0.50.9 limit słownika LZMA2 to 64 MiB, a archiwum vanilli (7z z naszego serwera, zaufane) ma 64 MiB + 44 B.
    // Ustawienie jest globalne dla procesu i musi nastąpić przed otwarciem archiwum.
    static SharpCompressExtractor() => SharpCompress.Common.DictionarySizeLimits.Lzma2 = 256L << 20;

    /// <summary>Rozpakowuje archiwum do wskazanego katalogu.</summary>
    public async Task ExtractAsync(
        string archivePath,
        string extractPath,
        string? password = null,
        IProgress<ExtractionProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(extractPath);

        if (!File.Exists(archivePath))
            throw new FileNotFoundException("Archiwum nie istnieje.", archivePath);

        Directory.CreateDirectory(extractPath);

        var options = new ExtractionOptions
        {
            ExtractFullPath = true,
            Overwrite = true,
            PreserveFileTime = true
        };

        var readerOptions = new ReaderOptions
        {
            Password = password,
            LeaveStreamOpen = true, // strumienie otwieramy i zamykamy sami: wyjątek przy nierozpoznanym formacie nie może zostawić uchwytu (Windows: nie da się skasować katalogu temp)
            LookForHeader = true
        };

        // CPU-bound LZMA → ThreadPool (Task.Run zamiast async API)
        await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            // SharpCompress 0.50 no longer exposes compressed TARs through IArchive.
            // Keep content-based detection (downloads need not retain their extension).
            bool isTarLike;
            using (var probe = File.OpenRead(archivePath))
                isTarLike = ArchiveFactory.GetArchiveInformation(probe, readerOptions) is null;
            if (isTarLike)
            {
                ExtractStreamingTar(archivePath, extractPath, readerOptions, options, progress, ct);
                return;
            }

            using var archiveStream = File.OpenRead(archivePath);
            using var archive = ArchiveFactory.OpenArchive(archiveStream, readerOptions);

            // Pre-compute całkowity rozmiar i liczbę plików
            long totalBytes = archive.TotalUncompressedSize;
            long totalFiles = archive.Entries.Count(e => !e.IsDirectory);

            ct.ThrowIfCancellationRequested();
            progress?.Report(new ExtractionProgress(0, totalBytes));

            long extractedBytes = 0;
            int fileIndex = 0;

            if (archive.IsSolid)
            {
                // Solid archive (7z) — ExtractAllEntries zwraca IReader, który utrzymuje
                // jeden kontekst dekompresji (O(n)). MoveToNextEntry + WriteEntryToDirectory
                // raportuje progres per-plik.
                using var reader = archive.ExtractAllEntries();
                ExtractReader(reader, extractPath, options, totalBytes, totalFiles, progress, ct);
            }
            else
            {
                // Non-solid (ZIP) — każdy entry jest niezależny, WriteToDirectory na każdym = O(n)
                foreach (var entry in archive.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!entry.IsDirectory)
                    {
                        fileIndex++;
                        progress?.Report(new ExtractionProgress(
                            extractedBytes, totalBytes, entry.Key));

                        InstallPathWriteHelper.RunWithWriteRetry(
                            () =>
                            {
                                if (WindowsSafeTarget(extractPath, entry.Key) is { } target)
                                    entry.WriteToFile(target, options);
                                else
                                    entry.WriteToDirectory(extractPath, options);
                            },
                            extractPath,
                            entry.Key);

                        extractedBytes += entry.Size;
                        progress?.Report(new ExtractionProgress(
                            extractedBytes, totalBytes,
                            $"({fileIndex}/{totalFiles}) {entry.Key}"));
                    }
                }
            }

            progress?.Report(new ExtractionProgress(
                totalBytes, totalBytes));

        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Windows obcina spacje i kropki z końca nazw, przez co pliki z katalogu "TouMira-x64-Release " (ToU Mira 1.8.0)
    /// znikały po rozpakowaniu. Zwraca ścieżkę bez nich albo null, gdy nazwa wpisu tego nie wymaga (zwykła ekstrakcja).
    /// </summary>
    private static string? WindowsSafeTarget(string extractPath, string? key)
    {
        if (string.IsNullOrEmpty(key))
            return null;

        var segments = key.Split('/', '\\');
        var trimmed = segments.Select(s => s is "." or ".." ? s : s.TrimEnd(' ', '.')).ToArray();
        if (segments.SequenceEqual(trimmed))
            return null;

        // Nazwa z samych spacji i kropek (np. ".. ") nie ma bezpiecznego odpowiednika.
        var root = Path.GetFullPath(extractPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var target = Path.GetFullPath(Path.Combine(root, Path.Combine(trimmed)));
        if (segments.Where((s, i) => s.Length > 0 && trimmed[i].Length == 0).Any()
            || !target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidFormatException($"Niebezpieczna ścieżka w archiwum: '{key}'.");

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        return target;
    }

    private static void ExtractStreamingTar(
        string archivePath,
        string extractPath,
        ReaderOptions readerOptions,
        ExtractionOptions options,
        IProgress<ExtractionProgress>? progress,
        CancellationToken ct)
    {
        long totalBytes = 0;
        long totalFiles = 0;
        // As with archive.Entries, enumerate once for accurate progress totals.
        using (var counterStream = File.OpenRead(archivePath))
        using (var counter = ReaderFactory.OpenReader(counterStream, readerOptions))
        {
            if (counter.Type != ArchiveType.Tar)
                throw new InvalidFormatException("Unsupported archive format.");

            while (counter.MoveToNextEntry())
            {
                ct.ThrowIfCancellationRequested();
                if (!counter.Entry.IsDirectory)
                {
                    totalBytes += counter.Entry.Size;
                    totalFiles++;
                }
            }
        }

        ct.ThrowIfCancellationRequested();
        progress?.Report(new ExtractionProgress(0, totalBytes));
        using var readerStream = File.OpenRead(archivePath);
        using var reader = ReaderFactory.OpenReader(readerStream, readerOptions);
        ExtractReader(reader, extractPath, options, totalBytes, totalFiles, progress, ct);
        progress?.Report(new ExtractionProgress(
            totalBytes, totalBytes));
    }

    private static void ExtractReader(
        IReader reader,
        string extractPath,
        ExtractionOptions options,
        long totalBytes,
        long totalFiles,
        IProgress<ExtractionProgress>? progress,
        CancellationToken ct)
    {
        long extractedBytes = 0;
        int fileIndex = 0;
        while (reader.MoveToNextEntry())
        {
            ct.ThrowIfCancellationRequested();
            if (reader.Entry.IsDirectory)
                continue;

            fileIndex++;
            progress?.Report(new ExtractionProgress(extractedBytes, totalBytes, reader.Entry.Key));
            InstallPathWriteHelper.RunWithWriteRetry(
                () =>
                {
                    if (WindowsSafeTarget(extractPath, reader.Entry.Key) is { } target)
                        reader.WriteEntryToFile(target, options);
                    else
                        reader.WriteEntryToDirectory(extractPath, options);
                },
                extractPath,
                reader.Entry.Key);
            extractedBytes += reader.Entry.Size;
            progress?.Report(new ExtractionProgress(
                extractedBytes, totalBytes, $"({fileIndex}/{totalFiles}) {reader.Entry.Key}"));
        }
    }
}
