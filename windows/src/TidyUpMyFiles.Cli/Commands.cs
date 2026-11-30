using System.Globalization;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Mcp;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Platform;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.Cli;

/// <summary>The <c>tidyup</c> command. Same commands, flags and text as the macOS command line, with Windows words.</summary>
public static class Commands
{
    private const int UsageExitCode = 64;
    private const int FailureExitCode = 1;

    private const string Usage = """
        tidyup — tidy folders with the same rules.yaml as the TidyUpMyFiles app

        USAGE
          tidyup sim  [--rules FILE] [FOLDER]           Show what would happen. Changes nothing.
          tidyup run  [--rules FILE] [FOLDER] [--include-preview]
                                                       Act on live rules (and preview rules with the flag).
          tidyup undo [--batch ID]                      Undo the last action, or a whole run.
          tidyup log  [--search TEXT] [--limit N]       Show the activity log.
          tidyup validate [--rules FILE]                Check that a rules file can be read.
          tidyup templates [add] [--rules FILE]         List the ready-made rules, or add the missing ones (preview mode).
          tidyup mcp                                    Serve AI agents over the Model Context Protocol (stdio).

        FOLDER limits the command to one watched folder from the rules file.
        TIDYUP_HOME overrides the storage folder (default %APPDATA%\TidyUpMyFiles).
        """;

    private sealed class UsageException : Exception;

    private sealed class MessageException(string message) : Exception(message);

    private sealed class Arguments
    {
        public string Command { get; }

        public string RulesFile { get; private set; } = AppPaths.RulesFile;

        public string? Folder { get; private set; }

        public bool IncludePreview { get; private set; }

        public long? Batch { get; private set; }

        public string Search { get; private set; } = "";

        public int Limit { get; private set; } = 50;

