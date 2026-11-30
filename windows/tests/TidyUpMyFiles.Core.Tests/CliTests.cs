using TidyUpMyFiles.Cli;

namespace TidyUpMyFiles.Core.Tests;

[Collection("Environment")]
public sealed class CliTests : IDisposable
{
    private readonly string home = Path.Combine(Path.GetTempPath(), $"TidyUpCliTests-{Guid.NewGuid()}");
    private readonly string rulesFile;
    private readonly string inbox;

    public CliTests()
    {
        inbox = Path.Combine(home, "Inbox");
        Directory.CreateDirectory(inbox);
        rulesFile = Path.Combine(home, "rules.yaml");
    }

    public void Dispose() => Directory.Delete(home, recursive: true);

    private (int Code, string Output, string Error) Run(params string[] args)
    {
        var previous = Environment.GetEnvironmentVariable("TIDYUP_DEMO_HOME");
        Environment.SetEnvironmentVariable("TIDYUP_DEMO_HOME", home);
        try
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            var code = Commands.Run(args, output, error);
            return (code, output.ToString(), error.ToString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("TIDYUP_DEMO_HOME", previous);
        }
    }

    private void WriteRules(string mode)
    {
        File.WriteAllText(rulesFile, $$"""
            version: 1
            folders:
              - path: '{{inbox}}'
                rules:
                  - name: Sort text
                    mode: {{mode}}
                    when: { extension: txt }
                    do:
                      - move: '{{Path.Combine(home, "Sorted")}}'
            """);
    }

    [Fact]
    public void Validate_FlagsMacOnlyParts()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "fixtures", "rules", "mac-paths-and-shortcut.yaml");
        var (code, output, _) = Run("validate", "--rules", fixture);

        Assert.Equal(0, code);
        Assert.Contains("OK: 1 folder(s), 1 rule(s)", output);
        Assert.Contains("/Users/x/Desktop", output);
        Assert.Contains("Resize Images", output);
    }

    [Fact]
    public void Validate_FlagsMacShellScripts()
    {
        File.WriteAllText(rulesFile, """
            version: 1
            folders:
              - path: C:\Inbox
                rules:
                  - name: Script
                    when: { kind: other }
                    do:
                      - shell: '#!/bin/sh'
            """);
        var (_, output, _) = Run("validate", "--rules", rulesFile);

        Assert.Contains("#!/bin/", output);
    }

    [Fact]
    public void Validate_WindowsRules_ListsNothingExtra()
    {
        WriteRules("live");
        var (code, output, _) = Run("validate", "--rules", rulesFile);

        Assert.Equal(0, code);
        Assert.DoesNotContain("Mac", output);
    }

    [Fact]
    public void Sim_ChangesNothing()
    {
        WriteRules("live");
        var file = Path.Combine(inbox, "a.txt");
        File.WriteAllText(file, "x");

        var (code, output, _) = Run("sim", "--rules", rulesFile);

        Assert.Equal(0, code);
        Assert.Contains("a.txt: [Sort text]", output);
        Assert.True(File.Exists(file));
        Assert.False(Directory.Exists(Path.Combine(home, "Sorted")));
    }

    [Fact]
    public void Run_PreviewRule_OnlyReports_UnlessIncludePreview()
    {
        WriteRules("preview");
        File.WriteAllText(Path.Combine(inbox, "a.txt"), "x");

        var (_, output, _) = Run("run", "--rules", rulesFile);
        Assert.Contains("preview only: a.txt", output);
        Assert.True(File.Exists(Path.Combine(inbox, "a.txt")));

        Run("run", "--rules", rulesFile, "--include-preview");
        Assert.True(File.Exists(Path.Combine(home, "Sorted", "a.txt")));
    }

    [Fact]
    public void Run_Then_Undo_RestoresFile()
    {
        WriteRules("live");
        var file = Path.Combine(inbox, "a.txt");
        File.WriteAllText(file, "x");

        var (runCode, runOutput, _) = Run("run", "--rules", rulesFile);
        Assert.Equal(0, runCode);
        Assert.False(File.Exists(file));
        Assert.True(File.Exists(Path.Combine(home, "Sorted", "a.txt")));
        Assert.Contains("undo this run with: tidyup undo --batch", runOutput);

        var (logCode, logOutput, _) = Run("log", "--search", "a.txt");
        Assert.Equal(0, logCode);
        Assert.Contains("move", logOutput);

        var (undoCode, undoOutput, _) = Run("undo");
        Assert.Equal(0, undoCode);
        Assert.Contains("Undid: move", undoOutput);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Undo_NothingToUndo_ExitCode1()
    {
        var (code, _, error) = Run("undo");

        Assert.Equal(1, code);
        Assert.Contains("Nothing to undo", error);
    }

    [Fact]
    public void Templates_ListsThenAdds()
    {
        var (_, listing, _) = Run("templates", "--rules", rulesFile);
        Assert.Contains("[ ]", listing);

        var (code, added, _) = Run("templates", "add", "--rules", rulesFile);
        Assert.Equal(0, code);
        Assert.Contains("in preview mode", added);
        Assert.True(File.Exists(rulesFile));

        var (_, after, _) = Run("templates", "--rules", rulesFile);
        Assert.DoesNotContain("[ ]", after);
    }

    [Fact]
    public void UnknownCommand_ExitCode64()
    {
        var (code, output, _) = Run("frobnicate");

        Assert.Equal(64, code);
        Assert.Contains("USAGE", output);
    }

    [Fact]
    public void Mcp_AnswersJsonRpcLinesOnStandardOutput()
    {
        var previousInput = Console.In;
        Console.SetIn(new StringReader(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""" + Environment.NewLine
            + """{"jsonrpc":"2.0","method":"notifications/initialized"}""" + Environment.NewLine
            + """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"list_rules","arguments":{}}}""" + Environment.NewLine));
        try
        {
            var (code, output, error) = Run("mcp");

            Assert.Equal(0, code);
            Assert.Equal("", error);
            var lines = output.Split((char)10, StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(2, lines.Length);
            Assert.Contains("\"name\":\"tidyup\"", lines[0]);
            Assert.Contains("No watched folders yet", lines[1]);
        }
        finally
        {
            Console.SetIn(previousInput);
        }
    }

    [Fact]
    public void Help_PrintsUsage_ExitCode64()
    {
        var (code, output, _) = Run("sim", "--help");

        Assert.Equal(64, code);
        Assert.Contains("USAGE", output);
    }

    [Theory]
    [InlineData("~\\Inbox")]
    [InlineData("~/Inbox")]
    public void Sim_FolderArgument_ExpandsTildeInRulesFile(string folderInRules)
    {
        File.WriteAllText(rulesFile, $$"""
            version: 1
            folders:
              - path: '{{folderInRules}}'
                rules:
                  - name: Sort text
                    mode: live
                    when: { extension: txt }
                    do:
                      - move: '{{Path.Combine(home, "Sorted")}}'
            """);
        File.WriteAllText(Path.Combine(inbox, "a.txt"), "x");

        var (code, output, error) = Run("sim", "--rules", rulesFile, "~/Inbox");

        Assert.True(code == 0, error);
        Assert.Contains("a.txt: [Sort text]", output);
    }
}
