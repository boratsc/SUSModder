using System.Text.Json;
using SUSModder.Core.Models;
using Xunit;

namespace SUSModder.Core.Tests.Api;

/// <summary>SUS-98: backend przyjmuje brak opcjonalnego pola, ale odrzuca null ("amongVersion must be a string").</summary>
public class ModPackCustomGithubModRequestJsonTests
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    [Fact]
    public void GithubDll_WithoutOptionalFields_OmitsThemInsteadOfNull()
    {
        var json = JsonSerializer.Serialize(new ModPackCustomGithubModRequest
        {
            CreatorHash = new string('a', 64),
            DisplayName = "AUnlocker",
            GithubUrl = "https://github.com/AstralKitsune/AUnlocker/releases/download/v1.3.2/AUnlocker_v1.3.2.dll",
        }, Options);

        Assert.DoesNotContain("amongVersion", json);
        Assert.DoesNotContain("\"version\"", json);
        Assert.DoesNotContain("dllInstallPath", json);
        Assert.DoesNotContain("null", json);
    }

    [Fact]
    public void GithubFull_WithAmongVersion_KeepsIt()
    {
        var json = JsonSerializer.Serialize(new ModPackCustomGithubModRequest
        {
            SourceKind = "github_full", ModType = "full", DisplayName = "X", AmongVersion = "2026-6-5", Version = "1.0",
            GithubUrl = "https://github.com/o/r/releases/download/v1/X.zip",
        }, Options);

        Assert.Contains("\"amongVersion\":\"2026-6-5\"", json);
        Assert.Contains("\"version\":\"1.0\"", json);
    }
}
