using Moq;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Services.Localization;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.GameIntegration;

// Procent paska fazy instalacji Epic wynika z klucza fazy, a nie z przetłumaczonego tekstu,
// więc musi być taki sam w każdym języku (stan globalny CoreText: testy Core nie biegną równolegle).
public sealed class EpicProgressLanguageIndependenceTests : IDisposable
{
    private const string P = "GameLaunch.Epic.Progress.";

    public EpicProgressLanguageIndependenceTests() => CoreText.ResetForTests();

    public void Dispose() => CoreText.ResetForTests();

    public static TheoryData<string, string, int> Phases => new()
    {
        { "Preparing download", "PreparingDownload", 5 },
        { "Parsing game manifest", "ParsingManifest", 10 },
        { "Starting download workers", "StartingDownload", 15 },
        { "Starting file writing worker", "PreparingWrite", 20 },
        { "Waiting for installation to finish", "Finalizing", 95 },
        { "Finished installation process", "Finished", 100 },
        { "Launching game", "LaunchingGame", 100 },
        { "Logging in", "LoggingIn", 5 },
    };

    [Theory]
    [MemberData(nameof(Phases))]
    public void PhaseKeyMapsToTheSamePercentRegardlessOfLanguage(string legendaryLine, string keySuffix, int expectedPercent)
    {
        Assert.Equal(P + keySuffix, EpicVersionManager.GetInstallationPhase(legendaryLine));
        Assert.Equal(expectedPercent, EpicVersionManager.GetEstimatedProgress(P + keySuffix));

        foreach (var language in new[] { null, "pl", "en" })
        {
            CoreText.ResetForTests();
            if (language != null)
            {
                var loc = new Mock<ILocalizationService>();
                loc.Setup(l => l.Get(It.IsAny<string>())).Returns<string>(k => $"[{language}] {k}");
                CoreText.SetDefault(loc.Object);
            }
            var manager = new EpicVersionManager(new RecordingDiagnosticsOutput(), Mock.Of<IEpicUserInteraction>());
            var reported = new List<(int Percent, string Message)>();
            manager.ProgressChanged += (p, m) => reported.Add((p, m));

            manager.ParseAndReportProgress(legendaryLine);

            var (percent, message) = Assert.Single(reported);
            Assert.Equal(expectedPercent, percent);
            Assert.Equal(language == null ? P + keySuffix : $"[{language}] {P}{keySuffix}", message);
        }
    }

    [Fact]
    public void LaunchingLegendaryExecutableIsNotAPhase() =>
        Assert.Equal(string.Empty, EpicVersionManager.GetInstallationPhase("Launching legendary.exe"));

    [Fact]
    public void UnknownKeyMapsToZero() => Assert.Equal(0, EpicVersionManager.GetEstimatedProgress("anything else"));
}
