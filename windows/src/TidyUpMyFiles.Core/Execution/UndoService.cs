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
                var restoredAs = MoveBack(record, info);
                RestoreDisplaced(info);
                store.SetStatus(ActivityStatus.Undone, record.Id, restoredAs is null ? null : $"Restored as {Path.GetFileName(restoredAs)}");
                break;
            case UndoKind.TrashCopy:
                TrashCopy(record, info);
                RestoreDisplaced(info);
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
    /// The <c>$I…</c> index file that Windows keeps beside a <c>$R…</c> item in <c>X:\$Recycle.Bin\&lt;SID&gt;\</c>, or null
    /// when the path is not such an item.
    /// </summary>
    public static string? RecycleBinIndexFile(string recycledPath)
    {
        var match = RecycleBinItem().Match(recycledPath);
        return match.Success ? $"{match.Groups["folder"].Value}\\$I{match.Groups["suffix"].Value}" : null;
    }

    [GeneratedRegex(@"^(?<folder>[A-Za-z]:\\\$Recycle\.Bin\\[^\\]+)\\\$R(?<suffix>[^\\]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex RecycleBinItem();

    /// <returns>The numbered path it was restored as, or null when it got its old name back.</returns>
    private string? MoveBack(ActivityRecord record, UndoInfo info)
    {
        var current = info.CurrentPath;
        var original = info.OriginalPath;
        guardrail.Check(original);
        if (string.Equals(current, original, StringComparison.Ordinal))
        {
            return null;
        }

        var fromRecycleBin = record.Action == "trash" || RecycleBinIndexFile(current) is not null;
        if (!Exists(current))
        {
            throw fromRecycleBin ? UndoException.GoneFromRecycleBin(original) : UndoException.FileMissing(current);
        }

        CheckTakenFrom(current);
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
        ForgetRecycleBinEntry(current);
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

    /// <summary>An item that <c>overwrite</c> or <c>rename_existing</c> moved out of the way comes back to its name.</summary>
    private void RestoreDisplaced(UndoInfo info)
    {
        if (info.DisplacedTrashPath is not { } displaced || !Exists(displaced))
        {
            return;
        }

        CheckTakenFrom(displaced);
        var home = FreeLocation(info.CurrentPath);
        guardrail.Check(home);
        MoveWithoutReplacing(displaced, home);
        ForgetRecycleBinEntry(displaced);
    }

    /// <summary>
    /// The guard refuses everything inside <c>$Recycle.Bin</c>; an item the Recycle Bin itself holds (<c>$R…</c>) may
    /// still be taken back out, since that is how a recycled step is undone.
    /// </summary>
    private void CheckTakenFrom(string path)
    {
        if (RecycleBinIndexFile(path) is null)
        {
            guardrail.Check(path);
        }
    }

    private static void ForgetRecycleBinEntry(string restoredFrom)
    {
        // The $I file is Windows' record of an item that is no longer in the bin; left behind it shows as a ghost entry.
        // It is not the person's data, so it is the one file removed here (only after the $R item was moved out).
        if (RecycleBinIndexFile(restoredFrom) is { } index && File.Exists(index) && !Exists(restoredFrom))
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
