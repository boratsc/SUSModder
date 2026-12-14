using System;
using System.Runtime.Versioning;
using SUSModder.Core.Diagnostics;
using Xunit;

namespace SUSModder.Core.Tests.Diagnostics;

[SupportedOSPlatform("windows")]
public class WindowsSecurityDiagnosticsQueryTests
{
    [Fact]
    public void BuildDefenderQuery_UsesRealComparisonOperatorsNotHtmlEntities()
    {
        var from = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var query = WindowsSecurityDiagnostics.BuildDefenderQuery(from, from.AddMinutes(3));

        Assert.Contains("@SystemTime>='2026-01-02T03:04:05.000Z'", query);
        Assert.Contains("@SystemTime<='2026-01-02T03:07:05.000Z'", query);
        Assert.DoesNotContain("&gt;", query);
        Assert.DoesNotContain("&lt;", query);
    }
}
