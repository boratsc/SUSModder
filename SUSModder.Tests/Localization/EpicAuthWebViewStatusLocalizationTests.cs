using System.Text.RegularExpressions;
using static SUSModder.Tests.Localization.LocalizationTestHelpers;
using Xunit;

namespace SUSModder.Tests.Localization;

/// <summary>
/// SUS-46: status "Zaloguj się..." pod wbudowaną przeglądarką Epic Auth pochodzi z zasobów PL/EN
/// w obu miejscach code-behind, a logika nawigacji, tokenów i lifecycle pozostaje bez zmian.
/// </summary>
public class EpicAuthWebViewStatusLocalizationTests
{
    private const string Key = "Dialogs.EpicAuth.WebViewSignIn";

    [Fact]
    public void WebViewSignInKeyExistsInBothLocales()
    {
        var pl = Read("pl", k => k == Key, "epic-auth");
        var en = Read("en", k => k == Key, "epic-auth");

        Assert.True(pl.TryGetValue(Key, out var polish), $"Missing Polish: {Key}");
        Assert.Equal("Zaloguj się na swoje konto Epic Games", polish);
        Assert.True(en.TryGetValue(Key, out var english), $"Missing English: {Key}");
        Assert.Equal("Sign in to your Epic Games account", english);
        Assert.Equal(Placeholders(polish!), Placeholders(english!));
    }

    [Fact]
    public void CodeBehindAndViewModelUseLocalizedStatus()
    {
        var root = RepoRoot();
        var view = File.ReadAllText(Path.Combine(root, "SUSModder", "Views", "EpicAuthDialog.axaml.cs"));
        var viewModel = File.ReadAllText(Path.Combine(root, "SUSModder", "ViewModels", "EpicAuthDialogViewModel.cs"));

        // ViewModel resolves the localized status from the injected localization service.
        Assert.Contains($"\"{Key}\"", viewModel);
        Assert.Matches(@"public void ShowSignInStatus\(\)\s*\{\s*WebViewStatus = _localizationService\.Get\(""Dialogs\.EpicAuth\.WebViewSignIn""\);", viewModel);

        // Both status branches (NavigationCompleted + AdapterCreated) call the helper instead of the literal.
        Assert.Equal(2, Regex.Matches(view, @"_viewModel\.ShowSignInStatus\(\)").Count);
        Assert.DoesNotContain("Zaloguj się na swoje konto Epic Games", view);

        // Auth flow itself untouched: NavigationCompleted success guard and code capture remain.
        Assert.Contains("if (!e.IsSuccess) return;", view);
        Assert.Contains("_viewModel?.SetWebViewAuthCode(authCode);", view);
        Assert.Contains("await Task.Delay(100);", view);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Localization", "pl.json"))) return dir.FullName;
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Localization", "pl.json"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }
}
