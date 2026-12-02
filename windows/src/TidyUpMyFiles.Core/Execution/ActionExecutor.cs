using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Platform;

namespace TidyUpMyFiles.Core.Execution;

public sealed record ExecutionOutcome
{
    public IReadOnlyList<ActivityRecord> Records { get; init; } = [];

    /// <summary>Where the item is after all steps (null when it went to the Recycle Bin).</summary>
    public string? FinalPath { get; init; }

    /// <summary>Every path TidyUpMyFiles created, so the watcher can ignore the events they cause.</summary>
    public IReadOnlyList<string> ProducedPaths { get; init; } = [];

    public bool HadFailure => Records.Any(record => record.Status == ActivityStatus.Failed);
}

/// <summary>A step that can't run, in words for the activity log.</summary>
public sealed class ExecutionException(string message) : Exception(message);

/// <summary>The item to copy is itself a link and Windows refused to make the copy of it.</summary>
public sealed class LinkNotCopiedException(string message) : IOException(message);

/// <summary>Something else appeared at the target after the step picked the name. It is never merged into or recycled.</summary>
public sealed class TargetTakenException(string path)
    : IOException($"Something else appeared at {path} while this step ran, so it was left alone");

/// <summary>
/// Set only when a step has made its target itself (a create-new call or the final rename succeeded), so a failed
/// step cleans up its own unfinished result and never someone else's item.
/// </summary>
internal sealed class TargetClaim
{
    public bool Created { get; private set; }

    public void MarkCreated() => Created = true;
}

/// <summary>Runs the planned steps of a matched rule on the real file system and logs each one with undo data.</summary>
public sealed class ActionExecutor
{
    private const int MaxCounter = 10_000;
    private const int MaxScriptMessage = 500;
    private const string ShortcutsSkipped = "Shortcuts are a Mac feature; this step is skipped on Windows";

    private const int SharingViolation = unchecked((int)0x8007_0020);
    private const int LockViolation = unchecked((int)0x8007_0021);
    private const int DiskFull = unchecked((int)0x8007_0070);
    private const int HandleDiskFull = unchecked((int)0x8007_0027);

    private readonly ActivityStore store;
    private readonly SafetyGuard guardrail;
    private readonly ITrashProvider trash;
    private readonly IFileOpener opener;
    private readonly RuleEngine engine;

    /// <param name="engine">Re-plans a step when an earlier one put the item somewhere other than planned.</param>
    public ActionExecutor(ActivityStore store, SafetyGuard guardrail, ITrashProvider trash, IFileOpener opener,
        bool allowShellScripts, RuleEngine? engine = null)
    {
        this.store = store;
        this.guardrail = guardrail;
        this.trash = trash;
        this.opener = opener;
        AllowShellScripts = allowShellScripts;
        this.engine = engine ?? new RuleEngine(DateTimeOffset.Now, TimeZoneInfo.Local);
    }

    public bool AllowShellScripts { get; }

    /// <summary>Recreates a link at a new path. A seam so tests can make Windows refuse.</summary>
    internal Action<FileSystemInfo, string> LinkCopier { get; init; } = Links.CopyLink;

    /// <summary>How much an archive of the given size may unpack to. A seam so tests can use small limits.</summary>
    internal Func<long, ExtractLimits> ExtractLimitsFor { get; init; } = ExtractLimits.For;

    /// <summary>How long a script may run (60 seconds, like the macOS app). A seam so tests can wait less.</summary>
    internal TimeSpan ScriptTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Runs right after a step picks its target name. A seam so tests can take the name first.</summary>
    internal Action<string>? AfterResolve { get; init; }

    private enum StepEnd
    {
        Next,

        /// <summary>A skipped step: the rest of this rule doesn't run.</summary>
        StopRule,

        /// <summary>A failure or a recycled item: nothing after it runs, in this rule or later ones.</summary>
        StopAll,
    }

    private abstract record Resolution
    {
        public sealed record Use(string Target, string? Displaced) : Resolution;

        public sealed record Skip(string Reason) : Resolution;
    }

    /// <summary>Mutable state of one run: where the item is now and what has been logged.</summary>
    private sealed class Run(FileFacts facts, Rule rule, long batchId)
    {
        public FileFacts Current { get; set; } = facts;

