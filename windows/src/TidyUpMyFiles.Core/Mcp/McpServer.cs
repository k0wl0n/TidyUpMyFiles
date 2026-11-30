using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.Core.Mcp;

/// <summary>
/// A Model Context Protocol server over stdio (newline-delimited JSON-RPC 2.0), so AI agents can look at,
/// simulate, run and undo TidyUpMyFiles rules. It uses the same rules file, history and safety guard as the
/// app: nothing is deleted for good, every step is undoable, and only live rules act unless asked otherwise.
/// Port of <c>MCPServer.swift</c>.
/// </summary>
public sealed class McpServer(Func<Organizer> organizerFactory, RulesStore rules)
{
    public static IReadOnlyList<string> SupportedProtocolVersions { get; } = ["2025-06-18", "2025-03-26", "2024-11-05"];

    private const string ServerVersion = "1.0.0";

    private static readonly JsonSerializerOptions OutputOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private sealed class ToolException(string message) : Exception(message);

    private sealed record Tool(
        string Name,
        string Title,
        string Description,
        bool ReadOnly,
        JsonObject? Properties = null,
        string[]? Required = null,
        bool Destructive = false,
        bool Idempotent = false)
    {
        public JsonObject ToJson() => new()
        {
            ["name"] = Name,
            ["title"] = Title,
            ["description"] = Description,
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = Properties?.DeepClone() ?? new JsonObject(),
                ["required"] = new JsonArray([.. (Required ?? []).Select(item => (JsonNode)JsonValue.Create(item)!)]),
            },
            ["annotations"] = new JsonObject
            {
                ["title"] = Title,
                ["readOnlyHint"] = ReadOnly,
                ["destructiveHint"] = Destructive,
                ["idempotentHint"] = Idempotent,
                ["openWorldHint"] = false,
            },
        };
    }

    private static JsonObject Property(string type, string description) => new() { ["type"] = type, ["description"] = description };

    private static JsonObject FolderProperty() =>
        Property("string", "A watched folder, by its full path, such as the Downloads folder in your user folder. Leave out for every watched folder.");

    private static readonly Tool[] Tools =
    [
        new("list_rules", "List rules",
            "Every watched folder with its rules, in the order they are checked, and whether each rule is on and in preview or live mode.",
            ReadOnly: true, Idempotent: true),
        new("list_templates", "List ready-made rules",
            "The ready-made rules (by id) and the folders that already use each one.",
            ReadOnly: true, Idempotent: true),
        new("simulate", "Simulate",
            "What every enabled rule would do to the files already in the folder. Changes nothing.",
            ReadOnly: true, Properties: new JsonObject { ["folder"] = FolderProperty() }, Idempotent: true),
        new("run", "Tidy now",
            "Tidy the folder now with the live rules (moves, renames, Recycle Bin). Preview-mode rules are only listed unless include_preview is true. Every step is logged and can be undone.",
            ReadOnly: false,
            Properties: new JsonObject
            {
                ["folder"] = FolderProperty(),
                ["include_preview"] = Property("boolean", "Also act on rules that are still in preview mode."),
            },
            Destructive: true),
        new("undo", "Undo",
            "Take back the last step, or a whole run when batch is given (the run number shown by run or activity_log).",
            ReadOnly: false,
            Properties: new JsonObject { ["batch"] = Property("integer", "The run number to undo completely.") }),
        new("activity_log", "Activity log",
            "What TidyUpMyFiles did recently, newest last: each file's from → to, or why it was skipped or failed.",
            ReadOnly: true,
            Properties: new JsonObject
            {
                ["search"] = Property("string", "Only steps whose file, folder or rule contains this text."),
                ["limit"] = Property("integer", "How many steps (default 50, at most 500)."),
            },
            Idempotent: true),
        new("add_template", "Add a ready-made rule",
            "Add a ready-made rule (an id from list_templates) to a folder, in preview mode. Without folder it goes to the folder it is made for.",
            ReadOnly: false,
            Properties: new JsonObject
            {
                ["template_id"] = Property("string", "The ready-made rule's id, e.g. pdf or screenshots."),
                ["folder"] = Property("string", "The folder to add it to, by its full path, such as the Desktop folder in your user folder."),
            },
            Required: ["template_id"], Idempotent: true),
        new("set_rule_mode", "Switch a rule between preview and live",
            "Turn a rule live (it then tidies new files by itself) or back to preview (it only lists what it would do).",
            ReadOnly: false,
            Properties: new JsonObject
            {
                ["folder"] = Property("string", "The watched folder the rule belongs to."),
                ["rule"] = Property("string", "The rule's name, as list_rules shows it."),
                ["mode"] = new JsonObject
                {
                    ["type"] = "string",
                    ["enum"] = new JsonArray("preview", "live"),
                },
            },
            Required: ["folder", "rule", "mode"], Idempotent: true),
    ];

    /// <summary>Handles one JSON-RPC message; returns the response line, or null for notifications.</summary>
    public string? Handle(string jsonLine)
    {
        if (string.IsNullOrWhiteSpace(jsonLine))
        {
            return null;
        }

        JsonObject? message;
        try
        {
            message = JsonNode.Parse(jsonLine) as JsonObject;
        }
        catch (JsonException)
        {
            message = null;
        }

        if (message is null)
        {
            return Encode(ErrorResponse(null, -32700, "Parse error"));
        }

        var hasId = message.ContainsKey("id");
        var id = message["id"]?.DeepClone();
        if (message["method"] is not JsonValue methodValue || !methodValue.TryGetValue<string>(out var method))
        {
            return hasId ? Encode(ErrorResponse(id, -32600, "Invalid request")) : null;
        }

        // Notifications (no id) never get an answer.
        if (!hasId)
        {
            return null;
        }

        var parameters = message["params"] as JsonObject ?? [];
        switch (method)
        {
            case "initialize":
                return Encode(Result(id, InitializeResult(parameters)));
            case "ping":
                return Encode(Result(id, []));
            case "tools/list":
                return Encode(Result(id, new JsonObject { ["tools"] = new JsonArray([.. Tools.Select(tool => (JsonNode)tool.ToJson())]) }));
            case "tools/call":
                return Encode(CallToolMessage(id, parameters));
            default:
                return Encode(ErrorResponse(id, -32601, $"Method not found: {method}"));
        }
    }

    private JsonObject CallToolMessage(JsonNode? id, JsonObject parameters)
    {
        if (StringArgument(parameters, "name") is not { } name)
        {
            return ErrorResponse(id, -32602, "tools/call needs a tool name");
        }

        if (!Tools.Any(tool => tool.Name == name))
        {
            return ErrorResponse(id, -32602, $"Unknown tool: {name}");
        }

        return Result(id, CallTool(name, parameters["arguments"] as JsonObject ?? []));
    }

    private static JsonObject InitializeResult(JsonObject parameters)
    {
        var asked = StringArgument(parameters, "protocolVersion") ?? "";
        var version = SupportedProtocolVersions.Contains(asked) ? asked : SupportedProtocolVersions[0];
        return new JsonObject
        {
            ["protocolVersion"] = version,
            ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
            ["serverInfo"] = new JsonObject { ["name"] = "tidyup", ["title"] = "TidyUpMyFiles", ["version"] = ServerVersion },
            ["instructions"] = "TidyUpMyFiles tidies folders on this PC with rules. Use simulate before run: simulate changes nothing. "
                + "run only acts on rules in live mode unless include_preview is true. Nothing is ever deleted for good "
                + "(removed files go to the Recycle Bin) and every run can be taken back with undo. New rules start in preview mode.",
        };
    }

    private static JsonObject Result(JsonNode? id, JsonObject value) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = value };

    private static JsonObject ErrorResponse(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
    };

    private static string Encode(JsonObject message) => message.ToJsonString(OutputOptions);

    private static string? StringArgument(JsonObject arguments, string name) =>
        arguments[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static long? IntegerArgument(JsonObject arguments, string name) =>
        arguments[name] is JsonValue value && value.TryGetValue<long>(out var number) ? number : null;

    private static bool BooleanArgument(JsonObject arguments, string name) =>
        arguments[name] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;

    // MARK: Tools

    private JsonObject CallTool(string name, JsonObject arguments)
    {
        try
        {
            var text = name switch
            {
                "list_rules" => ListRules(),
                "list_templates" => ListTemplates(),
                "simulate" => Simulate(StringArgument(arguments, "folder")),
                "run" => Run(StringArgument(arguments, "folder"), BooleanArgument(arguments, "include_preview")),
                "undo" => Undo(IntegerArgument(arguments, "batch")),
                "activity_log" => ActivityLog(StringArgument(arguments, "search") ?? "", (int)(IntegerArgument(arguments, "limit") ?? 50)),
                "add_template" => AddTemplate(StringArgument(arguments, "template_id") ?? "", StringArgument(arguments, "folder")),
                _ => SetRuleMode(
                    StringArgument(arguments, "folder") ?? "", StringArgument(arguments, "rule") ?? "", StringArgument(arguments, "mode") ?? ""),
            };
            return ToolResult(text, isError: false);
        }
#pragma warning disable CA1031 // Whatever goes wrong is told to the agent in plain words, never thrown at the protocol.
        catch (Exception problem)
#pragma warning restore CA1031
        {
            return ToolResult(Plain(problem), isError: true);
        }
    }

    private static JsonObject ToolResult(string text, bool isError) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        ["isError"] = isError,
    };

    private static string Plain(Exception problem) =>
        problem is ToolException ? problem.Message : ActionExecutor.PlainWords(problem);

    private Organizer OrganizerFor(RulesConfig config)
    {
        var organizer = organizerFactory();
        organizer.Config = config;
        return organizer;
    }

    private static List<WatchedFolder> FoldersMatching(RulesConfig config, string? filter)
    {
        if (string.IsNullOrEmpty(filter))
        {
            return [.. config.Folders.Where(folder => folder.Enabled)];
        }

        var found = config.Folders.Where(folder => SamePath(folder, filter)).ToList();
        return found.Count > 0
            ? found
            : throw new ToolException($"{filter} is not a watched folder. Watched: {string.Join(", ", config.Folders.Select(folder => folder.DisplayPath))}");
    }

    private static bool SamePath(WatchedFolder folder, string text) => PathTools.SamePath(folder.FullPath, PathTools.ExpandTilde(text));

    private string ListRules()
    {
        var config = rules.Load();
        if (config.Folders.Count == 0)
        {
            return "No watched folders yet. Add a ready-made rule with add_template.";
        }

        return string.Join("\n", config.Folders.Select(folder =>
        {
            var lines = new List<string> { $"{folder.DisplayPath}{(folder.Enabled ? "" : " (not watched)")}" };
            lines.AddRange(folder.Rules.Select((rule, index) =>
                $"  {index + 1}. {rule.Name} — {(rule.Enabled ? "on" : "off")}, {(rule.Mode == RuleMode.Live ? "live" : "preview")}"));
            if (folder.Rules.Count == 0)
            {
                lines.Add("  (no rules)");
            }

            return string.Join("\n", lines);
        }));
    }

    private string ListTemplates()
    {
        var config = rules.Load();
        return string.Join("\n", Templates.All.Select(template =>
        {
            var used = config.Folders.Where(folder => Templates.IsInstalled(template, config, folder.Path)).Select(folder => folder.DisplayPath).ToList();
            return $"{template.Id}: {template.Title} — {template.Detail}" + (used.Count == 0 ? "" : $" [in {string.Join(", ", used)}]");
        }));
    }

    private string Simulate(string? folder)
    {
        var config = rules.Load();
        var organizer = OrganizerFor(config);
        return string.Join("\n", FoldersMatching(config, folder).Select(watched =>
        {
            var previews = organizer.Simulate(watched, reportProgress: false);
            var lines = previews.Select(item => $"  {Path.GetFileName(item.File)}: [{item.RuleName}] {item.Summary}").ToList();
            return string.Join("\n", new[] { $"{watched.DisplayPath} — {previews.Count} item(s), nothing changed" }
                .Concat(lines.Count == 0 ? ["  nothing to do"] : lines));
        }));
    }

    private string Run(string? folder, bool includePreview)
    {
        var config = rules.Load();
        var organizer = OrganizerFor(config);
        return string.Join("\n", FoldersMatching(config, folder).Select(watched =>
        {
            var result = organizer.Process(organizer.Candidates(watched), watched, "mcp", includePreview, reportProgress: false);
            var lines = new List<string> { watched.DisplayPath };
            lines.AddRange(result.Records.Select(record => "  " + Describe(record)));
            lines.AddRange(result.Previews.Select(item =>
                $"  preview only (not done): {Path.GetFileName(item.File)}: [{item.RuleName}] {item.Summary}"));
            if (result.Records.Count == 0 && result.Previews.Count == 0)
            {
                lines.Add("  nothing to do");
            }

            if (result.BatchId is { } batch)
            {
                lines.Add($"  run {batch} — undo it with undo(batch: {batch})");
            }

            return string.Join("\n", lines);
        }));
    }

    private string Undo(long? batch)
    {
        var undo = organizerFactory().Undo;
        if (batch is { } run)
        {
            var failures = undo.UndoBatch(run);
            var lines = new List<string> { failures.Count == 0 ? $"Undid run {run}." : $"Undid run {run}; {failures.Count} step(s) could not be undone:" };
            lines.AddRange(failures.Select(failure => $"  {PathTools.ForDisplay(failure.Record.SourcePath)}: {Plain(failure.Error)}"));
            return string.Join("\n", lines);
        }

        var record = undo.UndoLast();
        return $"Undid: {record.Action} {PathTools.ForDisplay(record.SourcePath)}";
    }

    private string ActivityLog(string search, int limit)
    {
        var records = organizerFactory().Store.Query(new ActivityQuery { Search = search, Limit = Math.Min(Math.Max(limit, 1), 500) });
        return records.Count == 0 ? "No activity yet." : string.Join("\n", records.Reverse().Select(Describe));
    }

    private string AddTemplate(string id, string? folder)
    {
        var template = Templates.All.FirstOrDefault(entry => entry.Id == id)
            ?? throw new ToolException($"Unknown ready-made rule \"{id}\". Known: {string.Join(", ", Templates.All.Select(entry => entry.Id))}");
        if (folder is not null && organizerFactory().Guardrail.Refusal(PathTools.ExpandTilde(folder)) is { } refusal)
        {
            throw new ToolException(refusal.Kind == SafetyRefusalKind.OutsideDemoHome
                ? $"{refusal.Message}."
                : $"{folder} is off-limits: system folders, AppData, .git folders and app folders are never touched.");
        }

        var config = rules.Load();
        var place = PathTools.ForDisplay(PathTools.ExpandTilde(folder ?? template.FolderPath));
        var (updated, added) = Templates.Install(template, config, folder is null ? null : RuleEngine.Abbreviate(PathTools.ExpandTilde(folder)));
        if (!added)
        {
            return $"{place} already has \"{template.Title}\".";
        }

        rules.Save(updated);
        return $"Added \"{template.Title}\" to {place} in preview mode. Check it with simulate, then turn it on with set_rule_mode.";
    }

    private string SetRuleMode(string folder, string rule, string mode)
    {
        var newMode = mode switch
        {
            "preview" => RuleMode.Preview,
            "live" => RuleMode.Live,
            _ => throw new ToolException("mode must be preview or live"),
        };
        var config = rules.Load();
        var folderIndex = config.Folders.ToList().FindIndex(watched => SamePath(watched, folder));
        if (folderIndex < 0)
        {
            throw new ToolException($"{folder} is not a watched folder.");
        }

        var watchedFolder = config.Folders[folderIndex];
        var ruleIndex = watchedFolder.Rules.ToList().FindIndex(candidate => string.Equals(candidate.Name, rule, StringComparison.OrdinalIgnoreCase));
        if (ruleIndex < 0)
        {
            throw new ToolException(
                $"{watchedFolder.DisplayPath} has no rule named \"{rule}\". Rules: {string.Join(", ", watchedFolder.Rules.Select(candidate => candidate.Name))}");
        }

        var changedRules = watchedFolder.Rules.ToArray();
        changedRules[ruleIndex] = changedRules[ruleIndex] with { Mode = newMode };
        var changedFolders = config.Folders.ToArray();
        changedFolders[folderIndex] = watchedFolder with { Rules = changedRules };
        rules.Save(config with { Folders = changedFolders });

        var name = changedRules[ruleIndex].Name;
        return newMode == RuleMode.Live
            ? $"\"{name}\" in {watchedFolder.DisplayPath} is now live: it tidies new files by itself. Every step can be undone."
            : $"\"{name}\" in {watchedFolder.DisplayPath} is back in preview: it only lists what it would do.";
    }

    private static string Describe(ActivityRecord record)
    {
        var outcome = record.TargetPath is { } target ? $"→ {PathTools.ForDisplay(target)}" : record.Message;
        return $"[run {record.BatchId}] {record.Status.RawValue()} {record.Action} {PathTools.ForDisplay(record.SourcePath)} {outcome} ({record.RuleName})";
    }
}
