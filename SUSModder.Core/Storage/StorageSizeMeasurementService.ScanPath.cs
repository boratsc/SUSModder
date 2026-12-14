using System.Collections.Concurrent;
using System.Diagnostics;

namespace SUSModder.Core.Storage;

public sealed partial class StorageSizeMeasurementService
{
    private StorageSizeResult ScanPath(string path, string? trustedRoot, CancellationToken token)
    {
        var stopwatch = Stopwatch.StartNew();

        // Kontrakt „no-follow”: ścieżka przez reparse point nigdy nie jest mierzona.
        if (StorageLinkBoundary.IsLinkPath(path, trustedRoot, out var linkPath))
        {
            stopwatch.Stop();
            return StorageSizeResult.Unavailable(path, StorageSizeErrorCode.PathIsLink, $"link_path:{linkPath}");
        }

        if (File.Exists(path))
        {
            try
            {
                var length = new FileInfo(path).Length;
                stopwatch.Stop();
                return new StorageSizeResult
                {
                    RootPath = path,
                    LogicalBytes = length,
                    State = StorageSizeState.Complete,
                    ErrorCode = StorageSizeErrorCode.None,
                    FileCount = 1,
                    DirectoryCount = 0,
                    HasMeasuredValue = true,
                    MeasuredAtUtc = DateTimeOffset.UtcNow,
                    Duration = stopwatch.Elapsed
                };
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                return StorageSizeResult.Unavailable(path, StorageSizeErrorCode.IoError, ex.Message);
            }
        }

        DirectoryInfo rootInfo;
        try
        {
            rootInfo = new DirectoryInfo(path);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            return StorageSizeResult.Unavailable(path, StorageSizeErrorCode.PathInvalid, ex.Message);
        }

        if (!rootInfo.Exists)
        {
            stopwatch.Stop();
            return StorageSizeResult.Unavailable(path, StorageSizeErrorCode.PathNotFound, "directory_not_found");
        }

        long bytes = 0;
        var fileCount = 0;
        var directoryCount = 1;
        var skipped = 0;
        var skippedReparsePoints = 0;
        var errorCode = StorageSizeErrorCode.None;
        string? diagnostic = null;
        var rootFailed = false;

        var pending = new Stack<string>();
        pending.Push(path);

        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();

            var current = pending.Pop();
            var isRoot = string.Equals(current, path, StringComparison.OrdinalIgnoreCase);

            IEnumerator<FileSystemInfo>? enumerator = null;
            try
            {
                enumerator = _probe.EnumerateEntries(current, token).GetEnumerator();

                while (true)
                {
                    token.ThrowIfCancellationRequested();

                    bool moved;
                    try
                    {
                        moved = enumerator.MoveNext();
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        skipped++;
                        errorCode = StorageSizeErrorCode.AccessDenied;
                        diagnostic ??= ex.Message;
                        rootFailed = isRoot;
                        break;
                    }
                    catch (DirectoryNotFoundException)
                    {
                        skipped++;
                        errorCode = StorageSizeErrorCode.IoError;
                        diagnostic ??= "directory_missing";
                        rootFailed = isRoot;
                        break;
                    }
                    catch (IOException ex)
                    {
                        skipped++;
                        errorCode = StorageSizeErrorCode.IoError;
                        diagnostic ??= ex.Message;
                        rootFailed = isRoot;
                        break;
                    }

                    if (!moved)
                        break;

                    var entry = enumerator.Current;

                    FileAttributes attributes;
                    try
                    {
                        attributes = _probe.GetAttributes(entry);
                    }
                    catch (FileNotFoundException)
                    {
                        skipped++;
                        errorCode = StorageSizeErrorCode.IoError;
                        diagnostic ??= "entry_missing";
                        continue;
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        skipped++;
                        errorCode = StorageSizeErrorCode.AccessDenied;
                        diagnostic ??= ex.Message;
                        continue;
                    }
                    catch (IOException ex)
                    {
                        skipped++;
                        errorCode = StorageSizeErrorCode.IoError;
                        diagnostic ??= ex.Message;
                        continue;
                    }

                    if (attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        // Junction / symlink — nigdy nie podążamy (pętle i obce drzewa).
                        skipped++;
                        skippedReparsePoints++;
                        continue;
                    }

                    if (attributes.HasFlag(FileAttributes.Directory))
                    {
                        directoryCount++;
                        pending.Push(entry.FullName);
                        continue;
                    }

                    if (entry is not FileInfo fileInfo)
                        continue;

                    try
                    {
                        bytes += _probe.GetFileLength(fileInfo);
                        fileCount++;
                    }
                    catch (FileNotFoundException)
                    {
                        skipped++;
                        errorCode = StorageSizeErrorCode.IoError;
                        diagnostic ??= "file_missing";
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        skipped++;
                        errorCode = StorageSizeErrorCode.AccessDenied;
                        diagnostic ??= ex.Message;
                    }
                    catch (IOException ex)
                    {
                        skipped++;
                        errorCode = StorageSizeErrorCode.IoError;
                        diagnostic ??= ex.Message;
                    }
                }
            }
            finally
            {
                enumerator?.Dispose();
            }

            if (rootFailed)
                break;
        }

        stopwatch.Stop();

        if (rootFailed)
        {
            // Niedostępność korzenia nie jest zerem — pomiar jest niemożliwy.
            return StorageSizeResult.Unavailable(
                path,
                errorCode == StorageSizeErrorCode.None ? StorageSizeErrorCode.IoError : errorCode,
                diagnostic);
        }

        return new StorageSizeResult
        {
            RootPath = path,
            LogicalBytes = bytes,
            State = skipped > 0 ? StorageSizeState.Partial : StorageSizeState.Complete,
            ErrorCode = errorCode,
            FileCount = fileCount,
            DirectoryCount = directoryCount,
            SkippedEntryCount = skipped,
            SkippedReparsePointCount = skippedReparsePoints,
            HasMeasuredValue = true,
            MeasuredAtUtc = DateTimeOffset.UtcNow,
            Duration = stopwatch.Elapsed,
            DiagnosticMessage = diagnostic
        };
    }
}
