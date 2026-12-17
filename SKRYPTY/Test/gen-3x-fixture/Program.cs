using Microsoft.Extensions.Configuration;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Models;

// Zapisuje bazę dokładnie tak, jak robi to SUSModder 3.1.5 (jego własny kod Core), do %APPDATA%\SUSModder (HOME na Linuksie).
var db = new DatabaseService();
await db.InitializeAsync();

var settings = new UserSettingsRepository(db);
settings.SaveSettings(new UserSettings
{
    Mode = "steam", Theme = "pink", Language = "pl", TelemetryEnabled = false,
    ModsInstallPath = @"D:\Gry\Mody AU", LicenseAccepted = true, FirstRunDate = "2026-06-01T10:00:00Z",
    UpdateChannel = "beta", VanillaInstallPath = @"C:\Program Files (x86)\Steam\steamapps\common\Among Us",
    LastSeenVersion = "3.1.5", MinimizeToTray = false, ModPacksEnabled = true, ModPackShareCreatorName = "Tester 3x",
    ChatRulesAcknowledgedVersion = 1, LegendaryUsePinned = false, LegendaryReleaseTag = "0.20.0",
});

var cfg = new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Configuration:ApiV2BaseUrl"] = "https://susmodder.app/api/v2" }).Build();
var modList = new List<ModConfiguration>();
var mods = new ModRepository(db, new SUSModder.Core.Api.SUSModderApiClient(cfg, new Diag()));
modList.Add(new ModConfiguration { Id = 1, ModName = "Town of Us", ModType = "full", ModVersion = "5.1.0", AmongVersion = "2025.9.9", GitHubRepoOrLink = "https://example.test/tou.zip", InstallPath = @"D:\Gry\Mody AU\Town of Us", LastUpdated = new DateTime(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc) });
modList.Add(new ModConfiguration { Id = 10, ModName = "CrowdedMod", ModType = "dll", ModVersion = "2.11.0", AmongVersion = "2025.9.9", GitHubRepoOrLink = "https://example.test/crowded.dll", DllInstallPath = @"D:\Gry\Mody AU\Town of Us\BepInEx\plugins" });

await mods.ApplyRemoteCatalogAsync(modList);

var inst = new ModInstanceRepository(db);
var now = "2026-10-01T12:00:00Z";
inst.AddInstance(new ModInstance { InstanceId = "11111111-1111-1111-1111-111111111111", DisplayName = "Moje ToU", BaseModId = 1, BaseModName = "Town of Us", FullModVersion = "5.1.0", AmongVersion = "2025.9.9", Platform = "steam", InstallPath = @"D:\Gry\Mody AU\Town of Us", Origin = "manual", AutoUpdateEnabled = true, Notes = "notatka 3.x", CreatedAt = now, UpdatedAt = now });
inst.AddInstance(new ModInstance { InstanceId = "22222222-2222-2222-2222-222222222222", DisplayName = "Z paczki", BaseModId = 1, BaseModName = "Town of Us", FullModVersion = "5.0.0", AmongVersion = "2025.9.9", Platform = "steam", InstallPath = @"D:\Gry\Mody AU\Paczka", Origin = "pack", SourcePackCode = "PACK-ABC", PinnedVersion = "5.0.0", CreatedAt = now, UpdatedAt = now, LastLaunchedAt = now });
inst.AddDll(new ModInstanceDll { InstanceId = "11111111-1111-1111-1111-111111111111", DllModId = 10, DllName = "CrowdedMod.dll", DllVersion = "2.11.0", Source = "catalog", Sha256 = new string('a', 64), VtStatus = "clean", InstalledPath = @"D:\Gry\Mody AU\Town of Us\BepInEx\plugins\CrowdedMod.dll", CreatedAt = now });
inst.AddConfig(new ModInstanceConfig { InstanceId = "11111111-1111-1111-1111-111111111111", ConfigType = "preset", ConfigName = "mój preset", ConfigJson = "{\"a\":1}", CreatedAt = now, UpdatedAt = now });

var fav = new FavoriteModsRepository(db);
fav.SetFavorite(1, true);
fav.SetFavorite(10, true);

await db.DisposeAsync();
Console.WriteLine("seeded " + db.DatabasePath);
sealed class Diag : SUSModder.Core.Diagnostics.IDiagnosticsOutput { public void Write(string m) { } }
