using System.Text.Json;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Mcp;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.Core.Tests;

[Collection("Environment")]
public sealed class McpServerTests : SandboxTest
{
    private readonly string? previousDemoHome = Environment.GetEnvironmentVariable("TIDYUP_DEMO_HOME");
    private readonly string rulesFile;

    public McpServerTests()
    {
        Environment.SetEnvironmentVariable("TIDYUP_DEMO_HOME", Root);
        rulesFile = Path.Combine(Root, "rules.yaml");
    }

    protected override void Dispose(bool disposing)
    {
        Environment.SetEnvironmentVariable("TIDYUP_DEMO_HOME", previousDemoHome);
        base.Dispose(disposing);
    }

    private static readonly string[] ToolNames =
        ["activity_log", "add_template", "list_rules", "list_templates", "run", "set_rule_mode", "simulate", "undo"];

    private McpServer Server() =>
        new(() => new Organizer(new RulesConfig(), new AppSettings(), Store, Trash, new NoOpener(), Guard), new RulesStore(rulesFile));

    private static JsonElement Request(McpServer server, string method, object? parameters = null, int id = 1)
    {
        var line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters ?? new { } });
        var reply = server.Handle(line);
        Assert.NotNull(reply);
        Assert.DoesNotContain('\n', reply);
        return JsonDocument.Parse(reply).RootElement.Clone();
    }

    private static (string Text, bool IsError) CallText(McpServer server, string tool, object? arguments = null)
    {
        var reply = Request(server, "tools/call", new { name = tool, arguments = arguments ?? new { } });
        var result = reply.GetProperty("result");
        return (result.GetProperty("content")[0].GetProperty("text").GetString()!, result.GetProperty("isError").GetBoolean());
    }

    private void SaveRules(string mode) =>
        File.WriteAllText(rulesFile, $$"""
            version: 1
            folders:
              - path: '{{Inbox}}'
                rules:
                  - name: PDFs
                    mode: {{mode}}
                    when: { extension: pdf }
                    do:
                      - move: '{{Path.Combine(Root, "PDF")}}'
            """);

    [Fact]
    public void HandshakeAndToolList()
    {
        var server = Server();
        var hello = Request(server, "initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "test", version = "1" } });
        var result = hello.GetProperty("result");
        Assert.Equal("2025-06-18", result.GetProperty("protocolVersion").GetString());
        Assert.Equal("tidyup", result.GetProperty("serverInfo").GetProperty("name").GetString());
        Assert.Null(server.Handle("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""));

        var tools = Request(server, "tools/list").GetProperty("result").GetProperty("tools").EnumerateArray().ToList();
        Assert.Equal(ToolNames, tools.Select(tool => tool.GetProperty("name").GetString()!).Order().ToArray());
        var run = tools.Single(tool => tool.GetProperty("name").GetString() == "run");
        Assert.True(run.GetProperty("annotations").GetProperty("destructiveHint").GetBoolean());
        var simulate = tools.Single(tool => tool.GetProperty("name").GetString() == "simulate");
        Assert.True(simulate.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
        var mode = tools.Single(tool => tool.GetProperty("name").GetString() == "set_rule_mode");
        Assert.Equal(
            ["folder", "rule", "mode"],
            mode.GetProperty("inputSchema").GetProperty("required").EnumerateArray().Select(item => item.GetString()!));
    }

    [Fact]
    public void ProtocolVersion_IsNegotiated()
    {
        var unknown = Request(Server(), "initialize", new { protocolVersion = "1999-01-01" });
        Assert.Equal("2025-06-18", unknown.GetProperty("result").GetProperty("protocolVersion").GetString());
        var older = Request(Server(), "initialize", new { protocolVersion = "2024-11-05" });
        Assert.Equal("2024-11-05", older.GetProperty("result").GetProperty("protocolVersion").GetString());
    }

    [Fact]
    public void SimulateChangesNothing_AndPreviewRulesWaitUntilLive()
    {
        var file = MakeFile("bill.pdf");
        SaveRules("preview");
        var server = Server();

        var simulated = CallText(server, "simulate", new { folder = Inbox });
        Assert.Contains("bill.pdf", simulated.Text);
        Assert.True(Exists(file));

        var previewRun = CallText(server, "run");
        Assert.Contains("preview only", previewRun.Text);
        Assert.True(Exists(file), "preview rules do not act");

        var switched = CallText(server, "set_rule_mode", new { folder = Inbox, rule = "pdfs", mode = "live" });
        Assert.False(switched.IsError);
        Assert.Equal(RuleMode.Live, new RulesStore(rulesFile).Load().Folders[0].Rules[0].Mode);

        var liveRun = CallText(server, "run", new { folder = Inbox });
        Assert.False(Exists(file), "a live rule really moves the file");
        Assert.True(Exists(Path.Combine(Root, "PDF", "bill.pdf")));
        Assert.Contains("run 1", liveRun.Text);
        Assert.Contains("bill.pdf", CallText(server, "activity_log").Text);

        var undone = CallText(server, "undo", new { batch = 1 });
        Assert.Equal("Undid run 1.", undone.Text);
        Assert.True(Exists(file), "undo puts it back");
    }

    [Fact]
    public void Run_IncludePreview_ActsOnPreviewRules()
    {
        var file = MakeFile("bill.pdf");
        SaveRules("preview");

        CallText(Server(), "run", new { include_preview = true });

        Assert.False(Exists(file));
    }

    [Fact]
    public void FolderArgument_AcceptsTildeForms()
    {
        MakeFile("bill.pdf");
        SaveRules("preview");

        var simulated = CallText(Server(), "simulate", new { folder = @"~\Inbox" });

        Assert.False(simulated.IsError);
        Assert.Contains("bill.pdf", simulated.Text);
    }

    [Fact]
    public void AddTemplateAndRefusals()
    {
        var server = Server();
        var added = CallText(server, "add_template", new { template_id = "pdf", folder = Inbox });
        Assert.False(added.IsError);
        var rule = new RulesStore(rulesFile).Load().Folders[0].Rules[0];
        Assert.Equal(RuleMode.Preview, rule.Mode);
        Assert.Contains("already has", CallText(server, "add_template", new { template_id = "pdf", folder = Inbox }).Text);
        Assert.Contains($"[in {PathTools.ForDisplay(Inbox)}]", CallText(server, "list_templates").Text);

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var system = CallText(server, "add_template", new { template_id = "pdf", folder = windows });
        Assert.True(system.IsError);
        Assert.Contains("system folders, AppData, .git folders and app folders are never touched", system.Text);
        Assert.True(CallText(server, "add_template", new { template_id = "nope" }).IsError);
        Assert.True(CallText(server, "simulate", new { folder = Path.Combine(Root, "not-watched") }).IsError);
    }

    [Fact]
    public void AddTemplate_OutsideTheDemoHomeIsRefused()
    {
        var outside = Path.Combine(Path.GetTempPath(), $"TidyUpOutsideDemo-{Guid.NewGuid()}");

        var refused = CallText(Server(), "add_template", new { template_id = "pdf", folder = outside });

        Assert.True(refused.IsError);
        Assert.Contains("Demo mode only works inside", refused.Text);
        Assert.False(File.Exists(rulesFile));
    }

    [Fact]
    public void ListRules_ShowsFoldersWithBackslashes()
    {
        SaveRules("live");
        var rules = new RulesStore(rulesFile).Load();
        new RulesStore(rulesFile).Save(rules with { Folders = [rules.Folders[0] with { Path = "~/Inbox" }] });

        Assert.Contains(PathTools.ForDisplay(@"~\Inbox"), CallText(Server(), "list_rules").Text);
    }

    [Fact]
    public void ListRules_ShowsFoldersAndRuleModes()
    {
        Assert.Contains("No watched folders yet", CallText(Server(), "list_rules").Text);
        SaveRules("live");

        var text = CallText(Server(), "list_rules").Text;

        Assert.Contains("1. PDFs — on, live", text);
    }

    [Fact]
    public void ProtocolErrors()
    {
        var server = Server();
        Assert.Equal(-32601, Request(server, "no/such").GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(-32602, Request(server, "tools/call", new { name = "format_disk" }).GetProperty("error").GetProperty("code").GetInt32());
        Assert.Contains("-32700", server.Handle("not json"));
        Assert.Null(server.Handle("   "));
    }
}
