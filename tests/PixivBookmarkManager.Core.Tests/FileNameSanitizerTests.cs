using PixivBookmarkManager.Core.Services.Helpers;
using Xunit;

namespace PixivBookmarkManager.Core.Tests;

public class FileNameSanitizerTests
{
    [Fact]
    public void SanitizeSegment_ReplacesIllegalAndControlChars()
    {
        var raw = "a<b>c:d\"e/f\\g|h?i*j\u0001k";
        var result = FileNameSanitizer.SanitizeSegment(raw);

        Assert.Equal("a_b_c_d_e_f_g_h_i_j_k", result);
    }

    [Fact]
    public void SanitizeSegment_TrimsTrailingDotsAndSpaces()
    {
        var raw = "  artist name ...  ";
        var result = FileNameSanitizer.SanitizeSegment(raw);

        Assert.Equal("artist name", result);
    }

    [Theory]
    [InlineData("CON", "CON_")]
    [InlineData("con", "con_")]
    [InlineData("NUL", "NUL_")]
    [InlineData("COM1", "COM1_")]
    [InlineData("LPT9", "LPT9_")]
    [InlineData("AUX.txt", "AUX_.txt")]
    public void SanitizeSegment_GuardsWindowsReservedNames(string input, string expected)
    {
        var result = FileNameSanitizer.SanitizeSegment(input);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void SanitizeSegment_TruncatesToMaxLength()
    {
        var raw = new string('a', 120);
        var result = FileNameSanitizer.SanitizeSegment(raw, maxLength: 32);

        Assert.Equal(32, result.Length);
    }

    [Fact]
    public void SanitizeSegment_ReturnsFallbackWhenEmptyOrWhitespace()
    {
        Assert.Equal("unknown", FileNameSanitizer.SanitizeSegment("   "));
        Assert.Equal("fallback", FileNameSanitizer.SanitizeSegment("...", fallback: "fallback"));
    }

    [Fact]
    public void FormatFolderName_ReplacesPlaceholdersAndSanitizes()
    {
        var result = FileNameSanitizer.FormatFolderName("{UserId}_{UserName}", 12345, "Artist:Name?");

        Assert.Equal("12345_Artist_Name_", result);
    }

    [Fact]
    public void FormatFileName_ReplacesAllPlaceholdersAndAddsExtension()
    {
        var result = FileNameSanitizer.FormatFileName(
            "{IllustId}_p{PageIndex}_{Title}_{UserId}_{UserName}",
            987654,
            2,
            "My/Art:Title",
            42,
            "Painter*X",
            ".png");

        Assert.Equal("987654_p2_My_Art_Title_42_Painter_X.png", result);
    }

    [Fact]
    public void SanitizeSegment_GuardsReservedNameWithTrailingSpacesBeforeDot()
    {
        Assert.Equal("CON_.txt", FileNameSanitizer.SanitizeSegment("CON   .txt"));
        Assert.Equal("aux_.png", FileNameSanitizer.SanitizeSegment("aux  .png"));
    }

    [Fact]
    public void SanitizeSegment_DoesNotSplitUtf16SurrogatePairOnTruncate()
    {
        // "ab🎨" has length 4 (two BMP chars + 2-char surrogate pair)
        var raw = "ab\U0001F3A8cd";
        var truncated = FileNameSanitizer.SanitizeSegment(raw, maxLength: 3);

        Assert.Equal("ab", truncated);
        Assert.False(char.IsHighSurrogate(truncated[^1]));
    }

    [Fact]
    public void FormatFileName_SanitizesDirtyExtension()
    {
        var result = FileNameSanitizer.FormatFileName("{IllustId}_p{PageIndex}", 100, 0, "t", 1, "u", ".jpg?foo=bar/../");
        Assert.Equal("100_p0.jpg", result);
    }
}
