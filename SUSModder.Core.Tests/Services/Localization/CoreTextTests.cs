using Moq;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Core.Tests.Services.Localization;

// Stan globalny CoreText; testy Core i tak nie biegną równolegle (AssemblyInfo), a każdy test sprząta po sobie.
public sealed class CoreTextTests : IDisposable
{
    public CoreTextTests() => CoreText.ResetForTests();

    public void Dispose() => CoreText.ResetForTests();

    [Fact]
    public void WithoutService_ReturnsKeyAndArguments()
    {
        Assert.Equal("A.B", CoreText.Get("A.B"));
        Assert.Equal("A.B", CoreText.GetFormatted("A.B"));
        Assert.Equal("A.B|1|x", CoreText.GetFormatted("A.B", 1, "x"));
    }

    [Fact]
    public void WithService_ReturnsServiceResult()
    {
        var loc = new Mock<ILocalizationService>();
        loc.Setup(l => l.Get("A.B")).Returns("tekst");
        loc.Setup(l => l.GetFormatted("A.C", It.IsAny<object[]>())).Returns("sformatowany");
        CoreText.SetDefault(loc.Object);

        Assert.Equal("tekst", CoreText.Get("A.B"));
        Assert.Equal("sformatowany", CoreText.GetFormatted("A.C", 1));
    }

    [Fact]
    public void SetDefault_Null_Throws() =>
        Assert.Throws<ArgumentNullException>(() => CoreText.SetDefault(null!));
}
