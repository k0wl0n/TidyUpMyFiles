using System.Diagnostics;
using TidyUpMyFiles.Core.Engine;

namespace TidyUpMyFiles.Core.Tests;

[Collection("Environment")]
public sealed class PathToolsTests : SandboxTest
{
    [Fact]
    public void ExpandTilde_UsesUserProfile()
    {
        DemoHome.Run(Root, () =>
        {
            Assert.Equal(Root, PathTools.HomeDirectory);
            Assert.True(PathTools.IsDemoHome);
            Assert.Equal(Root, PathTools.ExpandTilde("~"));
            Assert.Equal(Path.Combine(Root, "Downloads"), PathTools.ExpandTilde("~/Downloads"));
            Assert.Equal(Path.Combine(Root, "Downloads"), PathTools.ExpandTilde(@"~\Downloads"));
            Assert.Equal("~other", PathTools.ExpandTilde("~other"));
        });
    }

    [Fact]
    public void HomeDirectory_IsTheProfileWithoutDemoHome()
    {
        DemoHome.Run("", () =>
        {
            Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), PathTools.HomeDirectory);
            Assert.False(PathTools.IsDemoHome);
        });
    }

    [Fact]
    public void ResolveFolder_AcceptsDriveUncAndForwardSlashes()
    {
        Assert.Equal(@"C:\x", PathTools.ResolveFolder("C:/x", Inbox));
        Assert.Equal(@"D:\x", PathTools.ResolveFolder(@"D:\x", Inbox));
        Assert.Equal(@"\\srv\share\x", PathTools.ResolveFolder(@"\\srv\share\x", Inbox));
        Assert.Equal(Path.Combine(Inbox, "Invoices", "2026"), PathTools.ResolveFolder("Invoices/2026", Inbox));
    }

    [Fact]
    public void ResolveFolder_ExpandsTilde()
    {
        DemoHome.Run(Root, () =>
            Assert.Equal(Path.Combine(Root, "Archive"), PathTools.ResolveFolder("~/Archive", Inbox)));
    }

    [Fact]
    public void Sanitize_ReplacesWindowsCharsAndReservedNames()
    {
        Assert.Equal("a-b-c-d-.txt", PathTools.SanitizeFileName("a<b>c:d?.txt"));
        Assert.Equal("a-b-c-d-e-f-g", PathTools.SanitizeFileName("a/b\\c*d\"e|f\ng"));
        Assert.Equal("_CON.txt", PathTools.SanitizeFileName("CON.txt"));
        Assert.Equal("_com1", PathTools.SanitizeFileName("com1"));
        Assert.Equal("_LPT9.tar.gz", PathTools.SanitizeFileName("LPT9.tar.gz"));
        Assert.Equal("CONSOLE.txt", PathTools.SanitizeFileName("CONSOLE.txt"));
        Assert.Equal("name", PathTools.SanitizeFileName("name. "));
        Assert.Equal("a-b-c", PathTools.SanitizeFileName("a/b:c. "));
        Assert.Equal("untitled", PathTools.SanitizeFileName(""));
        Assert.Equal("untitled", PathTools.SanitizeFileName(" . "));
    }

    [Fact]
    public void Numbered_CountsFromTwoLikeExplorer()
    {
        Assert.Equal("photo 2.jpg", PathTools.Numbered("photo.jpg", 2));
        Assert.Equal("README 3", PathTools.Numbered("README", 3));
        Assert.Equal("archive.tar 2.gz", PathTools.Numbered("archive.tar.gz", 2));
    }

    [Fact]
    public void Inside_UnderstandsPathsThatDoNotExistYet()
    {
        Assert.True(PathTools.IsInside(Path.Combine(Inbox, "new", "deeper"), Inbox));
        Assert.True(PathTools.IsInside(Inbox.ToUpperInvariant() + @"\x", Inbox.ToLowerInvariant()));
        Assert.False(PathTools.IsInside(Path.Combine(Root, "Pack"), Path.Combine(Root, "Pack.zip")));
        Assert.False(PathTools.IsInside(Inbox, Inbox), "a folder is not inside itself");
        Assert.False(PathTools.IsInside(Inbox + @"\", Inbox));
    }

    [Fact]
    public void SamePath_IgnoresCaseAndTrailingSeparators()
    {
        Assert.True(PathTools.SamePath(Inbox, Inbox.ToUpperInvariant() + @"\"));
        Assert.True(PathTools.SamePath(Inbox, Path.Combine(Inbox, "x", "..")));
        Assert.False(PathTools.SamePath(Inbox, Root));
    }

    [Fact]
    public void Inside_SeesThroughDirectoryJunctions()
    {
        var target = Path.Combine(Root, "Real");
        Directory.CreateDirectory(target);
        var junction = Path.Combine(Root, "Link");
        if (!TryCreateJunction(junction, target))
        {
            // mklink is unavailable here, so there is nothing to check.
            return;
        }

        Assert.True(PathTools.IsInside(Path.Combine(junction, "file.txt"), target));
        Assert.True(PathTools.SamePath(junction, target));
        Assert.Equal(PathTools.Canonical(target), PathTools.Canonical(junction));
    }

    private static bool TryCreateJunction(string link, string target)
    {
        var start = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(start);
        process?.WaitForExit();
        return process?.ExitCode == 0 && Directory.Exists(link);
    }

    [Theory]
    [InlineData(@"C:\a\b", @"\\?\C:\a\b")]
    [InlineData(@"C:\a\..\b\", @"\\?\C:\b\")]
    [InlineData(@"\\server\share\x", @"\\?\UNC\server\share\x")]
    [InlineData(@"\\?\C:\a", @"\\?\C:\a")]
    [InlineData(@"\\?\UNC\server\share\x", @"\\?\UNC\server\share\x")]
    public void ExtendedLength_AddsThePrefixRawWindowsCallsNeedForLongPaths(string path, string expected) =>
        Assert.Equal(expected, PathTools.ExtendedLength(path));

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            var link = Path.Combine(Root, "Link");
            if (Directory.Exists(link) && new DirectoryInfo(link).LinkTarget is not null)
            {
                Directory.Delete(link);
            }
        }

        base.Dispose(disposing);
    }
}
