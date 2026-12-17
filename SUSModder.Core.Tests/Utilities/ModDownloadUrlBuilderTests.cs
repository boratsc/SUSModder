using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Api.Models;
using SUSModder.Core.Configuration;
using SUSModder.Core.Utilities;
using Xunit;

namespace SUSModder.Core.Tests.Utilities;

public class ModDownloadUrlBuilderTests
{
    [Theory]
    [InlineData("steam")]
    [InlineData("epic")]
    public async Task ResolveWithHashAsync_StableTarget_DoesNotUseBetaCurrentVersion(string platform)
    {
        var mod = new ModConfiguration { Id = 13, ModType = "full", ModVersion = "1.7.5" };
        var api = new Mock<ISUSModderApiClient>();
        api.Setup(x => x.GetCatalogModDetailAsync(13, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogModDetailDto>
            {
                StatusCode = 200,
                Data = new CatalogModDetailDto
                {
                    CurrentVersion = "1.7.9", IsBeta = true,
                    Variants = [new CatalogModVariantDto { Version = "1.7.9", Platform = platform, Architecture = "x64" }]
                }
            });
        api.Setup(x => x.BuildModDownloadUrl(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .Returns((int id, string version, string selectedPlatform, string arch) =>
                $"https://api.example/v2/downloads/mod/{id}/{version}?platform={selectedPlatform}&arch={arch}");
        var previous = SUSModderApiClientProvider.TryGetDefault();
        SUSModderApiClientProvider.SetDefault(api.Object);
        try
        {
            var result = await ModDownloadUrlBuilder.ResolveWithHashAsync(mod, platform, TestContext.Current.CancellationToken);
            Assert.Contains($"/13/1.7.5?platform={platform}", result.Url);
            Assert.DoesNotContain("1.7.9", result.Url);
        }
        finally
        {
            if (previous is null) SUSModderApiClientProvider.ResetForTests();
            else SUSModderApiClientProvider.SetDefault(previous);
        }
    }

    [Fact]
    public async Task ResolveWithHashAsync_Epic_UsesStableReleaseX64Variant()
    {
        var mod = new ModConfiguration { Id = 13, ModType = "full", ModVersion = "1.7.5" };
        var api = new Mock<ISUSModderApiClient>();
        api.Setup(x => x.GetCatalogModDetailAsync(13, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogModDetailDto>
            {
                StatusCode = 200,
                Data = new CatalogModDetailDto
                {
                    CurrentVersion = "1.7.9", IsBeta = true,
                    AvailableReleases = [new CatalogReleaseDto
                    {
                        Version = "1.7.5", Variants = [new CatalogModVariantDto
                        {
                            Platform = "epic", Architecture = "x64", Sha256 = new string('a', 64)
                        }]
                    }]
                }
            });
        api.Setup(x => x.BuildModDownloadUrl(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .Returns((int id, string version, string platform, string arch) =>
                $"https://api.example/v2/downloads/mod/{id}/{version}?platform={platform}&arch={arch}");
        var previous = SUSModderApiClientProvider.TryGetDefault();
        SUSModderApiClientProvider.SetDefault(api.Object);
        try
        {
            var result = await ModDownloadUrlBuilder.ResolveWithHashAsync(mod, "epic", TestContext.Current.CancellationToken);
            Assert.Contains("/13/1.7.5?platform=epic&arch=x64", result.Url);
            Assert.Equal(new string('a', 64), result.ExpectedSha256);
        }
        finally
        {
            if (previous is null) SUSModderApiClientProvider.ResetForTests();
            else SUSModderApiClientProvider.SetDefault(previous);
        }
    }

    [Fact]
    public void GetDllFileName_SourceUrlEndsWithVersion_FallsBackToModNameDll()
    {
        var mod = new ModConfiguration
        {
            ModName = "AleLuduMod",
            GitHubRepoOrLink = "https://susmodder.app/api/v2/downloads/mod/5/1.1.2?platform=steam&arch=x86"
        };

        var fileName = ModDownloadUrlBuilder.GetDllFileName(mod, "steam");

        Assert.Equal("AleLuduMod.dll", fileName);
    }

    [Fact]
    public void GetDllFileName_SourceUrlHasDllFile_UsesSourceFileName()
    {
        var mod = new ModConfiguration
        {
            ModName = "AleLuduMod",
            GitHubRepoOrLink = "https://example.com/releases/AleLudu.dll"
        };

        var fileName = ModDownloadUrlBuilder.GetDllFileName(mod, "steam");

        Assert.Equal("AleLudu.dll", fileName);
    }

    [Fact]
    public async Task ResolveWithHashAsync_Epic_PrefersX64Variant_AndPropagatesArchInUrl()
    {
        // Arrange: Town of Us Mira scenario - Epic ships only x64, Steam ships only x86.
        var mod = new ModConfiguration
        {
            Id = 13,
            ModName = "Town of Us Mira",
            ModVersion = "1.6.3b"
        };

        var detail = new CatalogModDetailDto
        {
            Id = 13,
            CurrentVersion = "1.6.3b",
            Variants = new List<CatalogModVariantDto>
            {
                new() { Platform = "steam", Architecture = "x86", Version = "1.6.3b" },
                new() { Platform = "epic", Architecture = "x64", Version = "1.6.3b",
                        Sha256 = "bb2fa2516c7b3b1338ce5ca38e445bf122457492c09c30d34b54f5fa02df3108" }
            }
        };

        var mockApi = new Mock<ISUSModderApiClient>();
        mockApi.SetupGet(x => x.BaseUrl).Returns("https://api.example/v2");
        mockApi
            .Setup(x => x.GetCatalogModDetailAsync(13, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogModDetailDto>
            {
                StatusCode = 200,
                Data = detail
            });
        mockApi
            .Setup(x => x.BuildModDownloadUrl(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .Returns((int id, string version, string platform, string arch) =>
                $"https://api.example/v2/downloads/mod/{id}/{version}?platform={platform}&arch={arch}");

        var previousDefault = SUSModderApiClientProvider.TryGetDefault();
        SUSModderApiClientProvider.SetDefault(mockApi.Object);
        try
        {
            // Act
            var result = await ModDownloadUrlBuilder.ResolveWithHashAsync(mod, "epic", TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal("x64", ExtractQueryParam(result.Url, "arch"));
            Assert.Equal("epic", ExtractQueryParam(result.Url, "platform"));
            Assert.Equal("bb2fa2516c7b3b1338ce5ca38e445bf122457492c09c30d34b54f5fa02df3108",
                result.ExpectedSha256);
        }
        finally
        {
            if (previousDefault is null)
                SUSModderApiClientProvider.ResetForTests();
            else
                SUSModderApiClientProvider.SetDefault(previousDefault);
        }
    }

    [Fact]
    public async Task ResolveWithHashAsync_Steam_FallsBackToX86_WhenX64Missing()
    {
        var mod = new ModConfiguration
        {
            Id = 13,
            ModName = "Town of Us Mira",
            ModVersion = "1.6.3b"
        };

        var detail = new CatalogModDetailDto
        {
            Id = 13,
            CurrentVersion = "1.6.3b",
            Variants = new List<CatalogModVariantDto>
            {
                new() { Platform = "steam", Architecture = "x86", Version = "1.6.3b" }
            }
        };

        var mockApi = new Mock<ISUSModderApiClient>();
        mockApi.SetupGet(x => x.BaseUrl).Returns("https://api.example/v2");
        mockApi
            .Setup(x => x.GetCatalogModDetailAsync(13, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogModDetailDto>
            {
                StatusCode = 200,
                Data = detail
            });
        mockApi
            .Setup(x => x.BuildModDownloadUrl(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .Returns((int id, string version, string platform, string arch) =>
                $"https://api.example/v2/downloads/mod/{id}/{version}?platform={platform}&arch={arch}");

        var previousDefault = SUSModderApiClientProvider.TryGetDefault();
        SUSModderApiClientProvider.SetDefault(mockApi.Object);
        try
        {
            var result = await ModDownloadUrlBuilder.ResolveWithHashAsync(mod, "steam", TestContext.Current.CancellationToken);

            Assert.Equal("x86", ExtractQueryParam(result.Url, "arch"));
        }
        finally
        {
            if (previousDefault is not null)
                SUSModderApiClientProvider.SetDefault(previousDefault);
        }
    }

    [Fact]
    public async Task ResolveWithHashAsync_Epic_FallsBackToSteamX86_WhenNoEpicVariant()
    {
        // ToU - Wygon scenario: catalog has only a steam/x86 build, but the user
        // is on Epic. The dll payload is platform-agnostic, so we should serve the
        // steam/x86 URL rather than failing with a 404 on the missing Epic variant.
        var mod = new ModConfiguration
        {
            Id = 2,
            ModName = "ToU - Wygon",
            ModVersion = "2.0.0",
            ModType = "dll"
        };

        var detail = new CatalogModDetailDto
        {
            Id = 2,
            CurrentVersion = "2.0.0",
            Variants = new List<CatalogModVariantDto>
            {
                new() { Platform = "steam", Architecture = "x86", Version = "2.0.0",
                        Sha256 = "40e7f6ebc732d7124151e2fdaa2e12a6de017308022a818440a0929d2565f976" }
            }
        };

        var mockApi = new Mock<ISUSModderApiClient>();
        mockApi.SetupGet(x => x.BaseUrl).Returns("https://api.example/v2");
        mockApi
            .Setup(x => x.GetCatalogModDetailAsync(2, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogModDetailDto>
            {
                StatusCode = 200,
                Data = detail
            });
        mockApi
            .Setup(x => x.BuildModDownloadUrl(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .Returns((int id, string version, string platform, string arch) =>
                $"https://api.example/v2/downloads/mod/{id}/{version}?platform={platform}&arch={arch}");

        var previousDefault = SUSModderApiClientProvider.TryGetDefault();
        SUSModderApiClientProvider.SetDefault(mockApi.Object);
        try
        {
            var result = await ModDownloadUrlBuilder.ResolveWithHashAsync(mod, "epic", TestContext.Current.CancellationToken);

            // The fallback variant is the only available Steam/x86 build.
            Assert.Equal("x86", ExtractQueryParam(result.Url, "arch"));
            Assert.Equal("steam", ExtractQueryParam(result.Url, "platform"));
            Assert.Equal("40e7f6ebc732d7124151e2fdaa2e12a6de017308022a818440a0929d2565f976",
                result.ExpectedSha256);
        }
        finally
        {
            if (previousDefault is not null)
                SUSModderApiClientProvider.SetDefault(previousDefault);
        }
    }

    [Fact]
    public async Task ResolveWithHashAsync_FullMod_DoesNotCrossFallbackToSteamVariant()
    {
        var mod = new ModConfiguration
        {
            Id = 8,
            ModName = "Full Mod",
            ModVersion = "1.3.0",
            ModType = "full"
        };

        var detail = new CatalogModDetailDto
        {
            Id = 8,
            CurrentVersion = "1.3.0",
            Variants = new List<CatalogModVariantDto>
            {
                new() { Platform = "steam", Architecture = "x86", Version = "1.3.0" }
            }
        };

        var mockApi = new Mock<ISUSModderApiClient>();
        mockApi.SetupGet(x => x.BaseUrl).Returns("https://api.example/v2");
        mockApi
            .Setup(x => x.GetCatalogModDetailAsync(8, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogModDetailDto>
            {
                StatusCode = 200,
                Data = detail
            });
        mockApi
            .Setup(x => x.BuildModDownloadUrl(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .Returns((int id, string version, string platform, string arch) =>
                $"https://api.example/v2/downloads/mod/{id}/{version}?platform={platform}&arch={arch}");

        var previousDefault = SUSModderApiClientProvider.TryGetDefault();
        SUSModderApiClientProvider.SetDefault(mockApi.Object);
        try
        {
            var result = await ModDownloadUrlBuilder.ResolveWithHashAsync(mod, "epic", TestContext.Current.CancellationToken);

            Assert.Equal("epic", ExtractQueryParam(result.Url, "platform"));
            Assert.Equal("x86", ExtractQueryParam(result.Url, "arch"));
            Assert.Null(result.ExpectedSha256);
        }
        finally
        {
            if (previousDefault is null)
                SUSModderApiClientProvider.ResetForTests();
            else
                SUSModderApiClientProvider.SetDefault(previousDefault);
        }
    }

    [Fact]
    public async Task ResolveWithHashAsync_PinnedVersion_DoesNotFallBackToDifferentVersionVariant()
    {
        // Modpack snapshot pins full mod version to 5.4.0. Catalog also has a Steam 5.5.0
        // variant. The resolver must pick the Epic 5.4.0 variant, not the latest or Steam one.
        var mod = new ModConfiguration
        {
            Id = 1,
            ModName = "Town of Us",
            ModVersion = "5.4.0"
        };

        var detail = new CatalogModDetailDto
        {
            Id = 1,
            CurrentVersion = "5.5.0",
            Variants = new List<CatalogModVariantDto>
            {
                new() { Platform = "steam", Architecture = "x86", Version = "5.5.0",
                        Sha256 = "0000000000000000000000000000000000000000000000000000000000000000" },
                new() { Platform = "epic", Architecture = "x64", Version = "5.4.0",
                        Sha256 = "bb2fa2516c7b3b1338ce5ca38e445bf122457492c09c30d34b54f5fa02df3108" }
            }
        };

        var mockApi = new Mock<ISUSModderApiClient>();
        mockApi.SetupGet(x => x.BaseUrl).Returns("https://api.example/v2");
        mockApi
            .Setup(x => x.GetCatalogModDetailAsync(1, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogModDetailDto>
            {
                StatusCode = 200,
                Data = detail
            });
        mockApi
            .Setup(x => x.BuildModDownloadUrl(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .Returns((int id, string version, string platform, string arch) =>
                $"https://api.example/v2/downloads/mod/{id}/{version}?platform={platform}&arch={arch}");

        var previousDefault = SUSModderApiClientProvider.TryGetDefault();
        SUSModderApiClientProvider.SetDefault(mockApi.Object);
        try
        {
            var result = await ModDownloadUrlBuilder.ResolveWithHashAsync(mod, "epic", TestContext.Current.CancellationToken);

            Assert.Equal("epic", ExtractQueryParam(result.Url, "platform"));
            Assert.Equal("x64", ExtractQueryParam(result.Url, "arch"));
            Assert.Contains("/5.4.0?", result.Url);
            Assert.Equal("bb2fa2516c7b3b1338ce5ca38e445bf122457492c09c30d34b54f5fa02df3108",
                result.ExpectedSha256);
        }
        finally
        {
            if (previousDefault is null)
                SUSModderApiClientProvider.ResetForTests();
            else
                SUSModderApiClientProvider.SetDefault(previousDefault);
        }
    }

    [Fact]
    public async Task ResolveWithHashAsync_PinnedVersion_NoMatchingVariant_FallsBackToBuildUrl()
    {
        // Modpack pins 5.4.0, but catalog only knows 5.5.0. Resolver should not pick
        // 5.5.0 silently; it should fall back to the direct download URL for 5.4.0.
        var mod = new ModConfiguration
        {
            Id = 1,
            ModName = "Town of Us",
            ModVersion = "5.4.0"
        };

        var detail = new CatalogModDetailDto
        {
            Id = 1,
            CurrentVersion = "5.5.0",
            Variants = new List<CatalogModVariantDto>
            {
                new() { Platform = "steam", Architecture = "x86", Version = "5.5.0",
                        Sha256 = "0000000000000000000000000000000000000000000000000000000000000000" }
            }
        };

        var mockApi = new Mock<ISUSModderApiClient>();
        mockApi.SetupGet(x => x.BaseUrl).Returns("https://api.example/v2");
        mockApi
            .Setup(x => x.GetCatalogModDetailAsync(1, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogModDetailDto>
            {
                StatusCode = 200,
                Data = detail
            });
        mockApi
            .Setup(x => x.BuildModDownloadUrl(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .Returns((int id, string version, string platform, string arch) =>
                $"https://api.example/v2/downloads/mod/{id}/{version}?platform={platform}&arch={arch}");

        var previousDefault = SUSModderApiClientProvider.TryGetDefault();
        SUSModderApiClientProvider.SetDefault(mockApi.Object);
        try
        {
            var result = await ModDownloadUrlBuilder.ResolveWithHashAsync(mod, "epic", TestContext.Current.CancellationToken);

            Assert.Equal("epic", ExtractQueryParam(result.Url, "platform"));
            Assert.Contains("/5.4.0?", result.Url);
            Assert.Null(result.ExpectedSha256);
        }
        finally
        {
            if (previousDefault is null)
                SUSModderApiClientProvider.ResetForTests();
            else
                SUSModderApiClientProvider.SetDefault(previousDefault);
        }
    }

    [Fact]
    public async Task ResolveWithHashAsync_DirectGitHubUrl_DoesNotSendDownloadToken()
    {
        // Custom mod (Id = 0): paczka idzie wprost z GitHuba — token backendu
        // nie może wylądować w nagłówku Authorization u obcego hosta (B17).
        var mod = new ModConfiguration
        {
            Id = 0,
            ModType = "full",
            ModVersion = "1.0.0",
            GitHubRepoOrLink = "https://github.com/example/mod/releases/download/v1/mod.zip"
        };

        var result = await ModDownloadUrlBuilder.ResolveWithHashAsync(mod, "steam", TestContext.Current.CancellationToken);

        Assert.Equal("https://github.com/example/mod/releases/download/v1/mod.zip", result.Url);
        Assert.Null(result.BackendBaseUrl);
        Assert.False(result.SendDownloadToken);
    }

    [Fact]
    public async Task ResolveWithHashAsync_BackendUrl_SendsDownloadToken()
    {
        var mod = new ModConfiguration { Id = 13, ModType = "full", ModVersion = "1.7.5" };
        var api = new Mock<ISUSModderApiClient>();
        api.Setup(x => x.GetCatalogModDetailAsync(13, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogModDetailDto>
            {
                StatusCode = 200,
                Data = new CatalogModDetailDto
                {
                    CurrentVersion = "1.7.5",
                    Variants = [new CatalogModVariantDto { Version = "1.7.5", Platform = "steam", Architecture = "x64" }]
                }
            });
        api.SetupGet(x => x.BaseUrl).Returns("https://api.example/v2");
        api.Setup(x => x.BuildModDownloadUrl(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .Returns((int id, string version, string platform, string arch) =>
                $"https://api.example/v2/downloads/mod/{id}/{version}?platform={platform}&arch={arch}");
        var previous = SUSModderApiClientProvider.TryGetDefault();
        SUSModderApiClientProvider.SetDefault(api.Object);
        try
        {
            var result = await ModDownloadUrlBuilder.ResolveWithHashAsync(mod, "steam", TestContext.Current.CancellationToken);
            Assert.True(result.SendDownloadToken);
            Assert.True(result.AllowsDownloadToken());
            Assert.Equal("https://api.example", result.BackendBaseUrl);
        }
        finally
        {
            if (previous is null) SUSModderApiClientProvider.ResetForTests();
            else SUSModderApiClientProvider.SetDefault(previous);
        }
    }

    [Fact]
    public async Task ResolveWithHashAsync_BackendUrl_ConfirmsBackendOriginSnapshot()
    {
        var mod = new ModConfiguration { Id = 13, ModType = "full", ModVersion = "1.7.5" };
        var api = new Mock<ISUSModderApiClient>();
        api.Setup(x => x.GetCatalogModDetailAsync(13, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogModDetailDto> { StatusCode = 500 });
        api.SetupGet(x => x.BaseUrl).Returns("https://api.example/v2");
        api.Setup(x => x.BuildModDownloadUrl(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .Returns((int id, string version, string platform, string arch) =>
                $"https://api.example/v2/downloads/mod/{id}/{version}?platform={platform}&arch={arch}");
        var previous = SUSModderApiClientProvider.TryGetDefault();
        SUSModderApiClientProvider.SetDefault(api.Object);
        try
        {
            var result = await ModDownloadUrlBuilder.ResolveWithHashAsync(mod, "steam", TestContext.Current.CancellationToken);
            // BackendBaseUrl pochodzi z tej samej migawki klienta co URL (bez re-read providera).
            Assert.Equal("https://api.example", result.BackendBaseUrl);
            Assert.True(result.AllowsDownloadToken());
        }
        finally
        {
            if (previous is null) SUSModderApiClientProvider.ResetForTests();
            else SUSModderApiClientProvider.SetDefault(previous);
        }
    }

    [Fact]
    public async Task ResolveWithHashAsync_ExceptionPath_UsesSameClientSnapshotForTrustedBackend()
    {
        var mod = new ModConfiguration { Id = 13, ModType = "full", ModVersion = "1.7.5" };
        var api = new Mock<ISUSModderApiClient>();
        api.Setup(x => x.GetCatalogModDetailAsync(13, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("network down"));
        api.SetupGet(x => x.BaseUrl).Returns("https://snapshot.example/v2");
        var previous = SUSModderApiClientProvider.TryGetDefault();
        SUSModderApiClientProvider.SetDefault(api.Object);
        try
        {
            var result = await ModDownloadUrlBuilder.ResolveWithHashAsync(mod, "steam", TestContext.Current.CancellationToken);
            Assert.Equal("https://snapshot.example", result.BackendBaseUrl);
            Assert.StartsWith("https://snapshot.example/v2/downloads/mod/13/1.7.5", result.Url);
            Assert.True(result.AllowsDownloadToken());
        }
        finally
        {
            if (previous is null) SUSModderApiClientProvider.ResetForTests();
            else SUSModderApiClientProvider.SetDefault(previous);
        }
    }

    [Fact]
    public async Task ResolveWithHashAsync_ClientNull_BackendUrlHasNoTrustedOrigin_NoToken()
    {
        // Bez skonfigurowanego klienta zaufanym źródłem byłby odczyt z appsettings + fallback
        // „https://susmodder.app/api/v2". Nie mamy tego potwierdzonego z tym samym snapshotem, więc
        // nie wysyłamy tokenu.
        var mod = new ModConfiguration { Id = 13, ModType = "full", ModVersion = "1.7.5" };
        var previous = SUSModderApiClientProvider.TryGetDefault();
        SUSModderApiClientProvider.ResetForTests();
        try
        {
            var result = await ModDownloadUrlBuilder.ResolveWithHashAsync(mod, "steam", TestContext.Current.CancellationToken);
            Assert.Contains("/downloads/mod/13/1.7.5", result.Url);
            Assert.Null(result.BackendBaseUrl);
            Assert.False(result.SendDownloadToken);
            Assert.False(result.AllowsDownloadToken());
        }
        finally
        {
            if (previous is not null) SUSModderApiClientProvider.SetDefault(previous);
        }
    }

    [Fact]
    public async Task ResolveWithHashAsync_DirectUrl_DoesNotAllowTokenEvenOnBackendSameOrigin()
    {
        // Direct URL z hosta identycznego z backendem — nadal brak zaufanego pochodzenia.
        var mod = new ModConfiguration
        {
            Id = 0,
            ModType = "full",
            ModVersion = "1.0.0",
            GitHubRepoOrLink = "https://susmodder.app/api/v2/downloads/mod/13/1.7.5?platform=steam"
        };
        var result = await ModDownloadUrlBuilder.ResolveWithHashAsync(mod, "steam", TestContext.Current.CancellationToken);
        Assert.Null(result.BackendBaseUrl);
        Assert.False(result.SendDownloadToken);
        Assert.False(result.AllowsDownloadToken());
    }

    [Theory]
    [InlineData("https://api.example/downloads/mod/1", "https://api.example/v2", true)]
    [InlineData("https://API.EXAMPLE/downloads/mod/1", "https://api.example/v2", true)]
    [InlineData("https://api.example:443/downloads/mod/1", "https://api.example/v2", true)]
    [InlineData("https://api.example/downloads/mod/1", "http://api.example/v2", false)]
    [InlineData("https://api.example:8443/downloads/mod/1", "https://api.example/v2", false)]
    [InlineData("https://evil.example/downloads/mod/1", "https://api.example/v2", false)]
    [InlineData("http://api.example/downloads/mod/1", "https://api.example/v2", false)]
    [InlineData("https://user:pw@api.example/downloads/mod/1", "https://api.example/v2", false)]
    [InlineData("not-a-url", "https://api.example/v2", false)]
    [InlineData("https://api.example/downloads/mod/1", null, false)]
    public void AllowsDownloadToken_RequiresSameHttpsOriginAndNoUserInfo(string url, string? backendBaseUrl, bool expected)
    {
        Assert.Equal(expected, ModDownloadOriginPolicy.AllowsDownloadToken(url, backendBaseUrl));
    }

    [Fact]
    public void ModDownloadResolution_AllowsDownloadToken_RequiresFlagAndSameOrigin()
    {
        Assert.False(new ModDownloadResolution
        {
            Url = "https://api.example/x", BackendBaseUrl = "https://api.example/v2", SendDownloadToken = false
        }.AllowsDownloadToken());

        Assert.True(new ModDownloadResolution
        {
            Url = "https://api.example:443/x", BackendBaseUrl = "https://api.example/v2", SendDownloadToken = true
        }.AllowsDownloadToken());

        Assert.False(new ModDownloadResolution
        {
            Url = "https://evil.example/x", BackendBaseUrl = "https://api.example/v2", SendDownloadToken = true
        }.AllowsDownloadToken());
    }

    private static string? ExtractQueryParam(string url, string name)
    {
        var idx = url.IndexOf('?');
        if (idx < 0) return null;
        var query = url[(idx + 1)..];
        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2 && kv[0] == name)
                return Uri.UnescapeDataString(kv[1]);
        }
        return null;
    }
}
