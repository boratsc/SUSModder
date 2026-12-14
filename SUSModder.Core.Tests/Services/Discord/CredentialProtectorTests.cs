using SUSModder.Core.Services.Discord;
using Xunit;

namespace SUSModder.Core.Tests.Services.Discord;

/// <summary>
/// SUS-72 (SUStats/logowanie Discord): CredentialProtector. Testy zależne od DPAPI wracają wcześnie poza Windows
/// (wzorzec repo: <c>if (!OperatingSystem.IsWindows()) return;</c>). Wyłącznie sztuczne dane testowe.
/// </summary>
public class CredentialProtectorTests
{
    [Fact]
    public void Protect_Null_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => CredentialProtector.Protect(null!));
    }

    [Fact]
    public void Unprotect_Null_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => CredentialProtector.Unprotect(null!));
    }

    [Fact]
    public void NonWindows_ProtectAndUnprotect_ThrowPlatformNotSupported()
    {
        if (OperatingSystem.IsWindows()) return;

        Assert.Throws<PlatformNotSupportedException>(() => CredentialProtector.Protect("fake-refresh-token"));
        Assert.Throws<PlatformNotSupportedException>(() => CredentialProtector.Unprotect("ZmFrZQ=="));
    }

    [Fact]
    public void Windows_RoundTrip_RestoresPlaintextAndCiphertextDiffers()
    {
        if (!OperatingSystem.IsWindows()) return;

        const string plain = "fake-token-ąęś-123";
        var protectedValue = CredentialProtector.Protect(plain);

        Assert.NotEqual(plain, protectedValue);
        Assert.DoesNotContain("fake-token", protectedValue);
        Assert.Equal(plain, CredentialProtector.Unprotect(protectedValue));
    }

    [Fact]
    public void Windows_EmptyString_RoundTrips()
    {
        if (!OperatingSystem.IsWindows()) return;

        Assert.Equal(string.Empty, CredentialProtector.Unprotect(CredentialProtector.Protect(string.Empty)));
    }

    [Fact]
    public void Windows_CorruptCiphertext_ThrowsCredentialProtectionException()
    {
        if (!OperatingSystem.IsWindows()) return;

        var ex = Assert.Throws<CredentialProtectionException>(() => CredentialProtector.Unprotect(Convert.ToBase64String(new byte[] { 1, 2, 3, 4 })));
        Assert.NotNull(ex.InnerException);
        Assert.Contains("zaloguj", ex.Message);
    }

    [Fact]
    public void Windows_NonBase64Input_ThrowsFormatException()
    {
        // BUG?: Unprotect łapie tylko CryptographicException; niepoprawny Base64 (np. uszkodzony plik poświadczeń)
        // wycieka jako FormatException zamiast CredentialProtectionException. Charakteryzujemy obecne zachowanie.
        if (!OperatingSystem.IsWindows()) return;

        Assert.Throws<FormatException>(() => CredentialProtector.Unprotect("to nie jest base64!!"));
    }
}
