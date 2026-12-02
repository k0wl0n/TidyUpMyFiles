using TidyUpMyFiles.Core.Model;

namespace TidyUpMyFiles.Core.Tests;

public class TextMatchUnicodeTests
{
    private const string Composed = "café";
    private const string Decomposed = "café";

    [Theory]
    [InlineData(Composed, Decomposed)]
    [InlineData(Decomposed, Composed)]
    public void AccentsMatchWhetherComposedOrDecomposed(string rule, string fileName)
    {
        Assert.True(new TextMatch { Contains = rule }.Matches($"{fileName}.pdf"));
        Assert.True(new TextMatch { StartsWith = rule }.Matches($"{fileName}.pdf"));
        Assert.True(new TextMatch { EndsWith = rule }.Matches($"my {fileName}"));
        Assert.True(new TextMatch { EqualsText = rule }.Matches(fileName));
        Assert.True(new TextMatch { Glob = $"{rule}*" }.Matches($"{fileName}.pdf"));
    }

    [Fact]
    public void RegexReadsTheNormalizedFileName() =>
        Assert.True(new TextMatch { Regex = "^café$" }.Matches(Decomposed));
}
