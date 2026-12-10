namespace SUSModder.Core.Storage;

/// <summary>
/// Punkt rozszerzenia dla skanowania systemu plików. Umożliwia testy deterministyczne
/// (błędy dostępu, znikające pliki) bez ingerencji w uprawnienia systemowe.
/// Wyliczenie jest strumieniowe — katalog nie jest materializowany w całości.
/// </summary>
internal interface IStorageFileSystemProbe
{
    /// <summary>
    /// Zwraca wpisy katalogu asynchronicznie (strumieniowo).
    /// Może rzucić wyjątek dostępu/braku I/O przy pierwszym pobraniu wpisu.
    /// </summary>
    IEnumerable<FileSystemInfo> EnumerateEntries(string directoryPath, CancellationToken cancellationToken);

    /// <summary>Zwraca atrybuty wpisu. Może rzucić wyjątek, gdy wpis zniknął.</summary>
    FileAttributes GetAttributes(FileSystemInfo entry);

    /// <summary>Zwraca logiczną długość pliku. Może rzucić wyjątek, gdy plik zniknął lub jest niedostępny.</summary>
    long GetFileLength(FileInfo file);
}

/// <summary>Domyślna implementacja probe'u oparta o standardowe API .NET.</summary>
internal sealed class DefaultStorageFileSystemProbe : IStorageFileSystemProbe
{
    public static readonly DefaultStorageFileSystemProbe Instance = new();

    public IEnumerable<FileSystemInfo> EnumerateEntries(string directoryPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var enumerator = new DirectoryInfo(directoryPath).EnumerateFileSystemInfos().GetEnumerator();
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!enumerator.MoveNext())
                    yield break;

                yield return enumerator.Current;
            }
        }
        finally
        {
            enumerator.Dispose();
        }
    }

    public FileAttributes GetAttributes(FileSystemInfo entry) => entry.Attributes;

    public long GetFileLength(FileInfo file) => file.Length;
}
