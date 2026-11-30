using System;
using System.Collections.Generic;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace SUSModder.Core.GameIntegration;

/// <summary>
/// Prywatna kopia sesji Epic dla naprawy: katalog tymczasowy z ACL tylko dla bieżącego użytkownika, SYSTEM i
/// Administratorów oraz walidacja „no link” każdego poziomu ścieżki. Błędy nie zawierają ścieżek ani treści.
/// </summary>
/// <remarks>
/// Fail closed: jeśli ACL nie da się ustawić, ścieżka przechodzi przez reparse point albo plik kopii nie jest
/// zwykłym plikiem, wołający musi przerwać operację. Katalog powstaje atomowo (CreateDirectory to jeden
/// <c>CreateFile</c> z CREATE_NEW) z jawnie chronionym ACL przekazanym w Deskryptorze bezpieczeństwa — dziedziczone
/// wpisy obcego rodzica nigdy nie obowiązują, a folder nie istnieje przez moment z cudzym ACL. Wpis-właściciela blokady
/// (<see cref="LockFileName"/>) ogłasza aktywną naprawę: sweep nigdy nie kasuje katalogu z żywą blokadą.
/// </remarks>
internal static class RepairSessionCopyGuard
{
    internal const string RootPrefix = "susmodder-repair-private-";

    /// <summary>Plik blokady trzymany otwarty przez cały czas pracy na prywatnym katalogu.</summary>
    internal const string LockFileName = ".lock";

    /// <summary>Kopie danych sesji przygotowywane w prywatnym katalogu (bez metadanych gry i bez base_urls).</summary>
    internal static readonly string[] SessionFiles = ["user.json", "device_auth.json"];

    /// <summary>Utworzenie prywatnego katalogu bez blokady; null = nie da się zagwarantować ochrony (fail closed).</summary>
    internal static DirectoryInfo? CreatePrivateRoot(string baseDirectory)
    {
        if (!OperatingSystem.IsWindows())
            return null;

        try
        {
            var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory));
            if (!Directory.Exists(parent))
                return null;

            var root = Path.Combine(parent, RootPrefix + Guid.NewGuid().ToString("N"));
            return TryCreatePrivateDirectory(root) ? new DirectoryInfo(root) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Utworzenie prywatnego katalogu i trzymanej blokady. Root <c>null</c>, lock <c>null</c> = nie da się
    /// zagwarantować ochrony (fail closed). Wołający zawsze zwalnia blokadę.
    /// </summary>
    internal static (DirectoryInfo? Root, FileStream? Lock) CreateLockedPrivateRoot(string baseDirectory)
    {
        // Naprawa Epic działa na Windows; poza nim nie da się ustawić ACL = brak ochrony kopii sesji.
        if (!OperatingSystem.IsWindows())
            return (null, null);

        string root;
        try
        {
            var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory));
            if (!Directory.Exists(parent))
                return (null, null);

