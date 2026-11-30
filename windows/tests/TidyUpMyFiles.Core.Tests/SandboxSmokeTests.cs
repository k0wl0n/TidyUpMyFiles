namespace TidyUpMyFiles.Core.Tests;

public sealed class SandboxSmokeTests : SandboxTest
{
    [Fact]
    public void SandboxTest_CreatesAndRemovesRoot()
    {
        Assert.True(Directory.Exists(Root));
        Assert.True(File.Exists(MakeFile("a.txt")));

        Dispose();
        Assert.False(Directory.Exists(Root));
    }
}
