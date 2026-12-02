using System.IO;
using TidyUpMyFiles.App.Platform;

namespace TidyUpMyFiles.App.Tests;

public sealed class QuitSignalTests
{
    [Fact]
    public void Send_ReachesTheCopyRunningFromThatFolder()
    {
        using var quitAsked = new ManualResetEventSlim();
        using var signal = new QuitSignal(quitAsked.Set);

        Assert.False(QuitSignal.Send(Path.Combine(Path.GetTempPath(), $"elsewhere-{Guid.NewGuid()}")));
        Assert.False(quitAsked.IsSet);

        Assert.True(QuitSignal.Send(QuitSignal.ThisProgramFolder.ToLowerInvariant() + Path.DirectorySeparatorChar));
        Assert.True(quitAsked.Wait(TimeSpan.FromSeconds(5)));
    }
}
