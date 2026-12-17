using System.Collections.Concurrent;
using System.Text;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.GameIntegration.Steam;

namespace SUSModder.Core.Tests.GameIntegration;

public class DepotDownloaderRunnerTests
{
    [Fact]
    public async Task PumpStreamAsync_ConcurrentStreams_PreserveLogAndCounts()
    {
        const int count = 500;
        var runner = new DepotDownloaderRunner();
        var state = new DepotDownloaderRunner.StreamPumpState();
        var output = new StringBuilder();
        var counts = new ConcurrentBag<int>();
        runner.OnProgress = progress => counts.Add(progress.FilesDownloaded);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = string.Concat(Enumerable.Range(0, count).Select(i => $"[+] a{i}\n"));
        var second = string.Concat(Enumerable.Range(0, count).Select(i => $"[+] b{i}\n"));

        async Task Pump(string text)
        {
            await gate.Task;
            using var stream = new MemoryStream(Encoding.ASCII.GetBytes(text));
            await runner.PumpStreamAsync(stream, output, null, "[test]", CancellationToken.None, state, () => { });
        }

        var tasks = new[] { Task.Run(() => Pump(first)), Task.Run(() => Pump(second)) };
        gate.SetResult();
        await Task.WhenAll(tasks);

        Assert.Equal(Enumerable.Range(1, count * 2), counts.Order());
        Assert.Equal(first.Concat(second).Order(), output.ToString().Order());
    }

    [Fact]
    public async Task PumpStreamAsync_ConcurrentPrompts_CloseInputOnce()
    {
        var runner = new DepotDownloaderRunner();
        var state = new DepotDownloaderRunner.StreamPumpState();
        var output = new StringBuilder();
        var closes = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task Pump()
        {
            await gate.Task;
            using var stream = new MemoryStream(Encoding.ASCII.GetBytes("Two-factor code:"));
            await runner.PumpStreamAsync(stream, output, null, "[test]", CancellationToken.None, state,
                () => Interlocked.Increment(ref closes));
        }

        var tasks = new[] { Task.Run(Pump), Task.Run(Pump) };
        gate.SetResult();
        await Task.WhenAll(tasks);

        Assert.Equal(1, closes);
        Assert.Equal("Two-factor code:Two-factor code:", output.ToString());
    }

    [Fact]
    public void BuildArgs_WithManifestAndSavedToken_IncludesManifestAndDepot()
    {
        var args = DepotDownloaderRunner.BuildArgs(@"C:\cache\2026317", "1234567890", useQrAuth: false);

        Assert.Contains("-app", args);
        Assert.Contains(DepotDownloaderRunner.SteamAppId, args);
        Assert.Contains("-depot", args);
        Assert.Contains(DepotDownloaderRunner.SteamDepotId, args);
        Assert.Contains("-manifest", args);
        Assert.Contains("1234567890", args);
        Assert.Contains(@"C:\cache\2026317", args);
        Assert.DoesNotContain("-password", args);
    }

    [Fact]
    public void BuildArgs_QrAuth_UsesQrFlagWithoutUsername()
    {
        var args = DepotDownloaderRunner.BuildArgs(@"C:\cache", "999", useQrAuth: true);

        Assert.Contains("-qr", args);
        Assert.Contains("-remember-password", args);
        Assert.DoesNotContain("-username", args);
        Assert.DoesNotContain("-password", args);
    }

    [Fact]
    public void TryExtractQrBlock_RecognizesOemEncodedAsciiQr()
    {
        var encoding = DepotDownloaderRunner.ResolveProcessOutputEncoding();
        var sampleLine = encoding.GetString(new byte[] { 0xDB, 0xDB, 0xDB, 0x20, 0xDB, 0xDB, 0xDB, 0xDB, 0x20, 0xDB, 0xDB, 0xDB });
        var lines = new[]
        {
            "Use the Steam Mobile App to sign in with this QR code:",
            sampleLine,
            sampleLine,
            sampleLine,
            "Done!"
        };

        Assert.True(DepotDownloaderRunner.TryExtractQrBlock(lines, out var qrBlock));
        Assert.Contains("█", qrBlock);
    }

    [Fact]
    public void TryExtractQrBlock_RecognizesUnicodeBlockGlyphs()
    {
        var lines = new[]
        {
            "Use the Steam Mobile App to sign in with this QR code:",
            "█████████████  ██  ████  ████    ████  █████████████",
            "██          ██    ████████  ████████    ██          ██",
            "██████████████  ██  ██  ██  ██  ██  ██  ██████████████",
        };

        Assert.True(DepotDownloaderRunner.TryExtractQrBlock(lines, out var qrBlock));
        Assert.Contains("█████████████", qrBlock);
    }
}

public class AmongUsVersionHelperTests
{
    [Theory]
    [InlineData("2026-3-17", "2026317")]
    [InlineData("2026.3.17", "2026317")]
    public void ToStorageVersion_Normalizes(string input, string expected)
    {
        Assert.Equal(expected, AmongUsVersionHelper.ToStorageVersion(input));
    }

    [Theory]
    [InlineData("2026-3-17", "2026-3-17")]
    [InlineData("2026.3.17", "2026-3-17")]
    [InlineData("2026317", "2026-3-17")]
    public void NormalizeAmongVersion_ParsesCommonFormats(string input, string expected)
    {
        Assert.Equal(expected, AmongUsVersionHelper.NormalizeAmongVersion(input));
    }
}