        public Arguments(string[] raw)
        {
            if (raw.Length == 0)
            {
                throw new UsageException();
            }

            Command = raw[0];
            var rest = new Queue<string>(raw.Skip(1));
            while (rest.Count > 0)
            {
                var item = rest.Dequeue();
                string Value() => rest.Count > 0 ? rest.Dequeue() : throw new MessageException($"{item} needs a value");
                switch (item)
                {
                    case "--rules":
                        RulesFile = PathTools.ExpandTilde(Value());
                        break;
                    case "--include-preview":
                        IncludePreview = true;
                        break;
                    case "--batch":
                        Batch = long.TryParse(Value(), CultureInfo.InvariantCulture, out var batch) ? batch : null;
                        break;
                    case "--search":
                        Search = Value();
                        break;
                    case "--limit":
                        Limit = int.TryParse(Value(), CultureInfo.InvariantCulture, out var limit) ? limit : 50;
                        break;
                    case "-h" or "--help":
                        throw new UsageException();
                    default:
                        Folder = item.StartsWith('-') ? throw new MessageException($"Unknown option {item}") : item;
                        break;
                }
            }
        }
    }

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        try
        {
            Execute(new Arguments(args), output);
            return 0;
        }
        catch (UsageException)
        {
            output.WriteLine(Usage);
            return UsageExitCode;
        }
#pragma warning disable CA1031 // Whatever goes wrong is reported as one line; the exit code tells scripts it failed.
        catch (Exception problem)
#pragma warning restore CA1031
        {
            error.WriteLine($"tidyup: {problem.Message}");
            return FailureExitCode;
        }
    }

    private static void Execute(Arguments arguments, TextWriter output)
    {
        switch (arguments.Command)
        {
            case "mcp":
                ServeMcp(arguments, output);
                break;
            case "templates":
                ListOrAddTemplates(arguments, output);
                break;
            case "validate":
                Validate(arguments, output);
                break;
            case "sim" or "run":
                SimulateOrRun(arguments, output);
                break;
            case "undo":
                Undo(arguments, output);
                break;
            case "log":
                ShowLog(arguments, output);
                break;
            default:
                throw new UsageException();
        }
    }

    /// <summary>Answers one JSON-RPC request per input line until stdin closes. Only replies go to stdout.</summary>
    private static void ServeMcp(Arguments arguments, TextWriter output)
    {
        using var store = OpenStore();
        var server = new McpServer(
            () => new Organizer(new RulesStore(arguments.RulesFile).Load(), new SettingsStore().Load(), store, AppPaths.DefaultTrash(), new SystemOpener()),
            new RulesStore(arguments.RulesFile));
        while (Console.In.ReadLine() is { } line)
        {
            if (server.Handle(line) is { } reply)
            {
                output.Write(reply + '\n');
                output.Flush();
            }
        }
    }

    private static ActivityStore OpenStore() =>
        new(AppPaths.DatabaseFile, new ActivityLogFile(AppPaths.LogsDirectory));

    private static void ListOrAddTemplates(Arguments arguments, TextWriter output)
    {
        var store = new RulesStore(arguments.RulesFile);
        var config = store.Load();
        if (arguments.Folder == "add")
        {
            var (updated, added) = Templates.InstallRecommended(config);
            store.Save(updated);
            output.WriteLine($"Added {added} ready-made rule(s) in preview mode to {RuleEngine.Abbreviate(arguments.RulesFile)}.");
            return;
        }

        foreach (var template in Templates.All)
        {
            var mark = Templates.IsInstalled(template, config) ? "✓" : " ";
            output.WriteLine($"[{mark}] {template.Id,-15} {template.Detail}");
        }
    }

    private static void Validate(Arguments arguments, TextWriter output)
    {
        var config = new RulesStore(arguments.RulesFile).Load();
        output.WriteLine($"OK: {config.Folders.Count} folder(s), {config.Folders.Sum(folder => folder.Rules.Count)} rule(s)");

        var macOnly = MacOnlyParts(config).ToList();
        if (macOnly.Count == 0)
        {
            return;
        }

        output.WriteLine("These parts only work on a Mac and will not run on Windows:");
        foreach (var part in macOnly)
        {
            output.WriteLine($"   {part}");
        }
    }

    private static IEnumerable<string> MacOnlyParts(RulesConfig config)
    {
        foreach (var folder in config.Folders)
        {
            if (folder.Path.StartsWith("/Users/", StringComparison.Ordinal))
            {
                yield return $"folder {folder.Path}";
            }

            foreach (var rule in folder.Rules)
            {
                foreach (var action in rule.Actions)
                {
                    switch (action)
                    {
                        case RuleAction.RunShortcut shortcut:
                            yield return $"[{rule.Name}] shortcut step: {shortcut.ShortcutName}";
                            break;
                        case RuleAction.Shell shell when shell.Script.TrimStart().StartsWith("#!/bin/", StringComparison.Ordinal):
                            yield return $"[{rule.Name}] shell script that starts with #!/bin/";
                            break;
                    }
                }
            }
        }
    }

    private static List<WatchedFolder> SelectFolders(RulesConfig config, string? filter)
    {
        if (filter is null)
        {
            return [.. config.Folders.Where(folder => folder.Enabled)];
        }

        var wanted = PathTools.Canonical(PathTools.ExpandTilde(filter));
        var found = config.Folders.Where(folder => PathTools.SamePath(folder.FullPath, wanted)).ToList();
        return found.Count > 0 ? found : throw new MessageException($"{filter} is not a watched folder in the rules file");
    }

    private static void SimulateOrRun(Arguments arguments, TextWriter output)
    {
        var config = new RulesStore(arguments.RulesFile).Load();
        using var store = OpenStore();
        var organizer = new Organizer(config, new SettingsStore().Load(), store, AppPaths.DefaultTrash(), new SystemOpener());
        foreach (var folder in SelectFolders(config, arguments.Folder))
        {
            output.WriteLine($"== {folder.DisplayPath}");
            if (arguments.Command == "sim")
            {
                PrintSimulation(organizer, folder, output);
            }
            else
            {
                PrintRun(organizer, folder, arguments.IncludePreview, output);
            }
        }
    }

    private static void PrintSimulation(Organizer organizer, WatchedFolder folder, TextWriter output)
    {
        var previews = organizer.Simulate(folder, reportProgress: false);
        if (previews.Count == 0)
        {
            output.WriteLine("   nothing to do");
        }

        foreach (var item in previews)
        {
            output.WriteLine($"   {Path.GetFileName(item.File)}: [{item.RuleName}] {item.Summary}");
        }
    }

    private static void PrintRun(Organizer organizer, WatchedFolder folder, bool includePreview, TextWriter output)
    {
        var result = organizer.Process(organizer.Candidates(folder), folder, "cli", includePreview, reportProgress: false);
        foreach (var record in result.Records)
        {
            PrintRecord(record, output);
        }

        foreach (var item in result.Previews)
        {
            output.WriteLine($"   preview only: {Path.GetFileName(item.File)}: [{item.RuleName}] {item.Summary}");
        }

        if (result.Records.Count == 0 && result.Previews.Count == 0)
        {
            output.WriteLine("   nothing to do");
        }

        if (result.BatchId is { } batch)
        {
            output.WriteLine($"   undo this run with: tidyup undo --batch {batch}");
        }
    }

    private static void Undo(Arguments arguments, TextWriter output)
    {
        using var store = OpenStore();
        var undo = new UndoService(store, AppPaths.DefaultTrash());
        if (arguments.Batch is { } batch)
        {
            var failures = undo.UndoBatch(batch);
            output.WriteLine(failures.Count == 0 ? $"Undid run {batch}." : $"Undid run {batch}; {failures.Count} step(s) failed:");
            foreach (var (record, problem) in failures)
            {
                output.WriteLine($"   {record.SourcePath}: {problem.Message}");
            }

            return;
        }

        var last = undo.UndoLast();
        output.WriteLine($"Undid: {last.Action} {RuleEngine.Abbreviate(last.SourcePath)}");
    }

    private static void ShowLog(Arguments arguments, TextWriter output)
    {
        using var store = OpenStore();
        var records = store.Query(new ActivityQuery { Search = arguments.Search, Limit = arguments.Limit });
        foreach (var record in records.Reverse())
        {
            PrintRecord(record, output);
        }
    }

    private static void PrintRecord(ActivityRecord record, TextWriter output)
    {
        var time = record.Timestamp.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var result = record.TargetPath is { } target ? RuleEngine.Abbreviate(target) : record.Message;
        output.WriteLine($"[{record.BatchId}] {time} {record.Status.RawValue(),-7} "
            + $"{record.Action} {RuleEngine.Abbreviate(record.SourcePath)} → {result}  ({record.RuleName})");
    }
}
