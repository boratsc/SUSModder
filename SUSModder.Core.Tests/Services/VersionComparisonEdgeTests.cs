using SUSModder.Core.Utilities;
using Xunit;

namespace SUSModder.Core.Tests.Services;

/// <summary>SUS-72 (kompatybilność DLL): brzegowe przypadki porównania wersji, uzupełnienie VersionComparisonTests.</summary>
public class VersionComparisonEdgeTests
{
    [Theory]
    [InlineData(null, "1.0", false)]
    [InlineData("1.0", null, false)]
    [InlineData(null, null, false)]
    [InlineData("v", "1.0", false)]
    [InlineData("1.0", "v", false)]
    [InlineData("1..2", "1.0", false)]
    [InlineData(".1", "1.0", false)]
    [InlineData("1.", "1.0", false)]
    [InlineData("1.2.3 beta", "1.2.2", false)]
    [InlineData("1.2.3-beta+", "1.2.2", false)]
    [InlineData("1.2.3+a b", "1.2.2", false)]
    [InlineData("1.2.3b4x", "1.2.2", true)]   // sufiks literowo-cyfrowy po ostatniej liczbie jest dozwolony
    [InlineData("1.2.b3", "1.2.2", false)]    // litera przed liczbą w segmencie: niepoprawna wersja
    [InlineData("1.2.3b", "1.2.4b", false)]
    [InlineData("1.2.4b", "1.2.3b", true)]    // sufiks nie wpływa, gdy część liczbowa różni się
    [InlineData("1.2.3a", "1.2.3b", false)]
    [InlineData("1.2.3b", "1.2.3a", false)]   // równe liczbowo + sufiks: brak bezpiecznego porządku
    [InlineData("1.02", "1.2", false)]
    [InlineData("1.2", "1.02", false)]
    [InlineData("01.2", "1.1", true)]
    [InlineData("1.0.0.0.0.1", "1.0", true)]
    [InlineData("٣.٠", "1.0", false)]          // cyfry spoza ASCII nie są cyframi wersji
    [InlineData("1.2.3-beta", "1.2.3-beta", false)]
    [InlineData("2", "1", true)]               // wersja jednoczłonowa (powiadomienie "Co nowego" po aktualizacji)
    [InlineData("1", "2", false)]
    [InlineData("unknown", "1", false)]
    [InlineData("2", "unknown", false)]
    [InlineData("1.2.3-beta.1+x", "1.2.3-beta.1+y", false)]
    public void IsNewer_EdgeCases(string? candidate, string? baseline, bool expected)
    {
        Assert.Equal(expected, VersionComparison.IsNewer(candidate, baseline));
    }

    [Fact]
    public void SemverPrecedenceChain_IsStrictlyOrdered()
    {
        // Przykładowy łańcuch z specyfikacji SemVer 2.0 (pkt 11).
        string[] ascending =
        [
            "1.0.0-alpha", "1.0.0-alpha.1", "1.0.0-alpha.beta", "1.0.0-beta",
            "1.0.0-beta.2", "1.0.0-beta.11", "1.0.0-rc.1", "1.0.0"
        ];

        for (var i = 0; i < ascending.Length; i++)
        for (var j = 0; j < ascending.Length; j++)
        {
            var expected = j > i;
            Assert.True(expected == VersionComparison.IsNewer(ascending[j], ascending[i]),
                $"IsNewer({ascending[j]}, {ascending[i]}) powinno być {expected}");
        }
    }

    [Theory]
    [InlineData("1.2.3", "1.2.3b")]
    [InlineData("2.0", "1.9.9")]
    [InlineData("1.10", "1.9")]
    [InlineData("1.0.0-rc.1", "1.0.0-rc.1")]
    [InlineData("1.0", "unknown")]
    public void IsNewer_NeverTrueInBothDirections(string a, string b)
    {
        Assert.False(VersionComparison.IsNewer(a, b) && VersionComparison.IsNewer(b, a));
    }

    [Fact]
    public void HugeNumericSegments_DoNotOverflow()
    {
        var big = new string('9', 60);
        Assert.True(VersionComparison.IsNewer($"{big}.1", $"{big}.0"));
        Assert.False(VersionComparison.IsNewer($"{big}", $"{big}"));
    }
}