        public Rule Rule { get; } = rule;

        public long BatchId { get; } = batchId;

        public List<ActivityRecord> Records { get; } = [];

        public List<string> ProducedPaths { get; } = [];

        public bool Recycled { get; set; }
    }

    /// <summary>Runs the steps in order. A failed or skipped step stops the rest of the rule; nothing throws.</summary>
    public ExecutionOutcome Execute(IReadOnlyList<PlannedStep> steps, FileFacts facts, Rule rule, long batchId)
    {
        var (run, _) = RunSteps(steps, facts, rule, batchId);
        return new ExecutionOutcome
        {
            Records = run.Records,
            FinalPath = run.Recycled ? null : run.Current.Path,
            ProducedPaths = run.ProducedPaths,
        };
    }

    /// <summary>
    /// Runs matched rules one after another on the same item, each planned from where the previous one left it.
    /// A skipped step stops only its own rule; a failure or the Recycle Bin stops everything after it.
    /// </summary>
    public ExecutionOutcome Execute(IReadOnlyList<Rule> rules, FileFacts facts, long batchId)
    {
        var current = facts;
        List<ActivityRecord> records = [];
        List<string> producedPaths = [];
        foreach (var rule in rules)
        {
            var (run, end) = RunSteps(engine.Plan(rule, current), current, rule, batchId);
            records.AddRange(run.Records);
            producedPaths.AddRange(run.ProducedPaths);
            if (run.Recycled)
            {
                return new ExecutionOutcome { Records = records, FinalPath = null, ProducedPaths = producedPaths };
            }

            current = run.Current;
            if (end == StepEnd.StopAll)
            {
                break;
            }
        }

        return new ExecutionOutcome { Records = records, FinalPath = current.Path, ProducedPaths = producedPaths };
    }

    private (Run Run, StepEnd End) RunSteps(IReadOnlyList<PlannedStep> steps, FileFacts facts, Rule rule, long batchId)
    {
        var run = new Run(facts, rule, batchId);
        foreach (var step in steps)
        {
            var end = Perform(Replanned(step, run.Current), run);
            if (end != StepEnd.Next)
            {
                return (run, end);
            }
        }

        return (run, StepEnd.Next);
    }

    /// <summary>The previewed step, unless an earlier step left the item somewhere else (say "report 2.pdf").</summary>
    private PlannedStep Replanned(PlannedStep step, FileFacts current) =>
        string.Equals(step.Source, current.Path, StringComparison.Ordinal) ? step : engine.Step(step.Action, current);

