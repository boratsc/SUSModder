using SUSModder.Core.Models;
using SUSModder.Core.Validators;
using Xunit;

namespace SUSModder.Core.Tests.Validators;

public class CommunityChatMessageValidatorTests
{
    private const string ValidText = "abcdefghij";

    // ── Długość (10–280 jednostek UTF-16 po trim) ───────────────────────────

    [Theory]
    [InlineData(9, false, CommunityChatErrorCodes.ContentTooShort)]
    [InlineData(10, true, null)]
    [InlineData(280, true, null)]
    [InlineData(281, false, CommunityChatErrorCodes.ContentTooLong)]
    public void Validate_LengthBoundary_MatchesLimits(int length, bool expectedValid, string? expectedCode)
    {
        var content = new string('a', length);

        var (isValid, errorCode) = CommunityChatMessageValidator.Validate(content);

        Assert.Equal(expectedValid, isValid);
        Assert.Equal(expectedCode, errorCode);
    }

    [Fact]
    public void Validate_WhitespaceAroundContent_MeasuresTrimmedLength()
    {
        var content = "   " + ValidText + "   ";

        Assert.Equal(10, CommunityChatMessageValidator.MeasureLength(content));

        var (isValid, errorCode) = CommunityChatMessageValidator.Validate(content);

        Assert.True(isValid);
        Assert.Null(errorCode);
    }

    [Theory]
    [InlineData("        ")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("     ")]
    public void Validate_EmptyContent_ReturnsTooShort(string? content)
    {
        var (isValid, errorCode) = CommunityChatMessageValidator.Validate(content);

        Assert.False(isValid);
        Assert.Equal(CommunityChatErrorCodes.ContentTooShort, errorCode);
    }

    [Fact]
    public void MeasureLength_Emoji_CountsUtf16CodeUnits()
    {
        // 5 emoji = 10 jednostek UTF-16 (każde emoji to para surrogate).
        var fiveEmoji = string.Concat(Enumerable.Repeat("\U0001F600", 5));

        Assert.Equal(10, CommunityChatMessageValidator.MeasureLength(fiveEmoji));

        var (isValid, errorCode) = CommunityChatMessageValidator.Validate(fiveEmoji);
        Assert.True(isValid);
        Assert.Null(errorCode);
    }

    [Fact]
    public void Validate_FourEmoji_ReturnsTooShort_BecauseUtf16Units()
    {
        // 4 emoji = 8 jednostek UTF-16, 4 klastry graficzne — limit liczy UTF-16, nie grafy.
        var fourEmoji = string.Concat(Enumerable.Repeat("\U0001F600", 4));

        Assert.Equal(8, CommunityChatMessageValidator.MeasureLength(fourEmoji));

        var (isValid, errorCode) = CommunityChatMessageValidator.Validate(fourEmoji);
        Assert.False(isValid);
        Assert.Equal(CommunityChatErrorCodes.ContentTooShort, errorCode);
    }

    [Fact]
    public void Validate_CombiningCharacters_CountsCodeUnits()
    {
        // "e" + combining acute = 2 jednostki UTF-16.
        var content = "e\u0301e\u0301e\u0301e\u0301e\u0301";

        Assert.Equal(10, CommunityChatMessageValidator.MeasureLength(content));

        var (isValid, errorCode) = CommunityChatMessageValidator.Validate(content);
        Assert.True(isValid);
        Assert.Null(errorCode);
    }

    // ── Znaki sterujące ─────────────────────────────────────────────────────

    [Fact]
    public void Validate_ControlCharacter_ReturnsControlCharacterError()
    {
        var (isValid, errorCode) = CommunityChatMessageValidator.Validate("abcdefghij\u0001");

        Assert.False(isValid);
        Assert.Equal(CommunityChatErrorCodes.ContentContainsControlCharacter, errorCode);
    }

    [Theory]
    [InlineData("abcdefghij\nklmnop")]
    [InlineData("abcdefghij\r\nklmnop")]
    public void Validate_InnerNewline_ReturnsNewlineError(string content)
    {
        var (isValid, errorCode) = CommunityChatMessageValidator.Validate(content);

        Assert.False(isValid);
        Assert.Equal(CommunityChatErrorCodes.ContentContainsNewline, errorCode);
    }

    // ── Reguła linków Discord ───────────────────────────────────────────────

    [Theory]
    [InlineData("join https://discord.gg/abc123 now")]
    [InlineData("join discord.gg/abc123 now")]
    [InlineData("JOIN HTTPS://DISCORD.GG/ABC123 NOW")]
    [InlineData("readme.md describes notes.txt")]
    [InlineData("graj w C:/Users/Player/Game")]
    [InlineData("ends with e.g. and more text")]
    [InlineData("join discord.gg/abc123, thanks")]
    [InlineData("zaproszenie discord.gg/abc123.")]
    [InlineData("zaproszenie (discord.gg/abc123)")]
    public void Validate_LegitContent_ReturnsValid(string content)
    {
        var (isValid, errorCode) = CommunityChatMessageValidator.Validate(content);

        Assert.True(isValid);
        Assert.Null(errorCode);
    }

