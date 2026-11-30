using System.Diagnostics;
using System.Runtime.InteropServices;
using TidyUpMyFiles.Core.AI;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Platform;
using TidyUpMyFiles.Core.Storage;
using TidyUpMyFiles.Core.Watch;

namespace TidyUpMyFiles.Core.Execution;

/// <summary>"This file would be handled by this rule like this", shown before anything happens.</summary>
/// <param name="AllowOverwrite">The rule permits replacing an existing item (needed to predict what a conflict will do).</param>
public sealed record PreviewItem(string FolderPath, string File, string RuleName, EquatableList<PlannedStep> Steps, bool AllowOverwrite = false)
{
    public string Id => File + "|" + RuleName;

    public string Summary => string.Join(", then ", Steps.Select(step => step.Summary));
}

public sealed record ProcessResult
{
    public long? BatchId { get; set; }

    public List<ActivityRecord> Records { get; } = [];

    public List<PreviewItem> Previews { get; } = [];

    public List<string> ProducedPaths { get; } = [];

    internal void Absorb(ExecutionOutcome outcome)
    {
        Records.AddRange(outcome.Records);
        ProducedPaths.AddRange(outcome.ProducedPaths);
    }
}

public enum WorkKind
{
    /// <summary>Looking at what would happen; nothing changes.</summary>
    Simulating,

    /// <summary>Running rules on what is already in a folder.</summary>
    Tidying,

    /// <summary>Handling items the watcher just saw arrive.</summary>
    CheckingNewFiles,

    /// <summary>Running items approved in Preview or AI.</summary>
    Applying,
}

/// <summary>What a long-running scan or run is doing, for the progress banner.</summary>
public sealed record WorkProgress(WorkKind Kind, string Folder, int Done, int Total, string? Item = null, bool Finished = false)
{
    public double Fraction => Total == 0 ? 0 : (double)Done / Total;
}

/// <summary>Ties rules, engine, executor and log together. Shared by the app, the watcher and the command line.</summary>
public sealed class Organizer
{
    private readonly Lock gate = new();
    private RulesConfig config;
    private AppSettings settings;
    private bool cancelRequested;

    public Organizer(RulesConfig config, AppSettings settings, ActivityStore store, ITrashProvider trash, IFileOpener opener,
        SafetyGuard? guardrail = null)
    {
        this.config = config;
        this.settings = settings;
        Store = store;
        Trash = trash;
        Opener = opener;
        Guardrail = guardrail ?? new SafetyGuard();
    }

    /// <summary>Progress of scans and runs, raised on the thread doing the work.</summary>
    public event Action<WorkProgress>? Progress;

    public ActivityStore Store { get; }

    public ITrashProvider Trash { get; }

    public IFileOpener Opener { get; }

    public SafetyGuard Guardrail { get; }

    public RulesConfig Config
    {
        get
        {
            lock (gate)
            {
                return config;
            }
        }

        set
        {
            lock (gate)
            {
                config = value;
            }
        }
    }

    public AppSettings Settings
    {
        get
        {
            lock (gate)
            {
                return settings;
            }
        }

        set
        {
            lock (gate)
            {
                settings = value;
            }
        }
    }

    public UndoService Undo => new(Store, Trash, Guardrail);

    public bool IsCancelled
    {
        get
        {
            lock (gate)
            {
                return cancelRequested;
            }
        }
    }

    /// <summary>Asks the running scan or run to stop after the current item. Steps already done stay logged and undoable.</summary>
    public void Cancel()
    {
        lock (gate)
        {
            cancelRequested = true;
        }
    }

    public void ResetCancel()
    {
        lock (gate)
        {
            cancelRequested = false;
        }
    }

