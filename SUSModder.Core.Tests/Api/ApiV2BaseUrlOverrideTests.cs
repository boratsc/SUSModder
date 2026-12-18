using System.Collections.Generic;
using Microsoft.Extensions.Configuration;
using SUSModder.Core.Api;
using Xunit;

namespace SUSModder.Core.Tests.Api;

public class ApiV2BaseUrlOverrideTests
{
    private static IConfiguration Build(string? overrideValue) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Configuration:ApiV2BaseUrl"] = "https://susmodder.app/api/v2" })
        .AddApiV2BaseUrlOverride(overrideValue ?? " ")
        .Build();

    [Fact]
    public void Override_ReplacesConfiguredBaseUrl() =>
        Assert.Equal("http://127.0.0.1:5000/api/v2", Build("http://127.0.0.1:5000/api/v2")["Configuration:ApiV2BaseUrl"]);

    [Fact]
    public void BlankOverride_KeepsConfiguredBaseUrl() =>
        Assert.Equal("https://susmodder.app/api/v2", Build(null)["Configuration:ApiV2BaseUrl"]);
}
