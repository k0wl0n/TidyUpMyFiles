using System.IO;
using TidyUpMyFiles.App.ViewModels;

namespace TidyUpMyFiles.App.Tests;

public sealed class ExplorerLauncherTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), $"TidyUpMyFilesExplorer-{Guid.NewGuid()}");

    public ExplorerLauncherTests() => Directory.CreateDirectory(folder);

    [Fact]
    public void ShowInExplorer_PassesThePathAsItsOwnArgument()
    {
        var file = Path.Combine(folder, "my file & more.txt");
        File.WriteAllText(file, "x");

        var info = ExplorerLauncher.SelectInfo(file);

        Assert.NotNull(info);
        Assert.Equal("explorer.exe", info.FileName);
        Assert.Equal(["/select,", file], info.ArgumentList);
        Assert.Equal("", info.Arguments);
    }

    [Fact]
    public void ShowInExplorer_OpensTheFolderWhenTheFileIsGone()
    {
        var info = ExplorerLauncher.SelectInfo(Path.Combine(folder, "gone.txt"));

        Assert.NotNull(info);
        Assert.Equal([folder], info.ArgumentList);
        Assert.Null(ExplorerLauncher.SelectInfo(Path.Combine(folder, "missing folder", "gone.txt")));
    }

    public void Dispose() => Directory.Delete(folder, recursive: true);
}
