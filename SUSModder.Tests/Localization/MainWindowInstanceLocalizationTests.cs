using static SUSModder.Tests.Localization.LocalizationTestHelpers;
using Xunit;

namespace SUSModder.Tests.Localization;

/// <summary>
/// SUS-55: teksty dialogów SingleInstance i wielu instancji w MainWindow.axaml.cs
/// idą przez klucze lokalizacji (PL i EN, te same placeholdery), a plik nie zawiera
/// zniekształconych znaków U+FFFD.
/// </summary>
public class MainWindowInstanceLocalizationTests
{
    [Theory]
    [InlineData("MainWindow.MessageInfoTitle")]
    [InlineData("MainWindow.NoModSelectedMessage")]
    [InlineData("MainWindow.ModNotInstalledMessage")]
    [InlineData("MainWindow.SingleInstance.ConfirmMessage")]
    [InlineData("MainWindow.SingleInstance.BootConfigNotFound")]
    [InlineData("MainWindow.SingleInstance.NoLineFound")]
    [InlineData("MainWindow.SingleInstance.Removed")]
    [InlineData("MainWindow.SingleInstance.RemoveFailed")]
    [InlineData("MainWindow.MultipleInstances.InstanceCountTitle")]
    [InlineData("MainWindow.MultipleInstances.Header")]
    [InlineData("MainWindow.MultipleInstances.Question")]
    [InlineData("MainWindow.MultipleInstances.EpicTitle")]
    [InlineData("MainWindow.MultipleInstances.EpicWarning")]
    [InlineData("MainWindow.MultipleInstances.InstanceError")]
    [InlineData("MainWindow.MultipleInstances.ErrorsHeader")]
    [InlineData("MainWindow.MultipleInstances.AllLaunched")]
    [InlineData("MainWindow.MultipleInstances.SomeLaunched")]
    [InlineData("MainWindow.MultipleInstances.NoneLaunched")]
    [InlineData("MainWindow.MultipleInstances.PartialTitle")]
    [InlineData("MainWindow.MultipleInstances.Failed")]
    public void InstanceKeysExistInBothLocalesWithMatchingPlaceholders(string key)
    {
        var pl = Read("pl", _ => false, "main-window-instances");
        var en = Read("en", _ => false, "main-window-instances");

        Assert.True(pl.TryGetValue(key, out var polish), $"Missing Polish: {key}");
        Assert.True(en.TryGetValue(key, out var english), $"Missing English: {key}");
        Assert.False(string.IsNullOrWhiteSpace(polish));
        Assert.False(string.IsNullOrWhiteSpace(english));
        Assert.Equal(Placeholders(polish!), Placeholders(english!));
    }

    [Fact]
    public void CodeBehindHasNoReplacementCharacters()
    {
        var source = ReadView("MainWindow.axaml.cs");

        Assert.DoesNotContain('\uFFFD', source);
        Assert.DoesNotContain("ShowErrorDialogAsync(\"B", source, StringComparison.Ordinal);
    }

    private static string ReadView(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SUSModder.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir!.FullName, "SUSModder", "Views", fileName));
    }
}
