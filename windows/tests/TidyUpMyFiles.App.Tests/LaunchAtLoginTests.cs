using Microsoft.Win32;
using TidyUpMyFiles.App.Platform;

namespace TidyUpMyFiles.App.Tests;

public sealed class LaunchAtLoginTests : IDisposable
{
    private const string TestRoot = @"Software\TidyUpMyFilesTests";

    private string RunKeyPath { get; } = $@"{TestRoot}\{Guid.NewGuid()}";

    [Fact]
    public void LaunchAtLogin_WritesAndRemovesValue()
    {
        var launch = new LaunchAtLogin(RunKeyPath);
        Assert.False(launch.IsEnabled);

        launch.Enable(@"C:\Program Files\Tidy Up\TidyUpMyFiles.exe");

        Assert.True(launch.IsEnabled);
        using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath))
        {
            Assert.Equal(@"""C:\Program Files\Tidy Up\TidyUpMyFiles.exe""", key?.GetValue("TidyUpMyFiles"));
        }

        launch.Disable();

        Assert.False(launch.IsEnabled);
        launch.Disable();
    }

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(RunKeyPath, throwOnMissingSubKey: false);
}
