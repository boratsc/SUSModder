using SUSModder.Core.Services.Localization;
using SUSModder.Services;
using SUSModder.Services.Localization;
using Xunit;

namespace SUSModder.Tests.Services;

public class InstallationSilentUserInteractionTests
{
    private const string RetryKey = "ModOperations.Install.Prompts.ModDownloadRetry";

    // Ciche ponawianie ma działać tak samo w obu językach: 3 próby, czwarte pytanie przerywa instalację.
    [Theory]
    [InlineData("pl", "Czy chcesz spróbować ponownie?")]
    [InlineData("en", "Do you want to try again?")]
    public void ModDownloadRetryQuestionIsCountedAndLimitedInBothLanguages(string culture, string expectedFragment)
    {
        var loc = new LocalizationService();
        loc.ChangeCulture(culture);
        CoreText.SetDefault(loc);
        try
        {
            var message = CoreText.GetFormatted(RetryKey, "Town of Us");
            Assert.Contains(expectedFragment, message, StringComparison.Ordinal);

            var silent = new InstallationSilentUserInteraction();
            for (var i = 0; i < 3; i++)
                Assert.True(silent.Confirm(message, "title"));

            Assert.Throws<InvalidOperationException>(() => silent.Confirm(message, "title"));

            // Inna nazwa moda to to samo pytanie, licznik jest wspólny.
            Assert.Throws<InvalidOperationException>(() =>
                silent.Confirm(CoreText.GetFormatted(RetryKey, "Inny mod"), "title"));
        }
        finally
        {
            CoreText.ResetForTests();
        }
    }

    [Fact]
    public void UnrelatedQuestionIsConfirmedWithoutCounting()
    {
        var silent = new InstallationSilentUserInteraction();
        for (var i = 0; i < 10; i++)
            Assert.True(silent.Confirm("Czy użyć kopii zapasowej SUSModder (paczka 7z)?", "Fallback vanilla"));
    }
}