    private StepEnd Perform(PlannedStep step, Run run)
    {
        // Links along the way are resolved once, and that exact path is both checked and acted on. The item
        // itself is not followed, so a link is moved as a link.
        var source = run.Current.Path;
        try
        {
            source = CanonicalItem(run.Current.Path);
            guardrail.Check(source);
            var planned = step.Target is null ? null : CanonicalItem(step.Target);
            if (planned is not null && PathTools.IsInside(planned, source))
            {
                Log(run, step.Action, source, ActivityStatus.Skipped, planned, "A folder can't be moved, copied or packed into itself");
                return StepEnd.StopRule;
            }

            return step.Action switch
            {
                RuleAction.Move or RuleAction.Copy when planned is not null => MoveOrCopy(step.Action, source, planned, run),
                RuleAction.Move or RuleAction.Copy => StepEnd.Next,
                RuleAction.Rename rename => Rename(rename, source, planned, run),
                RuleAction.Trash => Recycle(step.Action, source, run),
                RuleAction.AddTags add => ChangeTags(add, add.Tags, adding: true, source, run),
                RuleAction.RemoveTags remove => ChangeTags(remove, remove.Tags, adding: false, source, run),
                RuleAction.SetColor color => SetColor(color, source, run),
                RuleAction.Open => Open(step.Action, source, run),
                RuleAction.Archive archive => Produce(archive, source, planned, archive.OnConflict, run, "zip",
                    (target, claim) => Archiver.Zip(source, target, trash, claim)),
                RuleAction.Extract extract => Extract(extract, source, planned, run),
                RuleAction.MakeAlias alias => Produce(alias, source, planned, ConflictPolicy.Rename, run, "shortcut", (target, claim) =>
                {
                    ShellLinks.Create(target, source, claim.MarkCreated);
                    return [];
                }),
                RuleAction.Shell shell => RunScript(shell, source, run),
                RuleAction.RunShortcut => Skip(step.Action, source, run, ShortcutsSkipped),
                _ => throw new InvalidOperationException($"Unknown action {step.Action.Verb}"),
            };
        }
#pragma warning disable CA1031 // Whatever goes wrong in one step is logged; it must never escape and stop the app.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Log(run, step.Action, source, ActivityStatus.Failed, message: PlainWords(exception));
            return StepEnd.StopAll;
        }
    }

    private StepEnd MoveOrCopy(RuleAction action, string source, string planned, Run run)
    {
        guardrail.Check(planned);
        var folder = Path.GetDirectoryName(planned)!;
        if (!Directory.Exists(folder))
        {
            var createFolders = action is RuleAction.Move { CreateFolders: true } or RuleAction.Copy { CreateFolders: true };
            if (!createFolders)
            {
                throw new ExecutionException($"Folder {folder} does not exist and create_folders is off");
            }

            Directory.CreateDirectory(folder);
        }

        if (PathTools.SamePath(planned, source))
        {
            Log(run, action, source, ActivityStatus.Skipped, planned, "Already in place");
            return StepEnd.Next;
        }

        switch (Resolve(planned, action.Conflict ?? ConflictPolicy.Rename, run.Rule, source))
        {
            case Resolution.Skip skip:
                Log(run, action, source, ActivityStatus.Skipped, planned, skip.Reason);
                return StepEnd.StopRule;
            case Resolution.Use use when action is RuleAction.Move:
                return Apply(action, source, use, run, UndoKind.MoveBack, _ =>
                {
                    MoveItem(source, use.Target);
                    return [];
                });
            case Resolution.Use use:
                return Apply(action, source, use, run, UndoKind.TrashCopy, claim =>
                {
                    var skippedLinks = new List<string>();
                    CopyItem(source, use.Target, skippedLinks, claim);
                    return skippedLinks.Count == 0
                        ? []
                        : [$"Links not copied (Windows didn't allow making them): {string.Join(", ", skippedLinks)}"];
                });
            default:
                throw new InvalidOperationException("Unknown resolution");
        }
    }

    /// <summary>
    /// Runs the change and logs it with undo data. If it fails, an unfinished copy (or zip, folder, shortcut) goes to
    /// the Recycle Bin and an item that was moved out of the way is put back; whatever can't be put back is named in
    /// the <c>Failed</c> record (with undo data), so nothing is left where nobody knows about it.
    /// </summary>
    /// <param name="change">Makes the change, marks the claim once it has made the target, and returns notes for the log.</param>
    /// <param name="unfinished">What an unfinished result is called in the log.</param>
    private StepEnd Apply(RuleAction action, string source, Resolution.Use use, Run run, UndoKind kind,
        Func<TargetClaim, IReadOnlyList<string>> change, string unfinished = "copy")
    {
        IReadOnlyList<string> notes;
        var claim = new TargetClaim();
        try
        {
            AfterResolve?.Invoke(use.Target);
            notes = change(claim);
        }
#pragma warning disable CA1031 // The failure is logged below; it must never leave a displaced item unrecorded.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            return LogFailedChange(action, source, use, run, kind, failure, unfinished, claim.Created);
        }

        if (kind == UndoKind.MoveBack)
        {
            run.Current = run.Current with { Path = use.Target };
        }

        run.ProducedPaths.Add(use.Target);
        Log(run, action, source, ActivityStatus.Done, use.Target, string.Join(" ", notes), new UndoInfo
        {
            Kind = kind,
            OriginalPath = source,
            CurrentPath = use.Target,
            DisplacedTrashPath = use.Displaced,
        });
        return StepEnd.Next;
    }

    /// <param name="madeTarget">The step made the item at the target itself; anything else there is never touched.</param>
    private StepEnd LogFailedChange(RuleAction action, string source, Resolution.Use use, Run run, UndoKind kind, Exception failure,
        string unfinished, bool madeTarget)
    {
        var notes = new List<string> { PlainWords(failure) };
        string? unfinishedCopy = null;
        if (kind == UndoKind.TrashCopy && madeTarget && Exists(use.Target))
        {
            try
            {
                notes.Add($"The unfinished {unfinished} went to the Recycle Bin ({trash.Trash(use.Target)}).");
            }
#pragma warning disable CA1031 // Reported in the record instead.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                unfinishedCopy = use.Target;
                notes.Add($"The unfinished {unfinished} is still at {use.Target} ({PlainWords(exception)}).");
            }
        }

        string? displacedLeft = null;
        if (use.Displaced is { } displaced)
        {
            try
            {
                if (Exists(use.Target))
                {
                    throw new ExecutionException($"{use.Target} is taken");
                }

                MoveItem(displaced, use.Target);
                notes.Add($"The {Path.GetFileName(use.Target)} that was there is back in place.");
            }
#pragma warning disable CA1031 // Reported in the record instead.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                displacedLeft = displaced;
                notes.Add($"The {Path.GetFileName(use.Target)} that was there is now at {displaced} ({PlainWords(exception)}).");
            }
        }

        var undo = LeftoverUndo(source, use.Target, unfinishedCopy, displacedLeft);
        if (failure is LinkNotCopiedException && undo is null)
        {
            Log(run, action, source, ActivityStatus.Skipped, message: string.Join(" ", notes));
            return StepEnd.StopRule;
        }

        Log(run, action, source, ActivityStatus.Failed, use.Target, string.Join(" ", notes), undo);
        return StepEnd.StopAll;
    }

    /// <summary>
    /// Undo data for what a failed step left behind. It never names the source as something to send away or move:
    /// an unfinished copy is undone like a finished one (to the Recycle Bin, then the displaced item returns);
    /// otherwise only the displaced item is moved back to its own name.
    /// </summary>
    private static UndoInfo? LeftoverUndo(string source, string target, string? unfinishedCopy, string? displacedLeft)
    {
        if (unfinishedCopy is not null)
        {
            return new UndoInfo
            {
                Kind = UndoKind.TrashCopy,
                OriginalPath = source,
                CurrentPath = unfinishedCopy,
                DisplacedTrashPath = displacedLeft,
            };
        }

        return displacedLeft is null
            ? null
            : new UndoInfo { Kind = UndoKind.MoveBack, OriginalPath = target, CurrentPath = displacedLeft };
    }

    private StepEnd Rename(RuleAction.Rename rename, string source, string? planned, Run run)
    {
        Resolution resolution;
        if (TokenRenderer.UsesCounter(rename.Pattern))
        {
            resolution = FirstFreeCounterName(rename, run.Current, source);
        }
        else
        {
            if (planned is null)
            {
                return StepEnd.Next;
            }

            if (string.Equals(Path.GetFileName(planned), Path.GetFileName(source), StringComparison.Ordinal))
            {
                Log(run, rename, source, ActivityStatus.Skipped, planned, "Name already matches");
                return StepEnd.Next;
            }

            // A case-only change ("report.PDF" to "report.pdf") is the same file on NTFS, not a conflict.
            resolution = PathTools.SamePath(planned, source)
                ? new Resolution.Use(planned, null)
                : Resolve(planned, rename.OnConflict, run.Rule, source);
        }

        switch (resolution)
        {
            case Resolution.Skip skip:
                Log(run, rename, source, ActivityStatus.Skipped, message: skip.Reason);
                return StepEnd.StopRule;
            case Resolution.Use use when string.Equals(Path.GetFileName(use.Target), Path.GetFileName(source), StringComparison.Ordinal):
                Log(run, rename, source, ActivityStatus.Skipped, use.Target, "Name already matches");
                return StepEnd.Next;
            case Resolution.Use use:
                guardrail.Check(use.Target);
                return Apply(rename, source, use, run, UndoKind.MoveBack, _ =>
                {
                    if (PathTools.SamePath(use.Target, source))
                    {
                        RenameCaseOnly(source, use.Target);
                    }
                    else
                    {
                        MoveItem(source, use.Target);
                    }

                    return [];
                });
            default:
                throw new InvalidOperationException("Unknown resolution");
        }
    }

    private StepEnd Recycle(RuleAction action, string source, Run run)
    {
        var recycled = trash.Trash(source);
        run.Recycled = true;
        Log(run, action, source, ActivityStatus.Done, recycled, undo: new UndoInfo
        {
            Kind = UndoKind.MoveBack,
            OriginalPath = source,
            CurrentPath = recycled,
        });
        return StepEnd.StopAll;
    }

    private StepEnd ChangeTags(RuleAction action, IReadOnlyList<string> tags, bool adding, string source, Run run)
    {
        var previous = FileTags.Read(source);
        var updated = previous.ToList();
        if (adding)
        {
            foreach (var tag in tags.Where(tag => !updated.Contains(tag, StringComparer.OrdinalIgnoreCase)))
            {
                updated.Add(tag);
            }
        }
        else
        {
            updated.RemoveAll(tag => tags.Contains(tag, StringComparer.OrdinalIgnoreCase));
        }

        if (updated.SequenceEqual(previous, StringComparer.Ordinal))
        {
            Log(run, action, source, ActivityStatus.Skipped, message: "Tags already as wanted");
            return StepEnd.Next;
        }

        Saving("tags", source, () => FileTags.Write(source, updated));
        run.Current = run.Current with { Tags = new(updated) };
        Log(run, action, source, ActivityStatus.Done, message: string.Join(", ", tags), undo: new UndoInfo
        {
            Kind = UndoKind.RestoreTags,
            OriginalPath = source,
            CurrentPath = source,
            PreviousTags = new(previous),
        });
        return StepEnd.Next;
    }

    private StepEnd SetColor(RuleAction.SetColor action, string source, Run run)
    {
        var previous = FileTags.ReadColor(source);
        var name = YamlNames.ToYaml(action.Color);
        if (previous == action.Color)
        {
            Log(run, action, source, ActivityStatus.Skipped, message: $"Color already {name}");
            return StepEnd.Next;
        }

        Saving("color", source, () => FileTags.WriteColor(source, action.Color));
        run.Current = run.Current with { ColorLabel = action.Color };
        Log(run, action, source, ActivityStatus.Done, message: name, undo: new UndoInfo
        {
            Kind = UndoKind.RestoreColor,
            OriginalPath = source,
            CurrentPath = source,
            PreviousColor = (int)previous,
        });
        return StepEnd.Next;
    }

    /// <summary>Tags and colours need NTFS and a writable item; a refusal is put in plain words.</summary>
    private static void Saving(string what, string source, Action save)
    {
        try
        {
            save();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ExecutionException(
                $"Couldn't save the {what} on {Path.GetFileName(source)}: {PlainWords(exception)} (the drive must be NTFS and the item not read-only)");
        }
    }

    private StepEnd Open(RuleAction action, string source, Run run)
    {
        opener.Open(source);
        Log(run, action, source, ActivityStatus.Done);
        return StepEnd.Next;
    }

    private StepEnd Skip(RuleAction action, string source, Run run, string reason)
    {
        Log(run, action, source, ActivityStatus.Skipped, message: reason);
        return StepEnd.Next;
    }

    private StepEnd RunScript(RuleAction.Shell shell, string source, Run run)
    {
        if (!AllowShellScripts)
        {
            return Skip(shell, source, run, "Shell scripts are turned off in General settings");
        }

        var (exitCode, output) = PowerShellRunner.Run(shell.Script, source, ScriptTimeout);
        if (exitCode != 0)
        {
            var tail = output.Length > MaxScriptMessage ? output[^MaxScriptMessage..] : output;
            throw new ExecutionException($"Script exited with {exitCode}: {tail}");
        }

        Log(run, shell, source, ActivityStatus.Done, message: output.Length > MaxScriptMessage ? output[..MaxScriptMessage] : output);
        return StepEnd.Next;
    }

    private StepEnd Extract(RuleAction.Extract extract, string source, string? planned, Run run)
    {
        if (planned is null)
        {
            return StepEnd.Next;
        }

        if (!Archiver.CanExtract(source))
        {
            return Skip(extract, source, run, "Only .zip, .tar, .tar.gz and .tgz archives can be extracted with what Windows has built in");
        }

        var limits = ExtractLimitsFor(new FileInfo(source).Length);
        return Produce(extract, source, planned, extract.OnConflict, run, "folder",
            (target, claim) => Archiver.Extract(source, target, limits, claim));
    }

    /// <summary>
    /// Makes something new from the item (a zip, an unpacked folder, a shortcut) at the planned path or the name the
    /// conflict policy picks. Undo sends it to the Recycle Bin, like a copy.
    /// </summary>
    private StepEnd Produce(RuleAction action, string source, string? planned, ConflictPolicy policy, Run run, string unfinished,
        Func<string, TargetClaim, IReadOnlyList<string>> make)
    {
        if (planned is null)
        {
            return StepEnd.Next;
        }

        guardrail.Check(planned);
        Directory.CreateDirectory(Path.GetDirectoryName(planned)!);
        switch (Resolve(planned, policy, run.Rule, source))
        {
            case Resolution.Skip skip:
                Log(run, action, source, ActivityStatus.Skipped, planned, skip.Reason);
                return StepEnd.StopRule;
            case Resolution.Use use:
                guardrail.Check(use.Target);
                return Apply(action, source, use, run, UndoKind.TrashCopy, claim => make(use.Target, claim), unfinished);
            default:
                throw new InvalidOperationException("Unknown resolution");
        }
    }

    private Resolution Resolve(string target, ConflictPolicy policy, Rule rule, string source)
    {
        if (!Exists(target))
        {
            return new Resolution.Use(target, null);
        }

        var name = Path.GetFileName(target);
        var displacesSource = PathTools.SamePath(target, source) || PathTools.IsInside(source, target);
        if (displacesSource && policy is ConflictPolicy.Overwrite or ConflictPolicy.RenameExisting)
        {
            return new Resolution.Skip($"{name} can't be moved out of the way because {Path.GetFileName(source)} is inside it");
        }

        switch (policy)
        {
            case ConflictPolicy.Skip:
                return new Resolution.Skip($"{name} already exists");
            case ConflictPolicy.Rename:
                return FreeNumberedName(target) is { } free
                    ? new Resolution.Use(free, null)
                    : new Resolution.Skip($"No free name for {name}");
            case ConflictPolicy.Overwrite:
                if (!rule.AllowOverwrite)
                {
                    return new Resolution.Skip($"{name} exists and overwriting is not confirmed in this rule");
                }

                // The replaced item goes to the Recycle Bin, never deleted; undo brings it back.
                guardrail.Check(target);
                return new Resolution.Use(target, trash.Trash(target));
            case ConflictPolicy.RenameExisting:
                // The item already there steps aside to "name 2.ext"; undo moves it back.
                guardrail.Check(target);
                if (FreeNumberedName(target) is not { } aside)
                {
                    return new Resolution.Skip($"No free name to move the existing {name} aside");
                }

                MoveItem(target, aside);
                return new Resolution.Use(target, aside);
            default:
                throw new ArgumentOutOfRangeException(nameof(policy));
        }
    }

    private static string? FreeNumberedName(string target)
    {
        var folder = Path.GetDirectoryName(target)!;
        var name = Path.GetFileName(target);
        for (var counter = 2; counter <= MaxCounter; counter++)
        {
            var candidate = Path.Combine(folder, PathTools.Numbered(name, counter));
            if (!Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private Resolution FirstFreeCounterName(RuleAction.Rename rename, FileFacts facts, string source)
    {
        for (var counter = 1; counter <= MaxCounter; counter++)
        {
            if (engine.Step(rename, facts, counter).Target is not { } target)
            {
                break;
            }

            var candidate = CanonicalItem(target);
            if (!Exists(candidate) || PathTools.SamePath(candidate, source))
            {
                return new Resolution.Use(candidate, null);
            }
        }

        return new Resolution.Skip($"No free name for {facts.FileName}");
    }

    /// <summary>Never replaces anything at <paramref name="target"/>: both calls fail when it is taken.</summary>
    internal static void MoveItem(string source, string target)
    {
        if (!Directory.Exists(source))
        {
            File.Move(source, target);
            return;
        }

        // Directory.Move can't cross drives, and copying then removing the original would need a delete.
        if (!string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase))
        {
            throw new ExecutionException(
                $"{Path.GetFileName(source)} is a folder and can't be moved to another drive; copy it instead");
        }

        Directory.Move(source, target);
    }

    /// <summary>Goes through a temporary name in the same folder; if the second step fails, the item gets its old name back.</summary>
    internal static void RenameCaseOnly(string source, string target)
    {
        var folder = Path.GetDirectoryName(source)!;
        var temporary = Path.Combine(folder, $"{Path.GetFileName(source)}.tidyup-{Guid.NewGuid():N}.tmp");
        MoveItem(source, temporary);
        try
        {
            MoveItem(temporary, target);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ExecutionException)
        {
            try
            {
                MoveItem(temporary, source);
            }
            catch (Exception rollback) when (rollback is IOException or UnauthorizedAccessException)
            {
                throw new ExecutionException($"Couldn't rename {source}; it is now called {temporary}: {exception.Message}");
            }

            throw;
        }
    }

    /// <summary>
    /// Links (symbolic links, junctions) are copied as links and never followed, like the macOS copy. The top-level
    /// item is created only where nothing is yet (<paramref name="claim"/> is set for it), so it never merges into or
    /// replaces something that appeared there in the meantime.
    /// </summary>
    private void CopyItem(string source, string target, List<string> skippedLinks, TargetClaim? claim = null)
    {
        var info = Directory.Exists(source) ? new DirectoryInfo(source) : (FileSystemInfo)new FileInfo(source);
        if (info.LinkTarget is not null)
        {
            try
            {
                LinkCopier(info, target);
                claim?.MarkCreated();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (claim is not null)
                {
                    throw new LinkNotCopiedException(
                        $"{info.Name} is a link and Windows didn't allow making a copy of it ({exception.Message})");
                }

                skippedLinks.Add(info.Name);
            }

            return;
        }

        if (info is FileInfo)
        {
            CopyFile(source, target, claim);
            return;
        }

        if (claim is null)
        {
            Directory.CreateDirectory(target);
        }
        else
        {
            NewItems.CreateFolder(target);
            claim.MarkCreated();
        }

        foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            CopyItem(entry.FullName, Path.Combine(target, entry.Name), skippedLinks);
        }
    }

    private static void CopyFile(string source, string target, TargetClaim? claim)
    {
        try
        {
            File.Copy(source, target, overwrite: false);
        }
        catch (Exception exception) when (claim is not null && exception is IOException or UnauthorizedAccessException)
        {
            if (NewItems.IsAlreadyThere(exception))
            {
                throw new TargetTakenException(target);
            }

            // With overwrite off, Windows only starts copying when no file is at the target, so a leftover file is
            // ours. A folder there makes the copy fail with "access denied" and is not ours.
            if (File.Exists(target))
            {
                claim.MarkCreated();
            }

            throw;
        }

        claim?.MarkCreated();
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <summary>The path with links along the way resolved, but not the item itself.</summary>
    private static string CanonicalItem(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var folder = Path.GetDirectoryName(full);
        return folder is null ? PathTools.Canonical(full) : Path.Combine(PathTools.Canonical(folder), Path.GetFileName(full));
    }

    private void Log(Run run, RuleAction action, string source, ActivityStatus status, string? target = null, string message = "",
        UndoInfo? undo = null)
    {
        var record = new ActivityRecord
        {
            BatchId = run.BatchId,
            RuleName = run.Rule.Name,
            Action = action.Verb,
            Status = status,
            SourcePath = source,
            TargetPath = target,
            Message = message,
            Undo = undo,
        };
        try
        {
            record = store.Insert(record);
        }
#pragma warning disable CA1031 // A full or locked database must not undo the work that was already done.
        catch (Exception)
#pragma warning restore CA1031
        {
        }

        run.Records.Add(record);
    }

    /// <summary>A short, readable reason for the activity log instead of a raw system error dump.</summary>
    public static string PlainWords(Exception exception) => exception switch
    {
        NoRecycleBinException or RecycleFailedException or SafetyRefusal or ExecutionException or LinkNotCopiedException
            or TargetTakenException
            => exception.Message,
        FileNotFoundException or DirectoryNotFoundException => $"{exception.Message} (it's no longer there)",
        UnauthorizedAccessException => $"{exception.Message} (Windows didn't allow it; check the file's permissions)",
        IOException { HResult: SharingViolation or LockViolation } =>
            $"{exception.Message} (it's in use by another app; close it and try again)",
        IOException { HResult: DiskFull or HandleDiskFull } => $"{exception.Message} (the disk is full)",
        _ => exception.Message,
    };
}
