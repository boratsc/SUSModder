using System.IO.Compression;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.GameIntegration;

namespace SUSModder.Core.Tests.GameIntegration;

/// <summary>
/// ToU Mira 1.8.0: katalog główny archiwum to "TouMira-x64-Release " (spacja na końcu). Windows obcina końcowe spacje
/// i kropki w nazwach, więc rozpakowanie musi dać pełny overlay, a nie zgubić pliki.
/// </summary>
public class FullModArchiveTrailingSpaceTests
{
    [Theory]
    [InlineData("TouMira-x64-Release ", false)]
    [InlineData("TouMira-x64-Release ", true)]
    [InlineData("TouMira-x64-Release", false)]
    public async Task RootFolderWithTrailingSpace_ResolvesOverlayWithFiles(string rootName, bool strict)
    {
        var temp = Directory.CreateTempSubdirectory("sus-trailing-").FullName;
        try
        {
            var zip = Path.Combine(temp, "mod.zip");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                archive.CreateEntry($"{rootName}/");
                foreach (var file in new[] { "winhttp.dll", "doorstop_config.ini", "BepInEx/plugins/TownOfUsMira.dll", "dotnet/coreclr.dll" })
                {
                    using var writer = new StreamWriter(archive.CreateEntry($"{rootName}/{file}").Open());
                    writer.Write(file);
                }
            }

            var result = await FullModArchive.ExtractOverlayAsync(zip, temp, temp, strict, new NullOutput());

            Assert.Equal(FullModArchive.ExtractFailure.None, result.Failure);
            Assert.True(File.Exists(Path.Combine(result.SourcePath!, "winhttp.dll")), $"no winhttp.dll in '{result.SourcePath}'");
            Assert.True(File.Exists(Path.Combine(result.SourcePath!, "BepInEx", "plugins", "TownOfUsMira.dll")));
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    private sealed class NullOutput : IDiagnosticsOutput
    {
        public void Write(string message) { }
    }
}
