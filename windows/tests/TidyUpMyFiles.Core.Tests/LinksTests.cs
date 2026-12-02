using TidyUpMyFiles.Core.Platform;

namespace TidyUpMyFiles.Core.Tests;

public sealed class LinksTests : SandboxTest
{
    [Fact]
    public void CreateJunction_RefusesAFolderThatAlreadyExists()
    {
        var target = Path.Combine(Root, "Real");
        Directory.CreateDirectory(target);
        var existing = Path.Combine(Root, "Taken");
        Directory.CreateDirectory(existing);

        try
        {
            Assert.ThrowsAny<IOException>(() => Links.CreateJunction(existing, target));
            Assert.True(Directory.Exists(existing), "a folder someone else made is never removed");
            Assert.Null(new DirectoryInfo(existing).LinkTarget);
        }
        finally
        {
            if (new DirectoryInfo(existing).LinkTarget is not null)
            {
                Directory.Delete(existing);
            }
        }
    }

    [Fact]
    public void CreateJunction_MakesALinkToTheTarget()
    {
        var target = Path.Combine(Root, "Real");
        Directory.CreateDirectory(target);
        var link = Path.Combine(Root, "Link");

        Links.CreateJunction(link, target);

        try
        {
            Assert.Equal(target, new DirectoryInfo(link).LinkTarget);
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public void CreateJunction_WhenWindowsRefuses_RemovesOnlyTheEmptyFolderItMade()
    {
        var target = Path.Combine(Root, "Real");
        Directory.CreateDirectory(target);
        var link = Path.Combine(Root, "Link");

        Assert.ThrowsAny<IOException>(() => Links.CreateJunction(link, target,
            setReparsePoint: (_, _) => throw new IOException("refused")));

        Assert.False(Directory.Exists(link));
        Assert.True(Directory.Exists(target));
    }
}