            root = Path.Combine(parent, RootPrefix + Guid.NewGuid().ToString("N"));
        }
        catch (Exception)
        {
            return (null, null);
        }

        if (!TryCreatePrivateDirectory(root))
            return (null, null);

        // Blokada jest częścią sukcesu: bez niej równoległy sweep mógłby skasować aktywną naprawę.
        var lockStream = TryCreateLock(root);
        if (lockStream == null)
        {
            TryDeleteTree(root);
            return (null, null);
        }

        return (new DirectoryInfo(root), lockStream);
    }

    /// <summary>
    /// Utworzenie prywatnego podkatalogu (np. <c>metadata</c>); null = odmowa. Katalog powstaje atomowo z ACL
    /// (dziedziczone wpisy rodzica nie obowiązują).
    /// </summary>
    internal static DirectoryInfo? CreatePrivateDirectory(string parent, string name)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(parent) || !IsPrivateDirectory(parent) || string.IsNullOrWhiteSpace(name))
                return null;

            var path = Path.Combine(parent, name);
            return TryCreatePrivateDirectory(path) ? new DirectoryInfo(path) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Kopiuje zwykły plik do istniejącego prywatnego katalogu, odmawiając gdy źródło lub cel są linkami albo
    /// kopiowanie się nie powiodło. Zgodna długość kopii jest ostatnim potwierdzeniem.
    /// </summary>
    internal static bool TryCopyRegularFile(string sourceFile, string destinationFile, DirectoryInfo privateDirectory)
    {
        try
        {
            if (!IsPrivateDirectory(privateDirectory.FullName) ||
                !File.Exists(sourceFile) ||
                IsReparsePoint(sourceFile) ||
                IsReparsePoint(destinationFile))
            {
                return false;
            }

            var destinationParent = Path.GetDirectoryName(destinationFile);
            if (string.IsNullOrWhiteSpace(destinationParent) ||
                !string.Equals(
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationParent)),
                    Path.TrimEndingDirectorySeparator(privateDirectory.FullName),
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            File.Copy(sourceFile, destinationFile, overwrite: false);
            return new FileInfo(destinationFile).Length == new FileInfo(sourceFile).Length;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Zapis prostego pliku (np. konfiguracji legendarnych) — nie przez link i tylko w prywatnym katalogu.</summary>
    internal static bool TryWriteRegularFile(DirectoryInfo privateDirectory, string fileName, string content)
    {
        try
        {
            var path = Path.Combine(privateDirectory.FullName, fileName);
            if (!IsPrivateDirectory(privateDirectory.FullName) || IsReparsePoint(path))
                return false;
            File.WriteAllText(path, content);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Katalog istnieje, nie jest linkiem i ma dokładnie prywatny ACL (fail closed przy dowolnym błędzie).</summary>
    internal static bool IsPrivateDirectory(string path)
    {
        try
        {
            return Directory.Exists(path) && !IsReparsePoint(path) && IsPrivateAclApplied(path);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Katalog z żywą blokadą (<see cref="LockFileName"/>) należy do trwającej naprawy. Plik blokady trzymany otwarty
    /// przez inny proces jest nie do otwarcia — to dowód równoległej naprawy, więc katalog zostaje nietknięty.
    /// </summary>
    internal static bool IsActiveRepair(string path)
    {
        string lockPath;
        try
        {
            lockPath = Path.Combine(path, LockFileName);
        }
        catch (Exception)
        {
            return true;
        }

        if (!File.Exists(lockPath))
        {
            // Brak pliku to brak dowodu aktywności; katalog bez naszego ACL jest jednak nierozpoznany = nie ruszamy.
            try
            {
                return Directory.Exists(path) && !IsPrivateDirectory(path);
            }
            catch (Exception)
            {
                return true;
            }
        }

        try
        {
            using var _ = new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>Usunięcie katalogu przechodzącego przez zero reparse pointów; brak pewności = katalog zostaje.</summary>
    internal static bool TryDeleteNoFollow(string path)
    {
        try
        {
            if (!Directory.Exists(path) || HasAnyReparsePoint(path))
                return false;
            Directory.Delete(path, recursive: true);
            // Dowód braku linków sprzed kasowania nie wystarcza: równoległy proces mógł podmienić wpis na link
            // w trakcie rekurencji (Directory.Delete przechodzi wtedy za nim) i katalog nadal istnieje.
            return !Directory.Exists(path);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Kasowanie najlepszym wysiłkiem — gdy pewności nie ma, katalog celowo zostaje na dysku.</summary>
    internal static void TryDeleteTree(string path)
    {
        try
        {
            // Ta sama zasada co przy sweepie: bez potwierdzenia braku linków katalog nie jest kasowany.
            TryDeleteNoFollow(path);
        }
        catch (Exception)
        {
            // Leftover zostaje do sprzątania przy następnym starcie; bez logowania treści i ścieżek.
        }
    }

    internal static bool HasAnyReparsePoint(string path)
    {
        try
        {
            if (IsReparsePoint(path))
                return true;

            var pending = new Stack<string>();
            pending.Push(path);
            while (pending.Count > 0)
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(pending.Pop()))
                {
                    var attributes = File.GetAttributes(entry);
                    if (attributes.HasFlag(FileAttributes.ReparsePoint))
                        return true;
                    if (attributes.HasFlag(FileAttributes.Directory))
                        pending.Push(entry);
                }
            }

            return false;
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>Sam reparse point (junction/symlink) i/lub ścieżka, której atrybutów nie da się potwierdzić.</summary>
    internal static bool IsReparsePoint(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
                return false;
            return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>Jeden katalog z ACL ustawionym przy tworzeniu (bez dziedziczenia obcego rodzica).</summary>
    private static bool TryCreatePrivateDirectory(string directory)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            new DirectoryInfo(directory).Create(BuildPrivateSecurity());
            return IsPrivateAclApplied(directory);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Deskryptor bezpieczeństwa przekazywany do CreateFile: fail-closed ACL (brak dziedziczenia) już na moment
    /// utworzenia, więc chwili z obcym dziedziczonym ACE nie ma. Dwa wpisy (ten z ObjectInherit i ten bez) obsługują
    /// plik i katalog — Windows dopasowuje wpis do typu obiektu, więc folder i pliki w nim mają tylko dozwolone
    /// wpisy. Wywołanie przez <c>DirectoryInfo.Create</c> jest atomowe (CREATE_NEW).
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static DirectorySecurity BuildPrivateSecurity()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

        var currentUser = WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("Brak tożsamości bieżącego użytkownika.");

        const InheritanceFlags both = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        foreach (var (sid, flags) in new[]
                 {
                     (new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), InheritanceFlags.None),
                     (new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), both),
                     (new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), InheritanceFlags.None),
                     (new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), both),
                     (currentUser, InheritanceFlags.None),
                     (currentUser, both)
                 })
        {
            security.AddAccessRule(new FileSystemAccessRule(
                sid, FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
        }

        return security;
    }

    private static FileStream? TryCreateLock(string root)
    {
        try
        {
            return new FileStream(
                Path.Combine(root, LockFileName),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Wyłącznie dozwolone ACL ustawione przez nas: brak dziedziczenia, brak wpisów „deny” i tylko SYSTEM,
    /// Administratorzy i bieżący użytkownik (ten ostatni musi być obecny) — każdy nadmiarowy lub obcy wpis = odrzucony.
    /// </summary>
    private static bool IsPrivateAclApplied(string directory)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            var security = new DirectoryInfo(directory).GetAccessControl(AccessControlSections.Access);
            if (!security.AreAccessRulesProtected)
                return false;

            var currentUser = WindowsIdentity.GetCurrent().User;
            if (currentUser == null)
                return false;

            var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var administratorsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

            var hasCurrentUser = false;
            foreach (FileSystemAccessRule rule in security
                         .GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType != AccessControlType.Allow ||
                    rule.IdentityReference is not SecurityIdentifier sid)
                {
                    return false;
                }

                if (sid.Equals(currentUser))
                {
                    hasCurrentUser = true;
                    continue;
                }

                if (sid != systemSid && sid != administratorsSid)
                    return false;
            }

            return hasCurrentUser;
        }
        catch (Exception)
        {
            return false;
        }
    }
}