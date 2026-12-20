using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// AppUpdate-06: start po aktualizacji (last_seen_version starsza niż wersja aplikacji) -> toast "Zaktualizowano do…",
/// wersja zapisana od razu; po kolejnym restarcie toast się nie powtarza. Kliknięcia toasta (otwiera changelog) nie
/// sprawdzamy: toast reaguje tylko na PointerPressed bez wzorca UIA, a sesja zadania na vm201 odmawia symulacji myszy.
/// </summary>
[Trait("Area", "AppUpdate")]
public class ChangelogAfterUpdateTests
{
    [Fact]
    public void FirstStartAfterUpdate_ToastShownOnlyOnce()
    {
        using var session = new AppSession("changelog");
        session.CompleteFirstRun();
        var db = Path.Combine(session.DataRoot, "Roaming", "SUSModder", "susmodder.db");

        var main = session.Restart(whileClosed: () => SetLastSeen(db, "1.0.0"));
        var toast = Retry.WhileNull(() => UpdatedToast(main), TimeSpan.FromSeconds(60), TimeSpan.FromMilliseconds(250), ignoreException: true).Result;
        session.Artifact("uia-update-toast.txt", session.DumpAll());
        Assert.True(toast != null, "no 'updated to' toast after start with an older last seen version (see uia-update-toast.txt)");
        var seen = LastSeen(db);
        Assert.NotEqual("1.0.0", seen);

        main = session.Restart();
        Thread.Sleep(TimeSpan.FromSeconds(20)); // toast pojawia się po pobraniu changelogu z GitHuba
        Assert.True(UpdatedToast(main) == null, "'updated to' toast shown again after restart");
        Assert.Equal(seen, LastSeen(db));
    }

    private static AutomationElement? UpdatedToast(AutomationElement main) =>
        main.FindAllDescendants(cf => cf.ByClassName("ToastNotificationView"))
            .FirstOrDefault(t => t.FindFirstDescendant(cf => cf.ByText("Zaktualizowano", FlaUI.Core.Definitions.PropertyConditionFlags.MatchSubstring)) != null);

    private static void SetLastSeen(string db, string version)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE user_settings SET last_seen_version = $v";
        cmd.Parameters.AddWithValue("$v", version);
        Assert.True(cmd.ExecuteNonQuery() > 0, "no user_settings row");
    }

    private static string? LastSeen(string db)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT last_seen_version FROM user_settings LIMIT 1";
        return cmd.ExecuteScalar() as string;
    }
}
