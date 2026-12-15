using System.Collections.Generic;
using System.Threading.Tasks;
using SUSModder.Core.Utilities;
using Xunit;

namespace SUSModder.Core.Tests.Utilities;

public class SUStatsLaunchChoiceTests
{
    private static Task<bool> Apply(bool? choice, List<string> calls) =>
        SUStatsLaunchChoice.ApplyAsync(
            choice,
            () => { calls.Add("remove"); return Task.CompletedTask; },
            () => { calls.Add("create"); return Task.CompletedTask; },
            () => calls.Add("clear"));

    // SUS-49 C4: anulowanie dialogu nie może skasować ApiSet.ini ani wyczyścić wyboru serwera.
    [Fact]
    public async Task CancelDoesNothingAndAbortsLaunch()
    {
        var calls = new List<string>();

        Assert.False(await Apply(null, calls));
        Assert.Empty(calls);
    }

    [Fact]
    public async Task YesRecreatesTheFileAfterRemovingTheOldOne()
    {
        var calls = new List<string>();

        Assert.True(await Apply(true, calls));
        Assert.Equal(new[] { "remove", "create" }, calls);
    }

    [Fact]
    public async Task NoRemovesTheFileAndClearsSelection()
    {
        var calls = new List<string>();

        Assert.True(await Apply(false, calls));
        Assert.Equal(new[] { "remove", "clear" }, calls);
    }
}
