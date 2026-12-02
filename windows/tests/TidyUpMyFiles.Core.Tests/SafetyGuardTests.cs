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
    public void DemoHome_UnderTemp_AllowsItsOwnFolders_ButNotItsAppData_OrRealAppData()
    {
        var demo = Path.Combine(Path.GetTempPath(), $"TidyUpGuardDemo-{Guid.NewGuid()}");
        DemoHome.Run(demo, () =>
        {
            var guard = new SafetyGuard();

            Assert.True(guard.IsAllowed(Path.Combine(demo, "Downloads", "a.pdf")));
            Assert.Equal(SafetyRefusalKind.AppData, Refused(guard, Path.Combine(demo, "AppData", "Roaming", "x")).Kind);
            Assert.Equal(SafetyRefusalKind.AppData,
                Refused(guard, Path.Combine(Env(Environment.SpecialFolder.UserProfile), "AppData", "Roaming", "x")).Kind);
            Assert.Equal(SafetyRefusalKind.SystemFolder, Refused(guard, Path.Combine(WindowsFolder, "x")).Kind);
            Assert.Equal(SafetyRefusalKind.GitFolder, Refused(guard, Path.Combine(demo, "repo", ".git", "config")).Kind);
        });
    }

    [Fact]
    public void NormalMode_TempPathIsStillRefused()
    {
        var path = Path.Combine(Path.GetTempPath(), $"TidyUpGuard-{Guid.NewGuid()}", "a.pdf");

        Assert.Equal(SafetyRefusalKind.AppData, Refused(new SafetyGuard(), path).Kind);
    }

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
        var app = Path.Combine(Root, "Apps", "Tool");
        MakeFile("tool.exe", app);
        MakeFile("readme.txt", app);
        var guard = SandboxGuard();
        guard.Check(app);

        MakeFile("core.dll", app);
        Assert.Equal(SafetyRefusalKind.InstalledApp, Refused(guard, app).Kind);
        Assert.Equal(SafetyRefusalKind.InstalledApp, Refused(guard, Path.Combine(app, "core.dll")).Kind);
        Assert.Equal(SafetyRefusalKind.InstalledApp, Refused(guard, Path.Combine(app, "readme.txt")).Kind);
        Assert.Equal(SafetyRefusalKind.InstalledApp, Refused(guard, Path.Combine(app, "data", "new.txt")).Kind);
    }

    [Fact]
    public void Guard_DoesNotTreatLooseDownloadsAsAnApp()
    {
        var downloads = Path.Combine(Root, "Downloads");
        MakeFile("setup.exe", downloads);
        MakeFile("x.dll", downloads);
        var guard = SandboxGuard();

        guard.Check(MakeFile("photo.jpg", downloads));
        guard.Check(downloads);
        guard.Check(Path.Combine(downloads, "Sub", "new.txt"));
    }

    [Fact]
    public void Guard_RefusesDevicePathsAndAdminShares()
    {
        var guard = SandboxGuard();
        var windows = WindowsFolder;
        var drive = Path.GetPathRoot(windows)!;
        var sandboxAppData = Path.Combine(Root, "AppData", "x");

        Assert.Equal(SafetyRefusalKind.SystemFolder, Refused(guard, @"\\?\" + windows + @"\x").Kind);
        Assert.Equal(SafetyRefusalKind.SystemFolder, Refused(guard, @"\\.\" + windows + @"\x").Kind);
        Assert.Equal(SafetyRefusalKind.SystemFolder, Refused(guard, "//?/" + windows.Replace('\\', '/') + "/x").Kind);
        Assert.Equal(SafetyRefusalKind.AppData, Refused(guard, @"\\?\" + sandboxAppData).Kind);
        Assert.Equal(SafetyRefusalKind.DevicePath,
            Refused(guard, @"\\?\GLOBALROOT\Device\HarddiskVolume3\Windows\x").Kind);
        Assert.Equal(SafetyRefusalKind.DevicePath, Refused(guard, @"\\.\PhysicalDrive0").Kind);
        Assert.Equal(SafetyRefusalKind.SystemFolder, Refused(guard, @"\\localhost\C$\Windows\x").Kind);
        Assert.Equal(SafetyRefusalKind.SystemFolder, Refused(guard, @"\\someserver\d$").Kind);
        Assert.Equal(SafetyRefusalKind.SystemFolder, Refused(guard, @"\\?\UNC\localhost\C$\Windows\x").Kind);

        var shortProgramFiles = Path.Combine(drive, "PROGRA~1");
        if (Directory.Exists(shortProgramFiles))
        {
            Assert.Equal(SafetyRefusalKind.SystemFolder, Refused(guard, @"\\?\" + shortProgramFiles + @"\x").Kind);
            Refused(guard, shortProgramFiles + @"\x");
        }
    }

    [Fact]
    public void Guard_RefusesWhenItCannotLookInsideAFolder()
    {
        var locked = Path.Combine(Root, "Apps", "Locked");
        Directory.CreateDirectory(locked);
        if (!Icacls(locked, "/deny", "*S-1-1-0:(RD)"))
        {
            // icacls is unavailable here, so there is nothing to check.
            return;
        }

        try
        {
            var refusal = Refused(SandboxGuard(), Path.Combine(locked, "f.txt"));
            Assert.Equal(SafetyRefusalKind.CouldNotCheck, refusal.Kind);
            Assert.StartsWith("Couldn't check ", refusal.Message, StringComparison.Ordinal);
        }
        finally
        {
            Icacls(locked, "/remove:d", "*S-1-1-0");
        }
    }

    private static bool Icacls(string folder, params string[] arguments)
    {
        var start = new System.Diagnostics.ProcessStartInfo("icacls.exe")
        {
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(folder);
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = System.Diagnostics.Process.Start(start);
        process?.StandardOutput.ReadToEnd();
        process?.WaitForExit();
        return process?.ExitCode == 0;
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

    [Fact]
    public void RecycleBinItemCheck_LetsOnlyTheBinFolderThrough()
    {
        var guard = SandboxGuard();
        var binItem = @"C:\$Recycle.Bin\S-1-5-21-1\$RAB12CD.txt";
        Assert.Throws<SafetyRefusal>(() => guard.Check(binItem));
        guard.CheckRecycleBinItem(binItem);

        void Refuses(string path, SafetyRefusalKind kind) =>
            Assert.Equal(kind, Assert.Throws<SafetyRefusal>(() => guard.CheckRecycleBinItem(path)).Kind);

        Refuses(Path.Combine(Root, "AppData", "x.txt"), SafetyRefusalKind.AppData);
        Refuses(Path.Combine(Root, "repo", ".git", "config"), SafetyRefusalKind.GitFolder);
        Refuses(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "win.ini"), SafetyRefusalKind.SystemFolder);
        Refuses(@"C:\System Volume Information\x", SafetyRefusalKind.SystemFolder);
        Refuses(@"\\?\GLOBALROOT\Device\HarddiskVolume3\Windows\x", SafetyRefusalKind.DevicePath);
    }
}
