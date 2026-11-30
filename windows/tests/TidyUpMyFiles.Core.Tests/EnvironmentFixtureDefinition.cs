namespace TidyUpMyFiles.Core.Tests;

/// <summary>Tests that change process-wide environment variables run one at a time.</summary>
[CollectionDefinition("Environment", DisableParallelization = true)]
public sealed class EnvironmentFixtureDefinition;

internal static class DemoHome
{
    public static void Run(string home, Action body)
    {
        var previous = Environment.GetEnvironmentVariable("TIDYUP_DEMO_HOME");
        Environment.SetEnvironmentVariable("TIDYUP_DEMO_HOME", home);
        try
        {
            body();
        }
        finally
        {
            Environment.SetEnvironmentVariable("TIDYUP_DEMO_HOME", previous);
        }
    }
}
