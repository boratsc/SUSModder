using System.Reflection;
using Microsoft.Extensions.Configuration;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.Core.Tests.Storage;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Utilities;
using Xunit;

namespace SUSModder.Core.Tests.GameIntegration;

public sealed class VanillaCacheSafetyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
    private readonly VanillaCacheService _cache = new();

    [Fact]
    public void MarkerlessLegacyCache_WithCompleteGameStructure_IsAccepted()
    {
        // Kompatybilność z cache sprzed markera: pełna struktura gry bez markera to nadal poprawny cache.
        var legacy = CreateCache();

        Assert.True(_cache.IsValidExtractedCache(legacy));
        Assert.False(File.Exists(Path.Combine(legacy, VanillaCacheService.CacheMarkerFileName)));
    }

    [Fact]
    public void MarkerlessLegacyCache_PreservesArchive()
    {
        // Stary cache można użyć, ale bez znacznika nie dowodzi ukończonego pobrania.
        var legacy = CreateCache();
        var archive = VanillaCacheService.GetArchivePath(_root, "test");
        File.WriteAllText(archive, "recoverable archive");

        Assert.False(_cache.TryDeleteArchiveWhenExtractedCacheValid(_root, "test"));
        Assert.True(File.Exists(archive));
        Assert.Equal("game", File.ReadAllText(Path.Combine(legacy, "Among Us.exe")));
    }

    [Fact]
    public void Copy_NonEmptyTarget_PreservesTargetAndCache()
    {
        var source = CreateCache();
        var target = Path.Combine(_root, "target");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "sentinel"), "keep");

        Assert.Throws<IOException>(() => _cache.CopyExtractedToTarget(source, target));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(target, "sentinel")));
        Assert.Equal("game", File.ReadAllText(Path.Combine(source, "Among Us.exe")));
    }

    [Fact]
    public void Copy_EmptyTarget_CopiesCache()
    {
        var source = CreateCache();
        var target = Path.Combine(_root, "target");
        Directory.CreateDirectory(target);

        _cache.CopyExtractedToTarget(source, target);

        Assert.Equal("game", File.ReadAllText(Path.Combine(target, "Among Us.exe")));
    }

    [Fact]
    public void CopyDirectory_ExistingFileCollision_DoesNotOverwriteUserData()
    {
        var source = CreateCache();
        var target = Path.Combine(_root, "collision");
        Directory.CreateDirectory(target);
        var userFile = Path.Combine(target, "Among Us.exe");
        File.WriteAllText(userFile, "user data");

        Assert.Throws<IOException>(() => VanillaCacheService.CopyDirectory(source, target));
        Assert.Equal("user data", File.ReadAllText(userFile));
    }

    [Fact]
    public void CopyDirectory_TargetJunction_DoesNotWriteOutsideTarget()
    {
        var source = CreateCache();
        var outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        var target = Path.Combine(_root, "target-link");
        if (!StorageSizeMeasurementServiceTests.TryCreateJunction(outside, target))
        {
            Assert.Skip("System nie pozwala utworzyć junctiona w środowisku testowym.");
            return;
        }

        try
        {
            Assert.Throws<IOException>(() => VanillaCacheService.CopyDirectory(source, target));
            Assert.False(File.Exists(Path.Combine(outside, "Among Us.exe")));
        }
        finally
        {
            StorageSizeMeasurementServiceTests.TryDeleteJunction(target);
        }
    }

    [Fact]
    public void CopyDirectory_AncestorJunction_DoesNotWriteOutsideTarget()
    {
        var source = CreateCache();
        var outside = Path.Combine(_root, "outside-parent");
        Directory.CreateDirectory(outside);
        var link = Path.Combine(_root, "parent-link");
        if (!StorageSizeMeasurementServiceTests.TryCreateJunction(outside, link))
        {
            Assert.Skip("System nie pozwala utworzyć junctiona w środowisku testowym.");
            return;
        }

        try
        {
            var target = Path.Combine(link, "new-target");
            var error = Record.Exception(() => VanillaCacheService.CopyDirectory(source, target));
            Assert.False(File.Exists(Path.Combine(outside, "new-target", "Among Us.exe")),
                "Copying through an ancestor junction must not write outside the target.");
            Assert.IsAssignableFrom<IOException>(error);
        }
        finally
        {
            StorageSizeMeasurementServiceTests.TryDeleteJunction(link);
        }
    }

    [Fact]
    public async Task Fallback_CopyFailure_PreservesArchiveAndCache_WithoutRetry()
    {
        var source = CreateCache();
        var archive = VanillaCacheService.GetArchivePath(_root, "test");
        File.WriteAllBytes(archive, new byte[1000]);
        var target = Path.Combine(_root, "target");
        File.WriteAllText(target, "sentinel");
        var confirmations = 0;
        var callbacks = new ModManagerUserCallbacks
        {
            ConfirmAsync = (_, _) => { confirmations++; return Task.FromResult(true); }
        };
        var provider = new SteamVanillaProvider(new ConfigurationBuilder().Build());
        var method = typeof(SteamVanillaProvider).GetMethod("AcquireViaFallback7zAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var task = (Task<VanillaAcquireResult>)method.Invoke(provider, new object?[]
        {
            "test", "test", _root, source, target, null, new ProgressReporter(), new NullDiagnosticsOutput(), callbacks, CancellationToken.None, null, false
        })!;

        await Assert.ThrowsAsync<IOException>(() => task);
        Assert.Equal("sentinel", File.ReadAllText(target));
        Assert.Equal(1000, new FileInfo(archive).Length);
        Assert.Equal("game", File.ReadAllText(Path.Combine(source, "Among Us.exe")));
        Assert.Equal(0, confirmations);
    }

    [Fact]
    public async Task Fallback_SourceReadFailure_PreservesArchiveAndCache()
    {
        var source = CreateCache();
        var archive = VanillaCacheService.GetArchivePath(_root, "test");
        File.WriteAllBytes(archive, new byte[1000]);
        var target = Path.Combine(_root, "target");
        var provider = new SteamVanillaProvider(new ConfigurationBuilder().Build());
        var method = typeof(SteamVanillaProvider).GetMethod("AcquireViaFallback7zAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        using var locked = new FileStream(Path.Combine(source, "Among Us.exe"), FileMode.Open, FileAccess.Read, FileShare.None);
        var task = (Task<VanillaAcquireResult>)method.Invoke(provider, new object?[]
        {
            "test", "test", _root, source, target, null, new ProgressReporter(), new NullDiagnosticsOutput(), new ModManagerUserCallbacks(), CancellationToken.None, null, false
        })!;

        await Assert.ThrowsAsync<IOException>(() => task);
        Assert.True(File.Exists(archive));
        Assert.True(File.Exists(Path.Combine(source, "Among Us.exe")));
    }

    private string CreateCache()
    {
        var source = VanillaCacheService.GetExtractedPath(_root, "test");
        Directory.CreateDirectory(Path.Combine(source, "Among Us_Data"));
        File.WriteAllText(Path.Combine(source, "Among Us.exe"), "game");
        return source;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private sealed class ProgressReporter : IProgressReporter
    {
        public void Report(int percent, string? message = null) { }
    }
}
