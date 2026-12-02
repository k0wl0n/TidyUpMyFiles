using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.Core.Trash;

/// <param name="Path">Where the item is now (a <c>$R…</c> path in the Recycle Bin).</param>
/// <param name="OriginalPath">Where it was before it was recycled, when Windows knows.</param>
/// <param name="TrashedAt">When it went to the Recycle Bin.</param>
public sealed record TrashItem(string Path, string? OriginalPath, DateTimeOffset TrashedAt, long Size);

public sealed record SmartTrashPlan(IReadOnlyList<TrashItem> Items)
{
    public long TotalBytes => Items.Sum(item => item.Size);
}

/// <summary>What is in a Recycle Bin, and removing chosen items from it for good.</summary>
public interface ITrashListing
{
    IReadOnlyList<TrashItem> Scan();

    /// <summary>Removes exactly this item for good. Throws, and removes nothing, when it is not an item of this bin.</summary>
    void Remove(TrashItem item);
}

/// <summary>
/// Empties old items from the Recycle Bin. This is the one place TidyUpMyFiles deletes for good, so it is off by
/// default and the app shows a summary that has to be confirmed before it runs on its own.
/// </summary>
public sealed class SmartTrash(ITrashListing listing)
{
    private const double BytesPerGB = 1e9;

    public IReadOnlyList<TrashItem> Scan() => listing.Scan();

    /// <summary>Items older than the limit go; then, if a size cap is set, the oldest remaining items go until the bin fits.</summary>
    public static SmartTrashPlan Plan(IReadOnlyList<TrashItem> items, SmartTrashSettings settings, DateTimeOffset now)
    {
        var cutoff = Cutoff(now, settings.OlderThanDays);
        var remove = items.Where(item => item.TrashedAt < cutoff).ToList();
        if (settings.MaxSizeGB is { } maxSizeGB && double.IsFinite(maxSizeGB))
        {
            var limit = ByteLimit(maxSizeGB);
            var removedPaths = remove.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var kept = new Queue<TrashItem>(items.Where(item => !removedPaths.Contains(item.Path)).OrderBy(item => item.TrashedAt));
            var keptBytes = kept.Sum(item => item.Size);
            while (keptBytes > limit && kept.TryDequeue(out var oldest))
            {
                keptBytes -= oldest.Size;
                remove.Add(oldest);
            }
        }

        return new SmartTrashPlan([.. remove.OrderBy(item => item.TrashedAt)]);
    }

    /// <summary>Removes the planned items one by one; an item that fails is reported and the rest still go.</summary>
    public (IReadOnlyList<TrashItem> Removed, IReadOnlyList<(TrashItem, Exception)> Failures) Empty(SmartTrashPlan plan)
    {
        List<TrashItem> removed = [];
        List<(TrashItem, Exception)> failures = [];
        foreach (var item in plan.Items)
        {
            try
            {
                listing.Remove(item);
                removed.Add(item);
            }
#pragma warning disable CA1031 // Each failure is returned to the caller; the other items are still removed.
            catch (Exception error)
#pragma warning restore CA1031
            {
                failures.Add((item, error));
            }
        }

        return (removed, failures);
    }

    /// <summary>An age that can't be a date (too big, not a number) removes nothing by age.</summary>
    private static DateTimeOffset Cutoff(DateTimeOffset now, double olderThanDays)
    {
        if (!double.IsFinite(olderThanDays))
        {
            return DateTimeOffset.MinValue;
        }

        try
        {
            return now.AddDays(-olderThanDays);
        }
        catch (ArgumentOutOfRangeException)
        {
            return DateTimeOffset.MinValue;
        }
    }

    private static long ByteLimit(double maxSizeGB)
    {
        var bytes = maxSizeGB * BytesPerGB;
        return bytes <= 0 ? 0 : bytes >= long.MaxValue ? long.MaxValue : (long)bytes;
    }
}

/// <summary>A Recycle Bin that is just a folder (demo mode): its items are the folder's direct entries.</summary>
public sealed class FolderTrashListing(string folder) : ITrashListing
{
    public string Folder { get; } = folder;

    /// <summary>Hidden and system entries are left out. A folder has no "date added", so the last change counts.</summary>
    public IReadOnlyList<TrashItem> Scan()
    {
        if (!Directory.Exists(Folder))
        {
            return [];
        }

        return [.. new DirectoryInfo(Folder).EnumerateFileSystemInfos("*", new EnumerationOptions()).Select(entry =>
            new TrashItem(entry.FullName, null, new DateTimeOffset(entry.LastWriteTimeUtc), TrashFiles.SizeOf(entry.FullName)))];
    }

    /// <summary>Only a direct entry of the folder, also after links are resolved.</summary>
    public void Remove(TrashItem item)
    {
        var refusal = new IOException($"{item.Path} is not in {Folder}, so it was left alone");
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(item.Path);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw refusal;
        }

        var name = Path.GetFileName(fullPath);
        var parent = Path.GetDirectoryName(fullPath);
        if (name.Length == 0 || parent is null)
        {
            throw refusal;
        }

        var canonicalFolder = PathTools.Canonical(Folder);
        if (!string.Equals(PathTools.Canonical(parent), canonicalFolder, StringComparison.OrdinalIgnoreCase))
        {
            throw refusal;
        }

        TrashFiles.DeleteForGood(Path.Combine(canonicalFolder, name));
    }
}

/// <summary>Sizes and permanent removal for Smart Trash. Links are never followed: a link counts and goes as itself.</summary>
internal static class TrashFiles
{
    private static readonly EnumerationOptions EverythingButLinks = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = true,
    };

    private static readonly EnumerationOptions DirectEntries = new()
    {
        RecurseSubdirectories = false,
        AttributesToSkip = 0,
    };

    /// <summary>A file's size, or the sum of the files in a folder (links not followed, so not counted).</summary>
    public static long SizeOf(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                return 0;
            }

            return (attributes & FileAttributes.Directory) != 0
                ? new DirectoryInfo(path).EnumerateFiles("*", EverythingButLinks).Sum(file => file.Length)
                : new FileInfo(path).Length;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>Deletes a file or folder for good. Callers must have checked the path is an item they may remove.</summary>
    public static void DeleteForGood(string path)
    {
        var attributes = File.GetAttributes(path);
        var isFolder = (attributes & FileAttributes.Directory) != 0;
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            // A junction or symbolic link: only the link goes, never what it points to.
            if (isFolder)
            {
                Directory.Delete(path);
            }
            else
            {
                File.Delete(path);
            }

            return;
        }

        if ((attributes & FileAttributes.ReadOnly) != 0)
        {
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }

        if (!isFolder)
        {
            File.Delete(path);
            return;
        }

        foreach (var entry in Directory.EnumerateFileSystemEntries(path, "*", DirectEntries).ToList())
        {
            DeleteForGood(entry);
        }

        Directory.Delete(path);
    }
}
