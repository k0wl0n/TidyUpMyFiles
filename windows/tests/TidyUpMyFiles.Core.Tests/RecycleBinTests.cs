using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Platform;
using Xunit.Abstractions;

namespace TidyUpMyFiles.Core.Tests;

/// <summary>A <see cref="FactAttribute"/> that runs only when <c>TIDYUP_TEST_REAL_RECYCLE_BIN=1</c>.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RealRecycleBinFactAttribute : FactAttribute
{
    public RealRecycleBinFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("TIDYUP_TEST_REAL_RECYCLE_BIN") != "1")
        {
            Skip = "Uses the real Recycle Bin; set TIDYUP_TEST_REAL_RECYCLE_BIN=1 to run it by hand (never in CI).";
        }
    }
}

public sealed class RecycleBinTests(ITestOutputHelper output) : SandboxTest
{
    [RealRecycleBinFact]
    [Trait("Category", "RealRecycleBin")]
    public void SystemTrash_ReturnsRecycledPath()
    {
        var file = MakeFile($"tidyup-recycle-test-{Guid.NewGuid():N}.txt", contents: "recycle me");

        var recycled = new SystemTrash().Trash(file);
        output.WriteLine($"Recycled {file} to {recycled}");

        Assert.False(File.Exists(file));
        Assert.Contains(@"\$Recycle.Bin\", recycled, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("recycle me", File.ReadAllText(recycled));

        // Undo works by moving it back and removing its $I index file; that also keeps the real Recycle Bin clean.
        File.Move(recycled, file);
        Assert.True(File.Exists(file));
        if (UndoService.RecycleBinIndexFile(recycled) is { } index)
        {
            File.Delete(index);
        }
    }

    [Theory]
    [InlineData(unchecked((int)0x80270027), "in use")]
    [InlineData(unchecked((int)0x80270028), "in use")]
    [InlineData(unchecked((int)0x80070020), "in use")]
    [InlineData(unchecked((int)0x80270021), "didn't allow")]
    [InlineData(unchecked((int)0x80070005), "didn't allow")]
    [InlineData(unchecked((int)0x8027001D), "too long")]
    [InlineData(unchecked((int)0x8027001E), "too long")]
    [InlineData(unchecked((int)0x80270038), "too long")]
    [InlineData(unchecked((int)0x80270023), "Couldn't find")]
    [InlineData(unchecked((int)0x80270024), "Couldn't find")]
    [InlineData(unchecked((int)0x80070002), "Couldn't find")]
    [InlineData(unchecked((int)0x80270099), "error 0x80270099")]
    public void Failure_PutsShellCodesInPlainWords(int hresult, string expected)
    {
        var failure = RecycleBin.Failure(@"C:\Users\someone\Downloads\report.pdf", hresult);

        Assert.IsType<RecycleFailedException>(failure);
        Assert.Contains(expected, failure.Message, StringComparison.Ordinal);
        Assert.Contains("report.pdf", failure.Message, StringComparison.Ordinal);
        Assert.Equal(failure.Message, ActionExecutor.PlainWords(failure));
    }

    [Fact]
    public void Failure_ForANukeOrMissingBin_IsNoRecycleBin()
    {
        Assert.IsType<NoRecycleBinException>(RecycleBin.Failure(@"D:\big.iso", unchecked((int)0x80270037)));
        Assert.IsType<NoRecycleBinException>(RecycleBin.Failure(@"D:\big.iso", unchecked((int)0x8027003A)));
    }
}
