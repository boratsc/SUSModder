using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using Xunit;

namespace SUSModder.Core.Tests.Services;

public class DllModificationServiceMapTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InstallOrUninstall_PreservesConcurrentMapMutation(bool uninstall)
    {
        var root = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var dll = new ModConfiguration { Id = -1, ModName = "Alpha", ModVersion = "2", GitHubRepoOrLink = "https://example.test/Alpha.dll", DllInstallPath = "plugins" };
            var target = new ModConfiguration { ModName = "Full", InstallPath = root };
            var map = new InstallationMap();
            if (uninstall)
            {
                map.InstalledDlls.Add(new DllModInstallation { ModId = -1, ModName = "Alpha" });
                Directory.CreateDirectory(Path.Combine(root, "BepInEx", "plugins"));
                await File.WriteAllTextAsync(Path.Combine(root, "BepInEx", "plugins", "Alpha.dll"), "dll");
            }
            await InstallationMapManager.SaveInstallationMapAsync(root, map);
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var first = Task.Run(() => InstallationMapManager.UpdateInstallationMapAsync(root, current =>
            {
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
                current.InstalledDlls.Add(new DllModInstallation { ModId = -2, ModName = "Beta" });
                return true;
            }));
            try
            {
                Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
                var fileDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var log = new TestLog(line => { if (line.Contains("DLL " + (uninstall ? "uninstallation" : "installation") + " completed successfully")) fileDone.TrySetResult(true); });
                using var http = new HttpClient(new FakeHandler());
                var service = new DllModificationService(new ConfigService(), log, http);
                var operation = uninstall
                    ? RunUninstall(service, dll, target)
                    : RunInstall(service, dll, target);
                await fileDone.Task.WaitAsync(TimeSpan.FromSeconds(10));
                release.Set();
                Assert.Equal(InstallationMapManager.UpdateStatus.Updated, await first);
                Assert.True(await operation);
                var result = (await InstallationMapManager.LoadInstallationMapAsync(root))!;
                Assert.Contains(result.InstalledDlls, item => item.ModId == -2);
                Assert.Equal(!uninstall, result.InstalledDlls.Exists(item => item.ModId == -1));
            }
            finally { release.Set(); await first; }
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task MissingOrCorruptMap_DoesNotChangeFileOperationContract(bool uninstall, bool corrupt)
    {
        var root = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var mapPath = Path.Combine(root, ".susmodder-install.json");
            if (corrupt) await File.WriteAllTextAsync(mapPath, "{");
            var dll = new ModConfiguration { Id = -1, ModName = "Alpha", ModVersion = "2", GitHubRepoOrLink = "https://example.test/Alpha.dll", DllInstallPath = "plugins" };
            var target = new ModConfiguration { ModName = "Full", InstallPath = root };
            var dllPath = Path.Combine(root, "BepInEx", "plugins", "Alpha.dll");
            if (uninstall)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dllPath)!);
                await File.WriteAllTextAsync(dllPath, "dll");
            }
            var log = new TestLog();
            using var http = new HttpClient(new FakeHandler());
            var service = new DllModificationService(new ConfigService(), log, http);
            Assert.True(uninstall ? await RunUninstall(service, dll, target) : await RunInstall(service, dll, target));
            Assert.Equal(!uninstall, File.Exists(dllPath));
            Assert.Contains(log.Lines, line => line.Contains(corrupt ? "Nie udało się zaktualizować Installation Map" : "Brak Installation Map"));
            if (corrupt) Assert.Equal("{", await File.ReadAllTextAsync(mapPath));
            else Assert.False(File.Exists(mapPath));
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task<bool> RunInstall(DllModificationService service, ModConfiguration dll, ModConfiguration target) =>
        await service.InstallDllToModAsync(dll, target, "steam") != null;

    private static Task<bool> RunUninstall(DllModificationService service, ModConfiguration dll, ModConfiguration target) =>
        service.UninstallDllFromModAsync(dll, target, "steam");

    private sealed class FakeHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 1, 2, 3 }) });
    }

    private sealed class TestLog(Action<string>? onWrite = null) : IDiagnosticsOutput
    {
        public List<string> Lines { get; } = new();
        public void Write(string line) { Lines.Add(line); onWrite?.Invoke(line); }
    }
}
