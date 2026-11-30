using System.Text.RegularExpressions;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Platform;

namespace TidyUpMyFiles.Core.Execution;

/// <summary>Why a step couldn't be undone, in words for the person.</summary>
public sealed class UndoException(string message) : Exception(message)
{
    public static UndoException NothingToUndo() => new("Nothing to undo");

    public static UndoException FileMissing(string path) => new($"The file is no longer at {RuleEngine.Abbreviate(path)}");

    public static UndoException GoneFromRecycleBin(string originalPath) =>
        new($"{Path.GetFileName(originalPath)} was already removed from the Recycle Bin");
}

/// <summary>
/// Reverses logged steps: moves and renames go back, recycled items come out of the Recycle Bin, copies go to the
/// Recycle Bin, tags and colours are restored. Never overwrites: a taken name gets a number. Both the place an item
/// is taken from and the place it goes back to pass the <see cref="SafetyGuard"/>.
/// </summary>
public sealed partial class UndoService(ActivityStore store, ITrashProvider trash, SafetyGuard? guardrail = null)
{
    private const int MaxCounter = 10_000;

    private readonly SafetyGuard guardrail = guardrail ?? new SafetyGuard();

    public void Undo(ActivityRecord record)
    {
        if (!record.CanUndo || record.Undo is not { } info)
        {
            throw UndoException.NothingToUndo();
        }

        switch (info.Kind)
        {
            case UndoKind.MoveBack:
                var displaced = DisplacedSource(info);
                var restoredAs = MoveBack(record, info);
                RestoreDisplaced(displaced, info);
                store.SetStatus(ActivityStatus.Undone, record.Id, restoredAs is null ? null : $"Restored as {Path.GetFileName(restoredAs)}");
                break;
            case UndoKind.TrashCopy:
                var displacedCopy = DisplacedSource(info);
                TrashCopy(record, info);
                RestoreDisplaced(displacedCopy, info);
                store.SetStatus(ActivityStatus.Undone, record.Id);
                break;
            case UndoKind.RestoreTags:
                guardrail.Check(RequireExisting(info.CurrentPath));
                FileTags.Write(info.CurrentPath, info.PreviousTags ?? EquatableList.Empty<string>());
                store.SetStatus(ActivityStatus.Undone, record.Id);
                break;
            case UndoKind.RestoreColor:
                guardrail.Check(RequireExisting(info.CurrentPath));
                var color = info.PreviousColor is { } raw && Enum.IsDefined((ColorLabel)raw) ? (ColorLabel)raw : ColorLabel.None;
                FileTags.WriteColor(info.CurrentPath, color);
                store.SetStatus(ActivityStatus.Undone, record.Id);
                break;
            default:
                throw new InvalidOperationException($"Unknown undo kind {info.Kind}");
        }
    }

    public ActivityRecord UndoLast()
    {
        var record = store.LastUndoable() ?? throw UndoException.NothingToUndo();
        Undo(record);
        return record;
    }

    /// <summary>Undoes every step of a batch, newest first. Returns the steps that could not be undone.</summary>
    public IReadOnlyList<(ActivityRecord Record, Exception Error)> UndoBatch(long batchId)
    {
        List<(ActivityRecord, Exception)> failures = [];
        foreach (var record in store.RecordsInBatch(batchId).Where(record => record.CanUndo))
        {
            try
            {
                Undo(record);
            }
#pragma warning disable CA1031 // Each failure is returned to the caller; the rest of the batch is still undone.
            catch (Exception error)
#pragma warning restore CA1031
            {
                failures.Add((record, error));
            }
        }

        return failures;
    }

    /// <summary>
    /// The <c>$I…</c> index file that Windows keeps beside a <c>$R…</c> item directly in <c>X:\$Recycle.Bin\&lt;SID&gt;\</c>,
    /// or null when the path is not exactly such an item (no <c>/</c>, no <c>..</c>, nothing Windows would rewrite).
    /// </summary>
    public static string? RecycleBinIndexFile(string recycledPath) =>
        ExactRecycleBinPath(recycledPath, RecycleBinItem()) is { } item ? IndexFileOf(item) : null;

    [GeneratedRegex(@"^[A-Za-z]:\\\$Recycle\.Bin\\S-1-[0-9-]+\\\$R[^\\/:*?""<>|]+$", RegexOptions.IgnoreCase)]
    private static partial Regex RecycleBinItem();

    [GeneratedRegex(@"^[A-Za-z]:\\\$Recycle\.Bin\\S-1-[0-9-]+\\\$I[^\\/:*?""<>|]+$", RegexOptions.IgnoreCase)]
    private static partial Regex RecycleBinIndex();

    [GeneratedRegex(@"^[A-Za-z]:\\\$Recycle\.Bin\\S-1-[0-9-]+$", RegexOptions.IgnoreCase)]
    private static partial Regex RecycleBinFolder();

