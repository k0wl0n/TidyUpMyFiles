using TidyUpMyFiles.Core.Engine;

namespace TidyUpMyFiles.Core.Tests;

/// <summary>Only a demo home strictly inside %TEMP% may skip the real AppData rule.</summary>
[Collection("Environment")]
public sealed class DemoHomeExemptionTests
{
    private static string Profile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static string RealAppData(params string[] parts) => Path.Combine([Profile, "AppData", .. parts]);

    private static string Temp => Path.GetTempPath();

    public static TheoryData<string, string> HomesInsideRealAppData()
    {
        var up = Path.Combine("..", "..");
        return new TheoryData<string, string>
        {
            { RealAppData("Local"), RealAppData("Local", "Google", "x.txt") },
            { Path.Combine(Temp, ".."), RealAppData("Local", "Google", "x.txt") },
            { RealAppData("Roaming", "TidyUpMyFiles"), RealAppData("Roaming", "TidyUpMyFiles", "rules.yaml") },
            { RealAppData("Roaming", "Microsoft"), RealAppData("Roaming", "Microsoft", "Credentials", "x") },
            { "relative-demo-home", RealAppData("Roaming", "x") },
            { Temp, RealAppData("Roaming", "x") },
            { Temp, Path.Combine(Temp, "x.txt") },
            { Path.Combine(Temp, "demo", up), RealAppData("Local", "Google", "x.txt") },
        };
    }

    [Theory]
    [MemberData(nameof(HomesInsideRealAppData))]
    public void DemoHome_NotStrictlyInsideTemp_KeepsRealAppDataRefused(string demoHome, string probe)
    {
        DemoHome.Run(demoHome, () => Assert.False(new SafetyGuard().IsAllowed(probe), probe));
    }

    [Fact]
    public void DemoHome_InsideTemp_StillWorks()
    {
        var demo = Path.Combine(Temp, $"TidyUpDemoOk-{Guid.NewGuid()}");
        DemoHome.Run(demo, () => Assert.True(new SafetyGuard().IsAllowed(Path.Combine(demo, "Downloads", "a.pdf"))));
    }

    public static TheoryData<string, string, string> RedirectedTempCases() => new()
    {
        { RealAppData("Roaming"), RealAppData("Roaming", "TidyUpMyFiles"), RealAppData("Roaming", "TidyUpMyFiles", "rules.yaml") },
        { RealAppData("Roaming"), RealAppData("Roaming", "Microsoft"), RealAppData("Roaming", "Microsoft", "Credentials", "x") },
        { RealAppData(), RealAppData("Roaming", "TidyUpMyFiles"), RealAppData("Roaming", "TidyUpMyFiles", "rules.yaml") },
        { RealAppData(), RealAppData("Roaming", "Microsoft"), RealAppData("Roaming", "Microsoft", "Credentials", "x") },
        { RealAppData(), RealAppData("Local"), RealAppData("Local", "Google", "x.txt") },
    };

    // TMP and TEMP are only read by the guard here; nothing in the real AppData is created or changed.
    [Theory]
    [MemberData(nameof(RedirectedTempCases))]
    public void RedirectedTempVariables_DoNotOpenRealAppData(string redirectedTemp, string demoHome, string probe)
    {
        var savedTmp = Environment.GetEnvironmentVariable("TMP");
        var savedTemp = Environment.GetEnvironmentVariable("TEMP");
        try
        {
            Environment.SetEnvironmentVariable("TMP", redirectedTemp);
            Environment.SetEnvironmentVariable("TEMP", redirectedTemp);
            DemoHome.Run(demoHome, () => Assert.False(new SafetyGuard().IsAllowed(probe), probe));
        }
        finally
        {
            Environment.SetEnvironmentVariable("TMP", savedTmp);
            Environment.SetEnvironmentVariable("TEMP", savedTemp);
        }
    }

    [Fact]
    public void DemoHome_InsideRealLocalTemp_StillWorks()
    {
        var localTemp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp");
        var demo = Path.Combine(localTemp, $"TidyUpDemoOk-{Guid.NewGuid()}");
        DemoHome.Run(demo, () => Assert.True(new SafetyGuard().IsAllowed(Path.Combine(demo, "Downloads", "a.pdf"))));
    }

    [Fact]
    public void IsDemoHome_IsFalseForTheRealProfileWithADevicePrefix()
    {
        DemoHome.Run(@"\\?\" + Profile, () => Assert.False(PathTools.IsDemoHome));
    }

    [Fact]
    public void IsDemoHome_IgnoresTrailingSeparatorAndCase()
    {
        DemoHome.Run(Profile + Path.DirectorySeparatorChar, () => Assert.False(PathTools.IsDemoHome));
        DemoHome.Run(Profile.ToUpperInvariant(), () => Assert.False(PathTools.IsDemoHome));
        DemoHome.Run(Path.Combine(Profile, "x", ".."), () => Assert.False(PathTools.IsDemoHome));
    }
}
