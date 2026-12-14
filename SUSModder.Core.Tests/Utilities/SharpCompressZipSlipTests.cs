using System.IO.Compression;
using System.Text;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Tests.Utilities;

/// <summary>SUS-71: ekstrakcja archiwów modów nie może zapisać poza katalogiem docelowym (zip-slip).</summary>
public sealed class SharpCompressZipSlipTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("relative")]
    [InlineData("absolute")]
    public async Task ExtractAsync_EntryOutsideDestination_IsNotWrittenOutside(string kind)
    {
        var destination = Path.Combine(_root, "dest");
        var outside = Path.Combine(_root, "evil.txt");
        var entryName = kind == "relative" ? "../evil.txt" : outside;
        var archivePath = Path.Combine(_root, "slip.zip");
        Directory.CreateDirectory(_root);
        using (var fs = File.Create(archivePath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(zip.CreateEntry("ok.txt").Open(), Encoding.UTF8)) w.Write("ok");
            using (var w = new StreamWriter(zip.CreateEntry(entryName).Open(), Encoding.UTF8)) w.Write("evil");
        }

        try
        {
            await new SharpCompressExtractor().ExtractAsync(
                archivePath, destination, ct: TestContext.Current.CancellationToken);
        }
        catch (Exception)
        {
            // Odrzucenie archiwum jest poprawną obroną; liczy się brak zapisu poza celem.
        }

        Assert.False(File.Exists(outside), "plik zapisany poza katalogiem docelowym");
        Assert.Empty(Directory.GetFiles(_root, "evil.txt", SearchOption.AllDirectories)
            .Where(p => !p.StartsWith(destination + Path.DirectorySeparatorChar, StringComparison.Ordinal)));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