    [Theory]
    [InlineData("discord.gg.evil.com/abc123")]
    [InlineData("https://notdiscord.gg/abc123")]
    [InlineData("https://discordapp.com/invite")]
    [InlineData("https://example.com/discord.gg/abc123")]
    [InlineData("https://example.com/abc")]
    [InlineData("www.example.com")]
    [InlineData("discord.gg/abc123 and https://example.com")]
    [InlineData("https://discord.gg/abc123/extra")]
    [InlineData("visit discord.gg now")]
    [InlineData("odwiedz evil-site.com teraz")]
    [InlineData("odwiedz 123example.com teraz")]
    [InlineData("odwiedz evil-site.com/path teraz")]
    [InlineData("123discord.gg/abc123")]
    [InlineData("discord-gg.com/abc123")]
    [InlineData("discord.gg/abc123,evil-site.com")]
    public void Validate_DisallowedUrl_ReturnsDisallowedUrl(string content)
    {
        var (isValid, errorCode) = CommunityChatMessageValidator.Validate(content);

        Assert.False(isValid);
        Assert.Equal(CommunityChatErrorCodes.DisallowedUrl, errorCode);
    }

    [Theory]
    [InlineData("discord.gg/abc123 and discord.gg/def456")]
    [InlineData("discord.gg/abc123,discord.gg/def456")]
    [InlineData("discord.gg/abc123, discord.gg/def456")]
    [InlineData("discord.gg/abc123;discord.gg/def456")]
    public void Validate_TooManyLinks_ReturnsTooManyLinks(string content)
    {
        var (isValid, errorCode) = CommunityChatMessageValidator.Validate(content);

        Assert.False(isValid);
        Assert.Equal(CommunityChatErrorCodes.TooManyLinks, errorCode);
    }

    [Fact]
    public void FindLinks_CountsBareDiscordInviteOnce()
    {
        var links = CommunityChatMessageValidator.FindLinks("discord.gg/abc123");

        Assert.Single(links);
        Assert.True(CommunityChatMessageValidator.IsDiscordInviteLink(links[0]));
    }

    [Theory]
    [InlineData("https://user@discord.gg/abc123")]
    [InlineData("https://discord.gg:443/abc123")]
    [InlineData("ftp://discord.gg/abc123")]
    public void IsDiscordInviteLink_RejectsUnsafeUrls(string url)
    {
        Assert.False(CommunityChatMessageValidator.IsDiscordInviteLink(url));
    }

    // ── Znaki sterujące sprawdzane w oryginalnej treści (przed trimem) ──────

    [Theory]
    [InlineData("\nabcdefghij")]
    [InlineData("abcdefghij\n")]
    [InlineData("\rabcdefghij")]
    [InlineData("abcdefghij\r")]
    [InlineData("\r\nabcdefghij")]
    [InlineData("abcdefghij\r\n")]
    [InlineData("\nabcdefghij\n")]
    public void Validate_LeadingOrTrailingNewline_IsNotSilentlyTrimmed(string content)
    {
        var (isValid, errorCode) = CommunityChatMessageValidator.Validate(content);

        Assert.False(isValid);
        Assert.Equal(CommunityChatErrorCodes.ContentContainsNewline, errorCode);
    }

    [Theory]
    [InlineData("\tabcdefghij")]
    [InlineData("abcdefghij\t")]
    [InlineData("\tabcdefghij\t")]
    public void Validate_LeadingOrTrailingTab_IsNotSilentlyTrimmed(string content)
    {
        var (isValid, errorCode) = CommunityChatMessageValidator.Validate(content);

        Assert.False(isValid);
        Assert.Equal(CommunityChatErrorCodes.ContentContainsControlCharacter, errorCode);
    }

    [Fact]
    public void Validate_InnerTab_ReturnsControlCharacterError()
    {
        var (isValid, errorCode) = CommunityChatMessageValidator.Validate("abc\tdefghij");

        Assert.False(isValid);
        Assert.Equal(CommunityChatErrorCodes.ContentContainsControlCharacter, errorCode);
    }

    [Fact]
    public void Validate_TooShortWithTrailingNewline_ReturnsNewlineError()
    {
        // Kontrola znaków sterujących ma pierwszeństwo przed pomiarem długości.
        var (isValid, errorCode) = CommunityChatMessageValidator.Validate("abc\n");

        Assert.False(isValid);
        Assert.Equal(CommunityChatErrorCodes.ContentContainsNewline, errorCode);
    }

    [Fact]
    public void Validate_NewlineOnly_ReturnsNewlineError()
    {
        var (isValid, errorCode) = CommunityChatMessageValidator.Validate("\n");

        Assert.False(isValid);
        Assert.Equal(CommunityChatErrorCodes.ContentContainsNewline, errorCode);
    }

    [Fact]
    public void Validate_SpacesAroundValidMessage_ReturnsValid()
    {
        // Zwykłe spacje nadal są obcinane i nie liczone w długości.
        var (isValid, errorCode) = CommunityChatMessageValidator.Validate("   abcdefghij   ");

        Assert.True(isValid);
        Assert.Null(errorCode);
        Assert.Equal(10, CommunityChatMessageValidator.MeasureLength("   abcdefghij   "));
    }

    [Fact]
    public void Validate_TooLongWithTrailingNewline_ReturnsNewlineError()
    {
        var content = new string('a', 281) + "\n";

        var (isValid, errorCode) = CommunityChatMessageValidator.Validate(content);

        Assert.False(isValid);
        Assert.Equal(CommunityChatErrorCodes.ContentContainsNewline, errorCode);
    }

    [Fact]
    public void FindLinks_SplitsInvitesSeparatedByPunctuation()
    {
        var links = CommunityChatMessageValidator.FindLinks("discord.gg/abc123,discord.gg/def456");

        Assert.Equal(2, links.Count);
    }
}