    public WatchedFolder? FolderForRoot(string root)
    {
        var path = PathTools.Canonical(root);
        return Config.Folders.FirstOrDefault(folder => string.Equals(PathTools.Canonical(folder.FullPath), path, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Items currently in a watched folder that rules may look at, sorted by name as Explorer sorts them.</summary>
    public IReadOnlyList<string> Candidates(WatchedFolder folder)
    {
        if (!Directory.Exists(folder.FullPath) || !Guardrail.IsAllowed(folder.FullPath))
        {
            return [];
        }

        List<string> paths = [];
        Collect(folder.FullPath, folder, paths);
        paths.Sort((first, second) => NativeMethods.StrCmpLogicalW(Path.GetFileName(first), Path.GetFileName(second)));
        return paths;
    }

    /// <summary>Hidden and system items are skipped, and links to folders are listed but never entered.</summary>
    private void Collect(string directory, WatchedFolder folder, List<string> paths)
    {
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.Hidden | FileAttributes.System, IgnoreInaccessible = true };
        IEnumerable<FileSystemInfo> entries;
        try
        {
            entries = [.. new DirectoryInfo(directory).EnumerateFileSystemInfos("*", options)];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var entry in entries)
        {
            var path = entry.FullName;
            if (PartialFiles.ShouldIgnore(path) || PartialFiles.HasPartialSibling(path) || folder.IsExcluded(path)
                || !Guardrail.IsAllowed(path))
            {
                continue;
            }

            paths.Add(path);
            if (folder.IncludeSubfolders && entry is DirectoryInfo && entry.LinkTarget is null)
            {
                Collect(path, folder, paths);
            }
        }
    }

    /// <summary>Acts on live rules and collects previews for preview-mode rules. All steps share one batch, so they undo together.</summary>
    public ProcessResult Process(IReadOnlyList<string> paths, WatchedFolder folder, string trigger, bool treatPreviewAsLive = false,
        bool reportProgress = true)
    {
        var engine = NewEngine();
        var rules = folder.Rules;
        var needs = FactNeeds.ForRules(rules);
        var kind = trigger == "watch" ? WorkKind.CheckingNewFiles : WorkKind.Tidying;
        var progress = Reporter(reportProgress);
        progress.Report(new WorkProgress(kind, folder.FullPath, 0, paths.Count), force: true);
        try
        {
            var duplicates = DuplicateIndexFor(needs, folder);
            var result = new ProcessResult();
            for (var index = 0; index < paths.Count; index++)
            {
                if (IsCancelled)
                {
                    break;
                }

                var path = paths[index];
                progress.Report(new WorkProgress(kind, folder.FullPath, index, paths.Count, Path.GetFileName(path)));
                if (!(File.Exists(path) || Directory.Exists(path)) || !Guardrail.IsAllowed(path) || folder.IsExcluded(path)
                    || PartialFiles.ShouldIgnore(path) || Facts(path, needs, duplicates) is not { } facts)
                {
                    continue;
                }

                var matched = engine.MatchingRules(rules, facts);
                if (matched.Count == 0)
                {
                    continue;
                }

                var live = treatPreviewAsLive ? matched : [.. matched.TakeWhile(rule => rule.Mode == RuleMode.Live)];
                var current = facts;
                if (live.Count > 0)
                {
                    result.BatchId ??= BeginBatch(trigger, folder.FullPath);
                    var outcome = Executor(engine).Execute(live, facts, result.BatchId ?? 0);
                    result.Absorb(outcome);
                    current = outcome.HadFailure || outcome.FinalPath is not { } finalPath ? null : ReadFacts(finalPath, needs);
                }

                if (current is null)
                {
                    continue;
                }

                foreach (var rule in matched.Skip(live.Count))
                {
                    result.Previews.Add(new PreviewItem(folder.FullPath, current.Path, rule.Name, [.. engine.Plan(rule, current)],
                        rule.AllowOverwrite));
                }
            }

            return result;
        }
        finally
        {
            progress.Report(new WorkProgress(kind, folder.FullPath, paths.Count, paths.Count, Finished: true), force: true);
        }
    }

    /// <summary>
    /// What every enabled rule (live or preview) would do to the folder's current items. Changes nothing.
    /// The rule editor's live preview passes <paramref name="onlyRule"/> and no progress; Simulate All reports progress.
    /// </summary>
    public IReadOnlyList<PreviewItem> Simulate(WatchedFolder folder, Rule? onlyRule = null, bool reportProgress = true)
    {
        var engine = NewEngine();
        IReadOnlyList<Rule> rules = onlyRule is null ? folder.Rules : [onlyRule with { Enabled = true }];
        var needs = FactNeeds.ForRules(rules);
        var items = Candidates(folder);
        var progress = Reporter(reportProgress);
        progress.Report(new WorkProgress(WorkKind.Simulating, folder.FullPath, 0, items.Count), force: true);
        try
        {
            var duplicates = DuplicateIndexFor(needs, folder);
            List<PreviewItem> previews = [];
            for (var index = 0; index < items.Count; index++)
            {
                if (reportProgress && IsCancelled)
                {
                    break;
                }

                var path = items[index];
                progress.Report(new WorkProgress(WorkKind.Simulating, folder.FullPath, index, items.Count, Path.GetFileName(path)));
                if (Facts(path, needs, duplicates) is not { } facts)
                {
                    continue;
                }

                foreach (var match in engine.Matches(rules, facts))
                {
                    previews.Add(new PreviewItem(folder.FullPath, path, match.Rule.Name, [.. match.Steps], match.Rule.AllowOverwrite));
                }
            }

            return previews;
        }
        finally
        {
            progress.Report(new WorkProgress(WorkKind.Simulating, folder.FullPath, items.Count, items.Count, Finished: true), force: true);
        }
    }

    /// <summary>"Run now": handles everything already in the folder as one batch.</summary>
    public ProcessResult RunNow(WatchedFolder folder, string trigger = "run now") => Process(Candidates(folder), folder, trigger);

    /// <summary>Runs previewed items the person approved, as one batch.</summary>
    public ProcessResult Approve(IReadOnlyList<PreviewItem> items)
    {
        var result = new ProcessResult();
        var engine = NewEngine();
        var progress = Reporter(enabled: true);
        try
        {
            for (var index = 0; index < items.Count; index++)
            {
                if (IsCancelled)
                {
                    break;
                }

                var item = items[index];
                progress.Report(new WorkProgress(WorkKind.Applying, item.FolderPath, index, items.Count, Path.GetFileName(item.File)),
                    force: index == 0);
                // Rules are found by name, as on the Mac: the preview may be older than the rules list.
                if (Config.Folders.FirstOrDefault(folder => folder.FullPath == item.FolderPath) is not { } folder
                    || folder.Rules.FirstOrDefault(rule => rule.Name == item.RuleName) is not { } rule
                    || ReadFacts(item.File, FactNeeds.ForRules([rule])) is not { } facts)
                {
                    continue;
                }

                result.BatchId ??= BeginBatch("approved", folder.FullPath);
                result.Absorb(Executor(engine).Execute([rule], facts, result.BatchId ?? 0));
            }

            return result;
        }
        finally
        {
            progress.Report(new WorkProgress(WorkKind.Applying, "", items.Count, items.Count, Finished: true), force: true);
        }
    }

    /// <summary>Runs AI suggestions the person approved, as one batch.</summary>
    public ProcessResult Approve(IReadOnlyList<AISuggestionItem> items)
    {
        var result = new ProcessResult();
        var engine = NewEngine();
        foreach (var item in items)
        {
            if (ReadFacts(item.File, FactNeeds.ForRules([item.Rule])) is not { } facts)
            {
                continue;
            }

            result.BatchId ??= BeginBatch("ai", item.FolderPath);
            result.Absorb(Executor(engine).Execute([item.Rule], facts, result.BatchId ?? 0));
        }

        return result;
    }

    private static RuleEngine NewEngine() => new(DateTimeOffset.Now, TimeZoneInfo.Local);

    private ActionExecutor Executor(RuleEngine engine) =>
        new(Store, Guardrail, Trash, Opener, Settings.AllowShellScripts, engine);

    private ProgressReporter Reporter(bool enabled) => new(enabled ? Progress : null);

    private long? BeginBatch(string trigger, string folder)
    {
        try
        {
            return Store.BeginBatch(trigger, folder);
        }
        catch (Exception error) when (error is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Duplicate lookup for the folder, built only when a rule asks for duplicates.</summary>
    private DuplicateIndex? DuplicateIndexFor(FactNeeds needs, WatchedFolder folder) =>
        needs.HasFlag(FactNeeds.Duplicates) ? new DuplicateIndex(Candidates(folder)) : null;

    /// <summary>Reads an item's facts; slow ones (contents, duplicates, photo dates, folder sizes) only when a rule needs them.</summary>
    private static FileFacts? Facts(string path, FactNeeds needs, DuplicateIndex? duplicates)
    {
        if (ReadFacts(path, needs) is not { } facts)
        {
            return null;
        }

        return facts with
        {
            TextContent = needs.HasFlag(FactNeeds.Text) ? ContentReader.Text(path) : null,
            DuplicateOf = duplicates?.OriginalFor(path),
        };
    }

    private static FileFacts? ReadFacts(string path, FactNeeds needs)
    {
        try
        {
            return FileFactsReader.Read(path, needs);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Sends progress at most ten times a second, plus the start and the end.</summary>
    private sealed class ProgressReporter(Action<WorkProgress>? handler)
    {
        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(0.1);
        private readonly Stopwatch sinceLastSent = new();

        public void Report(WorkProgress progress, bool force = false)
        {
            if (handler is null || (!force && sinceLastSent.IsRunning && sinceLastSent.Elapsed < Interval))
            {
                return;
            }

            sinceLastSent.Restart();
            handler(progress);
        }
    }

    private static class NativeMethods
    {
        /// <summary>Explorer's name order: "file2" before "file10", ignoring case.</summary>
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        public static extern int StrCmpLogicalW(string first, string second);
    }
}
