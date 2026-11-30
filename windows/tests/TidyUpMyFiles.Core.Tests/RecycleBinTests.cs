using TidyUpMyFiles.Core.Execution;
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

        // Undo works by moving it back; that also keeps the real Recycle Bin clean.
        File.Move(recycled, file);
        Assert.True(File.Exists(file));
    }
}
