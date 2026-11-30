using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Extensions.Configuration;
using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Storage;
using Xunit;

namespace SUSModder.Core.Tests.GameIntegration;

/// <summary>
/// Ochrona kopii sesji Epic w naprawie: prywatny ACL, brak linków, odmowa i sprzątanie bez podążania za linkami.
/// Wszystko w sandboxie pod temp, bez realnej sesji, sieci i gry.
/// </summary>
public sealed class IsolatedEpicRepairGuardTests : IDisposable
{
    private readonly string _sandbox;
    private readonly string _work;

    public IsolatedEpicRepairGuardTests()
    {
        _sandbox = Path.Combine(Path.GetTempPath(), "susmodder-repair-guard-" + Guid.NewGuid().ToString("N"));
        _work = Path.Combine(_sandbox, "work");
        Directory.CreateDirectory(_work);
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void CreatePrivateRoot_HasOnlyCurrentUserSystemAndAdministrators()
    {
        var root = RepairSessionCopyGuard.CreatePrivateRoot(_work);

        Assert.NotNull(root);
        try
        {
            var security = new DirectoryInfo(root!.FullName).GetAccessControl(AccessControlSections.Access);
            Assert.True(security.AreAccessRulesProtected);

            var currentUser = WindowsIdentity.GetCurrent().User!;
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

            var denied = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .ToList();
            Assert.All(denied, rule => Assert.Equal(AccessControlType.Allow, rule.AccessControlType));
            Assert.All(denied, rule =>
            {
                var sid = (SecurityIdentifier)rule.IdentityReference;
                Assert.True(sid.Equals(currentUser) || sid == system || sid == admins, "Obcy wpis ACL w prywatnym katalogu.");
            });
            Assert.Contains(denied, rule => ((SecurityIdentifier)rule.IdentityReference).Equals(currentUser));

            Assert.True(RepairSessionCopyGuard.IsPrivateDirectory(root.FullName));
        }
        finally
        {
            RepairSessionCopyGuard.TryDeleteTree(root.FullName);
        }
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void CreatePrivateRoot_ParentWithForeignInheritedAce_StillPrivate()
    {
        // Obcy dziedziczony ACE na rodzicu nie może przeciec do prywatnego katalogu: ACL jest ustawiany atomowo,
        // a katalog nigdy nie obowiązuje z dziedziczonym wpisem obcego rodzica.
        var parent = Path.Combine(_sandbox, "foreign-parent");
        Directory.CreateDirectory(parent);
        TryAddInheritedForeignAce(parent);

        var root = RepairSessionCopyGuard.CreatePrivateRoot(parent);

        Assert.NotNull(root);
        try
        {
            var security = new DirectoryInfo(root!.FullName).GetAccessControl(AccessControlSections.Access);
            Assert.True(security.AreAccessRulesProtected);
            var inherited = security.GetAccessRules(includeExplicit: false, includeInherited: true, typeof(SecurityIdentifier));
            Assert.Empty(inherited);
            Assert.True(RepairSessionCopyGuard.IsPrivateDirectory(root.FullName));
        }
        finally
        {
            RepairSessionCopyGuard.TryDeleteTree(root.FullName);
        }
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void CreateLockedPrivateRoot_UnderForeignAclParent_StaysPrivateWithLock()
    {
        // Obcy dziedziczony ACE rodzica (Everyone, bez dziedziczenia i z dziedziczeniem) nie może przeciec do
        // prywatnego katalogu operacji utworzonego przez CreateLockedPrivateRoot — także do pliku blokady.
        var parent = Path.Combine(_sandbox, "foreign-locked-parent");
        Directory.CreateDirectory(parent);
        var foreignApplied = TryAddInheritedForeignAce(parent);

        var (root, lockStream) = RepairSessionCopyGuard.CreateLockedPrivateRoot(parent);

        Assert.NotNull(root);
        Assert.NotNull(lockStream);
        try
        {
            var security = new DirectoryInfo(root!.FullName).GetAccessControl(AccessControlSections.Access);
            Assert.True(security.AreAccessRulesProtected);
            Assert.Empty(security.GetAccessRules(includeExplicit: false, includeInherited: true, typeof(SecurityIdentifier)));

            var denied = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .ToList();
            Assert.All(denied, rule => Assert.Equal(AccessControlType.Allow, rule.AccessControlType));
            var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
            Assert.DoesNotContain(denied, rule => rule.IdentityReference.Value == everyone.Value);
            Assert.True(RepairSessionCopyGuard.IsPrivateDirectory(root.FullName));
            Assert.True(RepairSessionCopyGuard.IsActiveRepair(root.FullName));

            if (foreignApplied)
            {
                // Dowód, że rodzic faktycznie niósł obcy wpis (gdy system pozwolił go ustawić).
                var parentRules = new DirectoryInfo(parent)
                    .GetAccessControl(AccessControlSections.Access)
                    .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                    .Cast<FileSystemAccessRule>();
                Assert.Contains(parentRules, r => r.IdentityReference.Value == everyone.Value);
            }
        }
        finally
        {
            lockStream!.Dispose();
            RepairSessionCopyGuard.TryDeleteTree(root.FullName);
        }
    }

    /// <summary>
    /// Sprzątanie katalogu przypiętej gry po naprawie nie podąża za linkiem: pozostałość z junctionem w środku
    /// zostaje (i nic za linkiem nie ginie), a zwykły katalog znika.
    /// </summary>
    [Fact]
    public void RepairVanillaCleanup_LeavesLinkedLeftoverAndRemovesPlainDirectory()
    {
        var work = Path.Combine(_sandbox, "vanilla-cleanup");
        Directory.CreateDirectory(work);
        var external = Path.Combine(_sandbox, "vanilla-external");
        Directory.CreateDirectory(external);
        var sentinel = Path.Combine(external, "keep.txt");
        File.WriteAllText(sentinel, "keep");

        var linked = Path.Combine(work, "susmodder-repair-vanilla-linked");
        Directory.CreateDirectory(linked);
        if (!StorageSizeMeasurementServiceTests.TryCreateJunction(external, Path.Combine(linked, "linked")))
        {
            Assert.Skip("System nie pozwala utworzyć junctiona w środowisku testowym.");
            return;
        }

        var plain = Path.Combine(work, "susmodder-repair-vanilla-plain");
        Directory.CreateDirectory(Path.Combine(plain, "AmongUs"));
        File.WriteAllText(Path.Combine(plain, "AmongUs", "Among Us.exe"), "vanilla");

        try
        {
            var installer = new ModPackInstaller(
                new ConfigurationBuilder().Build(),
                new ConfigService(),
                new DllModificationService(new ConfigService(), new NullDiagnosticsOutput()),
                new NullDiagnosticsOutput());

            // Ta sama metoda prywatna, której używa naprawa (punkt styku testów).
            ModPackInstaller.RepairTestHooks.TryDeleteRepairPath(installer, linked);
            ModPackInstaller.RepairTestHooks.TryDeleteRepairPath(installer, plain);

            Assert.True(Directory.Exists(linked));
            Assert.True(File.Exists(sentinel));
            Assert.False(Directory.Exists(plain));
        }
        finally
        {
            StorageSizeMeasurementServiceTests.TryDeleteJunction(Path.Combine(linked, "linked"));
            RepairSessionCopyGuard.TryDeleteTree(linked);
            RepairSessionCopyGuard.TryDeleteTree(external);
        }
    }

    /// <summary>Best effort: obcy ACE (Allow FullControl dla „Everyone") na rodzicu, także dziedziczony, gdy system pozwala.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool TryAddInheritedForeignAce(string directory)
    {
        try
        {
            var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
            var security = new DirectoryInfo(directory).GetAccessControl();
            security.AddAccessRule(new FileSystemAccessRule(
                everyone, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None,
                AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                everyone, FileSystemRights.ListDirectory, InheritanceFlags.None, PropagationFlags.None,
                AccessControlType.Allow));
            new DirectoryInfo(directory).SetAccessControl(security);
            return true;
        }
        catch
        {
            // Środowisko nie pozwala zmienić ACL rodzica — test nadal sprawdza, że katalog jest prywatny.
            return false;
        }
    }

    [Fact]
    public void CreatePrivateRoot_MissingParent_FailsClosed()
    {
        var missing = Path.Combine(_sandbox, "does-not-exist");

        Assert.Null(RepairSessionCopyGuard.CreatePrivateRoot(missing));
        Assert.False(Directory.Exists(missing));
    }

    [Fact]
    public void ActiveRepair_Lock_HidesDirectoryFromSweepUntilReleased()
    {
        var (root, lockStream) = RepairSessionCopyGuard.CreateLockedPrivateRoot(_work);
        Assert.NotNull(root);
        Assert.NotNull(lockStream);
        try
        {
            // Sweep (w innym procesie) widzi żywą blokadę i pomija katalog — równoległa naprawa nie ginie.
            Assert.True(RepairSessionCopyGuard.IsActiveRepair(root!.FullName));
        }
        finally
        {
            lockStream!.Dispose();
        }

        // Po zwolnieniu blokady katalog nie jest już aktywny i wolno go posprzątać.
        Assert.False(RepairSessionCopyGuard.IsActiveRepair(root.FullName));
        Assert.True(RepairSessionCopyGuard.TryDeleteNoFollow(root.FullName));
        Assert.False(Directory.Exists(root.FullName));
    }

    [Fact]
    public void ReparsePointRoot_IsRejectedPrivateCopy_FailsClosed()
    {
        var external = Path.Combine(_sandbox, "external");
        Directory.CreateDirectory(external);
        var sentinel = Path.Combine(external, "keep.txt");
        File.WriteAllText(sentinel, "keep");
        var link = Path.Combine(_work, "linked-root");
        if (!StorageSizeMeasurementServiceTests.TryCreateJunction(external, link))
        {
            Assert.Skip("System nie pozwala utworzyć junctiona w środowisku testowym.");
            return;
        }

        try
        {
            Assert.True(RepairSessionCopyGuard.IsReparsePoint(link));
            // Dowolny istniejący katalog (nawet nasz) wskazany przez junction nie może stać się kopią sesji.
            Assert.False(RepairSessionCopyGuard.TryCopyRegularFile(
                Path.Combine(external, "keep.txt"),
                Path.Combine(link, "user.json"),
                new DirectoryInfo(link)));
            // Kasowanie przechodzące przez link jest odmawiane; drzewo za linkiem zostaje nietknięte.
            Assert.False(RepairSessionCopyGuard.TryDeleteNoFollow(link));
            Assert.True(File.Exists(sentinel));
            Assert.DoesNotContain(
                Directory.GetDirectories(external),
                d => string.Equals(Path.GetFileName(d), "user.json", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            StorageSizeMeasurementServiceTests.TryDeleteJunction(link);
        }
    }

    [Fact]
    public void CopyIntoPrivateConfig_CopiesSessionAndMetadata_NotToUserConfig()
    {
        var userConfig = Path.Combine(_sandbox, "user-legendary");
        Directory.CreateDirectory(Path.Combine(userConfig, "metadata"));
        const string session = "{\"access_token\":\"fiction-token\"}";
        File.WriteAllText(Path.Combine(userConfig, "user.json"), session);
        File.WriteAllText(
            Path.Combine(userConfig, "metadata", "963137e4c29d4c79a81323b8fab03a40.json"),
            "{\"base_urls\":[\"https://cdn.example.test\"]}");

        var root = RepairSessionCopyGuard.CreatePrivateRoot(_work);
        Assert.NotNull(root);
        try
        {
            Assert.True(RepairSessionCopyGuard.TryCopyRegularFile(
                Path.Combine(userConfig, "user.json"),
                Path.Combine(root!.FullName, "user.json"),
                root));
            var metadata = RepairSessionCopyGuard.CreatePrivateDirectory(root.FullName, "metadata");
            Assert.NotNull(metadata);
            Assert.True(RepairSessionCopyGuard.TryCopyRegularFile(
                Path.Combine(userConfig, "metadata", "963137e4c29d4c79a81323b8fab03a40.json"),
                Path.Combine(metadata!.FullName, "963137e4c29d4c79a81323b8fab03a40.json"),
                metadata));

            Assert.Equal(session, File.ReadAllText(Path.Combine(root.FullName, "user.json")));
            Assert.True(RepairSessionCopyGuard.IsPrivateDirectory(metadata.FullName));
            // Konfiguracja użytkownika nietknięta (ta sama treść, ten sam plik).
            Assert.Equal(session, File.ReadAllText(Path.Combine(userConfig, "user.json")));
        }
        finally
        {
            RepairSessionCopyGuard.TryDeleteTree(root!.FullName);
        }
    }

    [Fact]
    public void CopyFailsWhenDestinationIsReparsePoint()
    {
        var source = Path.Combine(_sandbox, "source.json");
        File.WriteAllText(source, "secret");
        var external = Path.Combine(_sandbox, "external-dir");
        Directory.CreateDirectory(external);
        var root = RepairSessionCopyGuard.CreatePrivateRoot(_work);
        Assert.NotNull(root);
        var link = Path.Combine(root!.FullName, "user.json");
        if (!StorageSizeMeasurementServiceTests.TryCreateJunction(external, link))
        {
            RepairSessionCopyGuard.TryDeleteTree(root.FullName);
            Assert.Skip("System nie pozwala utworzyć junctiona w środowisku testowym.");
            return;
        }

        try
        {
            Assert.False(RepairSessionCopyGuard.TryCopyRegularFile(source, link, root));
            Assert.False(File.Exists(Path.Combine(external, "user.json")));
        }
        finally
        {
            StorageSizeMeasurementServiceTests.TryDeleteJunction(link);
            RepairSessionCopyGuard.TryDeleteTree(root.FullName);
        }
    }

    [Fact]
    public void SweepStyleDeletion_OnlyRemovesOwnPrefix_LeavesForeignFolders()
    {
        var foreign = Path.Combine(_work, "not-ours-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(foreign);
        File.WriteAllText(Path.Combine(foreign, "keep.txt"), "keep");
        var own = RepairSessionCopyGuard.CreatePrivateRoot(_work);
        Assert.NotNull(own);

        // Sprzątanie pozostałości w naprawie kasuje wyłącznie katalogi o naszym prefiksie.
        foreach (var directory in Directory.GetDirectories(_work))
        {
            if (Path.GetFileName(directory).StartsWith(RepairSessionCopyGuard.RootPrefix, StringComparison.Ordinal))
                RepairSessionCopyGuard.TryDeleteNoFollow(directory);
        }

        Assert.False(Directory.Exists(own!.FullName));
        Assert.True(File.Exists(Path.Combine(foreign, "keep.txt")));
        Assert.True(Directory.Exists(foreign));
    }

    [Fact]
    public void SweepOfLeftoverWithNestedLink_IsRefusedAndForeignTreeUntouched()
    {
        var external = Path.Combine(_sandbox, "external-target");
        Directory.CreateDirectory(external);
        var sentinel = Path.Combine(external, "keep.txt");
        File.WriteAllText(sentinel, "keep");

        var leftover = RepairSessionCopyGuard.CreatePrivateRoot(_work);
        Assert.NotNull(leftover);
        var nestedLink = Path.Combine(leftover!.FullName, "linked");
        if (!StorageSizeMeasurementServiceTests.TryCreateJunction(external, nestedLink))
        {
            RepairSessionCopyGuard.TryDeleteTree(external);
            RepairSessionCopyGuard.TryDeleteTree(leftover.FullName);
            Assert.Skip("System nie pozwala utworzyć junctiona w środowisku testowym.");
            return;
        }

        try
        {
            Assert.True(RepairSessionCopyGuard.HasAnyReparsePoint(leftover.FullName));
            // Pozostałość z linkiem w środku: nie kasujemy ani jej, ani drzewa za linkiem.
            Assert.False(RepairSessionCopyGuard.TryDeleteNoFollow(leftover.FullName));
            Assert.True(Directory.Exists(leftover.FullName));
            Assert.True(File.Exists(sentinel));
        }
        finally
        {
            StorageSizeMeasurementServiceTests.TryDeleteJunction(nestedLink);
            RepairSessionCopyGuard.TryDeleteTree(leftover.FullName);
            RepairSessionCopyGuard.TryDeleteTree(external);
        }
    }

    [Fact]
    public void TryCopyRegularFile_NeverCopiesSecretContentIntoError()
    {
        var source = Path.Combine(_sandbox, "user.json");
        File.WriteAllText(source, "{\"access_token\":\"SuperSecretToken123\"}");
        var missingParent = Path.Combine(_sandbox, "missing-private");

        // Brak prywatnego katalogu = odmowa; zwracamy tylko bool, nigdy treści ani ścieżek.
        Assert.False(RepairSessionCopyGuard.TryCopyRegularFile(
            source, Path.Combine(missingParent, "user.json"), new DirectoryInfo(missingParent)));
        Assert.False(File.Exists(Path.Combine(missingParent, "user.json")));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_sandbox))
                Directory.Delete(_sandbox, recursive: true);
        }
        catch
        {
            // best effort
        }
    }
}