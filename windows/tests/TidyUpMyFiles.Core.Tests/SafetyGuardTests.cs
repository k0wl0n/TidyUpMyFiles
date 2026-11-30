using TidyUpMyFiles.Core.Engine;

namespace TidyUpMyFiles.Core.Tests;

[Collection("Environment")]
public sealed class SafetyGuardTests : SandboxTest
{
    private static string Env(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);

    private static string WindowsFolder => Environment.GetEnvironmentVariable("WINDIR") ?? @"C:\Windows";

    private static SafetyRefusal Refused(SafetyGuard guard, string path) =>
        Assert.Throws<SafetyRefusal>(() => guard.Check(path));

    // The sandbox lives in the temp folder, which is inside the real AppData, so tests of the other
    // rules use a guard that only protects a fake AppData inside the sandbox.
    private SafetyGuard SandboxGuard() => new(Root, [Path.Combine(Root, "AppData")]);

    [Fact]
    public void Guard_RefusesWindowsSystemPlaces()
    {
        var profile = Env(Environment.SpecialFolder.UserProfile);
        var guard = new SafetyGuard(profile);

        Assert.Equal(SafetyRefusalKind.SystemFolder, Refused(guard, Path.Combine(WindowsFolder, "x")).Kind);
        Assert.Equal(SafetyRefusalKind.SystemFolder,
            Refused(guard, Path.Combine(Env(Environment.SpecialFolder.ProgramFiles), "x")).Kind);
        Assert.Equal(SafetyRefusalKind.SystemFolder,
            Refused(guard, Path.Combine(Env(Environment.SpecialFolder.CommonApplicationData), "x")).Kind);
        Assert.Equal(SafetyRefusalKind.SystemFolder, Refused(guard, WindowsFolder).Kind);
        Assert.Equal(SafetyRefusalKind.AppData, Refused(guard, Path.Combine(profile, "AppData", "Roaming", "x")).Kind);
        Assert.Equal(SafetyRefusalKind.SystemFolder, Refused(guard, @"C:\").Kind);
        Assert.Equal(SafetyRefusalKind.SystemFolder, Refused(guard, @"C:\$Recycle.Bin\S-1\x").Kind);
        Assert.Equal(SafetyRefusalKind.SystemFolder, Refused(guard, @"C:\System Volume Information").Kind);
        Assert.Equal(SafetyRefusalKind.GitFolder, Refused(SandboxGuard(), Path.Combine(Root, "repo", ".git", "config")).Kind);
    }

    [Fact]
    public void Guard_RefusesProgramFilesX86WhenPresent()
    {
        var x86 = Env(Environment.SpecialFolder.ProgramFilesX86);
        if (x86.Length == 0)
        {
            return;
        }

        Refused(new SafetyGuard(Root), Path.Combine(x86, "x"));
    }

    [Fact]
    public void Guard_RefusesDemoHomeAppData()
    {
        var refusal = Refused(new SafetyGuard(Root), Path.Combine(Root, "AppData", "Local", "x.txt"));
        Assert.Equal(SafetyRefusalKind.AppData, refusal.Kind);
    }

    [Fact]
    public void Guard_RefusesAFolderThatHoldsAnExeAndDlls()
    {
        var app = Path.Combine(Root, "Tool");
        MakeFile("app.exe", app);
        var guard = SandboxGuard();
        guard.Check(app);

        MakeFile("core.dll", app);
        Assert.Equal(SafetyRefusalKind.InstalledApp, Refused(guard, app).Kind);
    }

    [Fact]
    public void Guard_AllowsOrdinaryPlaces()
    {
        var guard = SandboxGuard();
        guard.Check(MakeFile("report.pdf"));
        guard.Check(MakeFile("a.pdf", Path.Combine(Root, "AppDataBooks")));
        guard.Check(MakeFile("tool.exe", Path.Combine(Root, "OnlyExe")));
        Assert.True(guard.IsAllowed(Inbox));
        Assert.False(guard.IsAllowed(Path.Combine(Root, "x", ".git")));
    }

    [Fact]
    public void Guard_ComparesCaseInsensitively()
    {
        var guard = new SafetyGuard(Env(Environment.SpecialFolder.UserProfile));
        Assert.Equal(SafetyRefusalKind.SystemFolder,
            Refused(guard, Path.Combine(WindowsFolder.ToLowerInvariant(), "temp")).Kind);
        Assert.Equal(SafetyRefusalKind.SystemFolder,
            Refused(guard, Path.Combine(WindowsFolder.ToUpperInvariant(), "TEMP")).Kind);
        Refused(guard, @"c:\WINDOWS\temp");
        Assert.Equal(SafetyRefusalKind.GitFolder, Refused(SandboxGuard(), Path.Combine(Root, "r", ".GIT", "x")).Kind);
    }

    [Fact]
    public void Guard_RefusesMoveIntoItself()
    {
        var guard = SandboxGuard();
        var folder = Path.Combine(Root, "A");
        Directory.CreateDirectory(folder);

        var inside = Assert.Throws<SafetyRefusal>(() => guard.CheckMove(folder, Path.Combine(Root, "a", "b")));
        Assert.Equal(SafetyRefusalKind.IntoItself, inside.Kind);
        Assert.Equal("A folder can't be moved, copied or packed into itself", inside.Message);
        Assert.Throws<SafetyRefusal>(() => guard.CheckMove(folder, folder));

        guard.CheckMove(folder, Path.Combine(Root, "Elsewhere"));
        guard.CheckMove(MakeFile("f.txt"), Inbox);
    }

    [Fact]
    public void Guard_RefusalMessagesKeepTheMacWording()
    {
        var guard = SandboxGuard();
        var git = Path.Combine(Root, "r", ".git");
        Assert.Equal($"{PathTools.Canonical(git)} is inside a .git folder", Refused(guard, git).Message);

        var appData = Path.Combine(Root, "AppData", "x");
        Assert.Equal($"{PathTools.Canonical(appData)} is inside AppData", Refused(guard, appData).Message);

        Assert.Equal(@"C:\ is a system folder", Refused(guard, @"C:\").Message);
    }
}