    /// <summary>The path (without a <c>\\?\</c> prefix) when it is already in Windows' own full form and matches; otherwise null.</summary>
    private static string? ExactRecycleBinPath(string path, Regex pattern)
    {
        if (path.Contains('/', StringComparison.Ordinal))
        {
            return null;
        }

        var stripped = PathTools.StripDevicePrefix(path);
        if (PathTools.HasDevicePrefix(stripped) || stripped.Split('\\').Any(segment => segment is "." or ".."))
        {
            return null;
        }

        string full;
        try
        {
            full = Path.GetFullPath(stripped);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        return string.Equals(full, stripped, StringComparison.OrdinalIgnoreCase) && pattern.IsMatch(stripped) ? stripped : null;
    }

    private static string IndexFileOf(string item) =>
        Path.Combine(Path.GetDirectoryName(item)!, "$I" + Path.GetFileName(item)[2..]);

    /// <returns>The numbered path it was restored as, or null when it got its old name back.</returns>
    private string? MoveBack(ActivityRecord record, UndoInfo info)
    {
        var original = info.OriginalPath;
        guardrail.Check(original);
        if (string.Equals(info.CurrentPath, original, StringComparison.Ordinal))
        {
            return null;
        }

        var fromRecycleBin = record.Action == "trash" || NamesTheRecycleBin(info.CurrentPath);
        var (current, inRecycleBin) = TakenFrom(info.CurrentPath);
        if (!Exists(current))
        {
            throw fromRecycleBin ? UndoException.GoneFromRecycleBin(original) : UndoException.FileMissing(current);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(original)!);
        if (PathTools.SamePath(current, original))
        {
            // Only the case differs ("report.pdf" back to "report.PDF"): the same item on NTFS, not a taken name.
            ActionExecutor.RenameCaseOnly(current, original);
            return null;
        }

        var destination = FreeLocation(original);
        guardrail.Check(destination);
        MoveWithoutReplacing(current, destination);
        if (inRecycleBin)
        {
            ForgetRecycleBinEntry(current);
        }

        return destination == original ? null : destination;
    }

    private void TrashCopy(ActivityRecord record, UndoInfo info)
    {
        var copy = info.CurrentPath;
        // A copy's undo data never names the item it was copied from; refuse rather than send the original away.
        if (PathTools.SamePath(copy, record.SourcePath) || PathTools.SamePath(copy, info.OriginalPath))
        {
            throw new UndoException($"{Path.GetFileName(copy)} is the original, not a copy, so it was left where it is");
        }

        if (Exists(copy))
        {
            guardrail.Check(copy);
            trash.Trash(copy);
        }
    }

    /// <summary>Checked before anything moves, so a refused displaced path leaves the whole step as it is.</summary>
    private (string Path, bool InRecycleBin)? DisplacedSource(UndoInfo info) =>
        info.DisplacedTrashPath is { } displaced ? TakenFrom(displaced) : null;

    /// <summary>An item that <c>overwrite</c> or <c>rename_existing</c> moved out of the way comes back to its name.</summary>
    private void RestoreDisplaced((string Path, bool InRecycleBin)? displaced, UndoInfo info)
    {
        if (displaced is not var (source, inRecycleBin) || !Exists(source))
        {
            return;
        }

        var home = FreeLocation(info.CurrentPath);
        guardrail.Check(home);
        MoveWithoutReplacing(source, home);
        if (inRecycleBin)
        {
            ForgetRecycleBinEntry(source);
        }
    }

    private static bool NamesTheRecycleBin(string path) =>
        path.Split('\\', '/').Any(segment => segment.StartsWith("$RECYC", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Where an item is taken back from, after the guard. The guard refuses everything inside <c>$Recycle.Bin</c>, so a
    /// path naming the bin must be exactly a <c>$R…</c> item directly in <c>X:\$Recycle.Bin\&lt;SID&gt;</c>, also after
    /// links are resolved, and then passes every other check of the guard.
    /// </summary>
    private (string Path, bool InRecycleBin) TakenFrom(string path)
    {
        if (!NamesTheRecycleBin(path))
        {
            guardrail.Check(path);
            return (path, false);
        }

        var refusal = new UndoException($"{path} is not an item in the Recycle Bin, so it was left where it is");
        if (ExactRecycleBinPath(path, RecycleBinItem()) is not { } item)
        {
            throw refusal;
        }

        string canonicalFolder;
        try
        {
            canonicalFolder = PathTools.Canonical(Path.GetDirectoryName(item)!);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw refusal;
        }

        var canonical = Path.Combine(canonicalFolder, Path.GetFileName(item));
        if (!RecycleBinFolder().IsMatch(canonicalFolder) || ExactRecycleBinPath(canonical, RecycleBinItem()) is null)
        {
            throw refusal;
        }

        guardrail.CheckRecycleBinItem(canonical);
        return (canonical, true);
    }

    /// <param name="restoredFrom">A <c>$R…</c> path that <see cref="TakenFrom"/> validated.</param>
    private static void ForgetRecycleBinEntry(string restoredFrom)
    {
        // The $I file is Windows' record of an item that is no longer in the bin; left behind it shows as a ghost entry.
        // It is not the person's data, so it is the one file removed here (only after the $R item was moved out).
        var index = IndexFileOf(restoredFrom);
        if (ExactRecycleBinPath(index, RecycleBinIndex()) is not null && File.Exists(index) && !Exists(restoredFrom))
        {
            File.Delete(index);
        }
    }

    /// <summary>Something that appears at the free name in the meantime makes the move fail; it is never replaced.</summary>
    private static void MoveWithoutReplacing(string source, string destination)
    {
        try
        {
            ActionExecutor.MoveItem(source, destination);
        }
        catch (IOException) when (Exists(destination) && Exists(source))
        {
            throw new UndoException(
                $"Something else is now at {RuleEngine.Abbreviate(destination)}, so {Path.GetFileName(source)} was left at {RuleEngine.Abbreviate(source)}");
        }
    }

    private static string RequireExisting(string path) => Exists(path) ? path : throw UndoException.FileMissing(path);

    private static string FreeLocation(string path)
    {
        if (!Exists(path))
        {
            return path;
        }

        var folder = Path.GetDirectoryName(path)!;
        var name = Path.GetFileName(path);
        for (var counter = 2; counter <= MaxCounter; counter++)
        {
            var candidate = Path.Combine(folder, PathTools.Numbered(name, counter));
            if (!Exists(candidate))
            {
                return candidate;
            }
        }

        throw new UndoException($"No free name to restore {name} in {RuleEngine.Abbreviate(folder)}");
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
}
