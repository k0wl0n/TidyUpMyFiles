using System.Globalization;
using TidyUpMyFiles.Core.Engine;

namespace TidyUpMyFiles.Core.Tests;

public class TokenRendererTests
{
    private static readonly TokenRenderer Renderer = new(DateTimeOffset.FromUnixTimeSeconds(1_767_225_600), TimeZoneInfo.Utc);

    private static readonly FileFacts Report = new(@"C:\tmp\Report Final.pdf")
    {
        Created = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), // 2023-11-14
        Modified = DateTimeOffset.FromUnixTimeSeconds(1_710_000_000), // 2024-03-09
        Added = DateTimeOffset.FromUnixTimeSeconds(1_720_000_000), // 2024-07-03
    };

    [Fact]
    public void BasicTokens()
    {
        Assert.Equal("Report Final.pdf", Renderer.Render("{name}.{ext}", Report));
        Assert.Equal("pdf/Report Final", Renderer.Render("{kind}/{name}", Report));
        Assert.Equal("Report Final 3", Renderer.Render("{name} {counter}", Report, counter: 3));
    }

    [Fact]
    public void DateTokens()
    {
        Assert.Equal("2026-01-01", Renderer.Render("{date:yyyy-MM-dd}", Report));
        Assert.Equal("2023", Renderer.Render("{created:yyyy}", Report));
        Assert.Equal("03", Renderer.Render("{modified:MM}", Report));
        Assert.Equal("~/Pictures/Screenshots/2024-07", Renderer.Render("~/Pictures/Screenshots/{added.year}-{added.month}", Report));
        Assert.Equal("03", Renderer.Render("{added.day}", Report));
    }

    [Fact]
    public void UnknownTokens_StayVisible()
    {
        Assert.Equal("{nope} {added.century} {foo:bar}", Renderer.Render("{nope} {added.century} {foo:bar}", Report));
        Assert.Equal("{unclosed", Renderer.Render("{unclosed", Report));
        Assert.Equal("{date:}", Renderer.Render("{date:}", Report));
    }

    [Fact]
    public void Added_FallsBackToCreated()
    {
        Assert.Equal("2023", Renderer.Render("{added.year}", Report with { Added = null }));
    }

    [Fact]
    public void TakenFallsBackAndMissingDatesSayUnknown()
    {
        Assert.Equal("2023", Renderer.Render("{taken.year}", Report with { Added = null }));
        var bare = new FileFacts(@"C:\tmp\x.txt");
        Assert.Equal("unknown", Renderer.Render("{created:yyyy}", bare));
        Assert.Equal("{created.year}", Renderer.Render("{created.year}", bare));
    }

    [Fact]
    public void MonthName_IsEnglishLikeTheMacFormatter()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.Equal("July", Renderer.Render("{added.monthname}", Report));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void DatesUseTheEngineTimeZone()
    {
        var plusNine = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(9), "test", "test");
        var renderer = new TokenRenderer(DateTimeOffset.FromUnixTimeSeconds(1_767_225_600 - 3_600), plusNine); // 2025-12-31 23:00 UTC
        Assert.Equal("2026-01-01 08", renderer.Render("{date:yyyy-MM-dd HH}", Report));
    }

    [Fact]
    public void UsesCounter_FindsTheToken()
    {
        Assert.True(TokenRenderer.UsesCounter("{name} {counter}"));
        Assert.False(TokenRenderer.UsesCounter("{name}"));
    }

    [Theory]
    [InlineData("yyyy-MM-dd", "yyyy-MM-dd")]
    [InlineData("EEEE d MMMM", "dddd d MMMM")]
    [InlineData("EEE", "ddd")]
    [InlineData("h:mm a", "h:mm tt")]
    [InlineData("'week' w", @"'week' \w")]
    [InlineData("yy", "yy")]
    [InlineData("y", "yyyy")]
    [InlineData("SSS", "fff")]
    [InlineData("HH'h'mm", "HH'h'mm")]
    [InlineData("d ''yy", @"d \'yy")]
    [InlineData(@"'a\b'", @"'a\\b'")]
    [InlineData(@"'x\'", @"'x\\'")]
    public void DatePattern_Translates(string unicode, string expected) =>
        Assert.Equal(expected, DatePattern.ToDotNet(unicode));

    [Fact]
    public void DatePattern_FormatsLikeTheMacFormatter()
    {
        var date = new DateTimeOffset(2026, 3, 4, 15, 7, 9, TimeSpan.Zero); // a Wednesday
        Assert.Equal("Wednesday 4 March", DatePattern.Format(date, "EEEE d MMMM"));
        Assert.Equal("3:07 PM", DatePattern.Format(date, "h:mm a"));
        Assert.Equal("4", DatePattern.Format(date, "d"));
        Assert.Equal("26-03", DatePattern.Format(date, "yy-MM"));
    }

    [Fact]
    public void DatePattern_KeepsBackslashesInQuotedText()
    {
        var date = new DateTimeOffset(2026, 3, 4, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(@"a\b", DatePattern.Format(date, @"'a\b'"));
        Assert.Equal(@"x\", DatePattern.Format(date, @"'x\'"));
    }

    [Fact]
    public void DatePattern_RejectedPatternGivesNull() =>
        Assert.Null(DatePattern.FormatDotNet(DateTimeOffset.UnixEpoch, "%"));

    [Fact]
    public void Render_DoesNotThrowOnABackslashPattern() =>
        Assert.Equal(@"x\", Renderer.Render(@"{date:'x\'}", Report));
}
