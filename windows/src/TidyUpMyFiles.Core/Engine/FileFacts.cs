using Microsoft.Win32;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Platform;

namespace TidyUpMyFiles.Core.Engine;

/// <summary>Everything the rule engine may look at for one file. Plain data, so tests can build it by hand.</summary>
public sealed record FileFacts(string Path)
{
    public bool IsDirectory { get; init; }

    public long Size { get; init; }

    public DateTimeOffset? Created { get; init; }

    public DateTimeOffset? Modified { get; init; }

    /// <summary>When it arrived in its folder. Windows doesn't record that, so the reader fills in the creation time.</summary>
    public DateTimeOffset? Added { get; init; }

    public EquatableList<string> Tags { get; init; } = EquatableList.Empty<string>();

    public ColorLabel ColorLabel { get; init; }

    /// <summary>Where it was downloaded from: the download address first, then the page it came from.</summary>
    public EquatableList<string> SourceUrls { get; init; } = EquatableList.Empty<string>();

    /// <summary>When a photo was taken, from its EXIF data.</summary>
    public DateTimeOffset? Taken { get; init; }

    public DateTimeOffset? LastOpened { get; init; }

    public bool IsEmpty { get; init; }

    /// <summary>Filled only when a rule looks at file contents (it can be slow).</summary>
    public string? TextContent { get; init; }

    /// <summary>Filled only when a rule looks for duplicates: the earlier item with identical content.</summary>
    public string? DuplicateOf { get; init; }

    public string FileName => System.IO.Path.GetFileName(Path);

    public string BaseName => ExtensionDot is { } dot ? FileName[..dot] : FileName;

    /// <summary>The text after the last dot, as typed (case kept); empty for names like <c>.env</c>.</summary>
    public string Extension => ExtensionDot is { } dot ? FileName[(dot + 1)..] : "";

    public FileKind Kind => FileKinds.Classify(FileName, IsDirectory);

    /// <summary>Date used for "age": when it arrived in its folder, else when it was created.</summary>
    public DateTimeOffset? AgeReferenceDate => Added ?? Created ?? Modified;

    // A leading dot (".bashrc") or a trailing dot is not an extension.
    private int? ExtensionDot
    {
        get
        {
            var dot = FileName.LastIndexOf('.');
            return dot <= 0 || dot == FileName.Length - 1 ? null : dot;
        }
    }
}

public static class FileFactsReader
{
    private const int FolderSizeItemLimit = 50_000;

    private static readonly Lazy<bool> LastAccessUpdates = new(ReadLastAccessSetting);

    /// <summary>False when NTFS last-access updates are switched off, so "last opened" can't be known.</summary>
    internal static bool LastAccessUpdatesEnabled => LastAccessUpdates.Value;

    /// <summary>
    /// Reads a file's facts. Slow details (folder sizes, photo dates, last opened) are read only when
    /// <paramref name="needs"/> asks for them; by default everything is read.
    /// </summary>
    /// <exception cref="FileNotFoundException">Nothing exists at <paramref name="path"/>.</exception>
    public static FileFacts Read(string path, FactNeeds needs = FactNeeds.All) =>
        LastAccess.Preserving(path, () => ReadFacts(path, needs));

    private static FileFacts ReadFacts(string path, FactNeeds needs)
    {
        FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        if (!info.Exists)
        {
            throw new FileNotFoundException($"\"{Path.GetFileName(path)}\" doesn't exist.", path);
        }

        // Read before anything else opens the file.
        var lastOpened = needs.HasFlag(FactNeeds.LastOpened) && LastAccessUpdatesEnabled
            ? Utc(info.LastAccessTimeUtc)
            : null;
        var isDirectory = info is DirectoryInfo;
        var size = info switch
        {
            FileInfo file => file.Length,
            _ => needs.HasFlag(FactNeeds.FolderSize) ? DirectorySize(path) : 0,
        };
        var kind = FileKinds.Classify(info.Name, isDirectory);
        var created = Utc(info.CreationTimeUtc);

        return new FileFacts(path)
        {
            IsDirectory = isDirectory,
            Size = size,
            Created = created,
            Modified = Utc(info.LastWriteTimeUtc),
            Added = created,
            Tags = new(FileTags.Read(path)),
            ColorLabel = FileTags.ReadColor(path),
            SourceUrls = new(AlternateStreams.ReadSourceUrls(path)),
            Taken = kind == FileKind.Image && needs.HasFlag(FactNeeds.Taken) ? PropertyStore.ReadDateTaken(path) : null,
            LastOpened = lastOpened,
            IsEmpty = isDirectory ? FolderIsEmpty(path) : size == 0,
        };
    }

    private static DateTimeOffset? Utc(DateTime time) =>
        time.ToFileTimeUtc() <= 0 ? null : new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc));

    // Unlike Swift, a folder that can't be listed counts as not empty, so it is never trashed as "empty".
    private static bool FolderIsEmpty(string path)
    {
        try
        {
            // Not IgnoreInaccessible: that would turn "access denied" on the folder itself into an empty listing.
            var visible = new EnumerationOptions { AttributesToSkip = FileAttributes.Hidden, IgnoreInaccessible = false };
            return !Directory.EnumerateFileSystemEntries(path, "*", visible).Any();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Total size of a folder; stops after the item limit so a huge folder can't stall a scan.</summary>
    private static long DirectorySize(string path)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        long total = 0;
        var count = 0;
        try
        {
            foreach (var child in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
            {
                total += child is FileInfo file ? file.Length : 0;
                count++;
                if (count >= FolderSizeItemLimit)
                {
                    break;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Keep what was added up so far.
        }
        return total;
    }

    // NtfsDisableLastAccessUpdate: the low bit set means Windows doesn't update last-access times.
    private static bool ReadLastAccessSetting()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\FileSystem");
            var value = key?.GetValue("NtfsDisableLastAccessUpdate");
            return value is not int setting || (setting & 1) == 0;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return true;
        }
    }
}

/// <summary>
/// NTFS moves an item's last-access time whenever its bytes are read (property handlers, content reads, hashing),
/// which would make every scanned file look "just opened". Reads go through here and the time is put back.
/// </summary>
internal static class LastAccess
{
    public static T Preserving<T>(string path, Func<T> read)
    {
        var before = Current(path);
        try
        {
            return read();
        }
        finally
        {
            if (before is { } time)
            {
                Restore(path, time);
            }
        }
    }

    public static void Preserving(string path, Action change) =>
        Preserving(path, () =>
        {
            change();
            return true;
        });

    private static DateTime? Current(string path)
    {
        try
        {
            return File.Exists(path) ? File.GetLastAccessTimeUtc(path)
                : Directory.Exists(path) ? Directory.GetLastAccessTimeUtc(path)
                : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static void Restore(string path, DateTime time)
    {
        try
        {
            if (Current(path) is { } now && now != time)
            {
                if (Directory.Exists(path))
                {
                    Directory.SetLastAccessTimeUtc(path, time);
                }
                else
                {
                    File.SetLastAccessTimeUtc(path, time);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Read-only or locked item: the facts are still right, only "last opened" may drift.
        }
    }
}

/// <summary>Slow facts a scan may skip when no rule uses them.</summary>
[Flags]
#pragma warning disable CA1711 // "Needs" is the Swift name (FactNeeds), not a flags-suffix mistake.
public enum FactNeeds
#pragma warning restore CA1711
{
    None = 0,

    /// <summary>Kept for parity with macOS (a Spotlight lookup there); the Zone.Identifier stream is always read.</summary>
    SourceUrl = 1 << 0,

    LastOpened = 1 << 1,

    /// <summary>Adding up everything inside a folder.</summary>
    FolderSize = 1 << 2,

    Taken = 1 << 3,

    Text = 1 << 4,

    Duplicates = 1 << 5,

    All = SourceUrl | LastOpened | FolderSize | Taken | Text | Duplicates,
}

public static class FactNeedsExtensions
{
    extension(FactNeeds)
    {
        /// <summary>What the enabled rules look at, in their conditions and in their name/folder templates.</summary>
        public static FactNeeds ForRules(IEnumerable<Rule> rules)
        {
            var needs = FactNeeds.None;
            foreach (var rule in rules.Where(rule => rule.Enabled))
            {
                if (rule.Condition.Contains(condition => condition is Condition.SourceUrl))
                {
                    needs |= FactNeeds.SourceUrl;
                }
                if (rule.Condition.Contains(condition => condition is Condition.LastOpened))
                {
                    needs |= FactNeeds.LastOpened;
                }
                if (rule.Condition.Contains(condition => condition is Condition.Size))
                {
                    needs |= FactNeeds.FolderSize;
                }
                if (rule.Condition.Contains(condition => condition is Condition.Taken))
                {
                    needs |= FactNeeds.Taken;
                }
                if (rule.Condition.NeedsText())
                {
                    needs |= FactNeeds.Text;
                }
                if (rule.Condition.NeedsDuplicates())
                {
                    needs |= FactNeeds.Duplicates;
                }
                foreach (var action in rule.Actions)
                {
                    if (Template(action).Contains("{taken", StringComparison.Ordinal))
                    {
                        needs |= FactNeeds.Taken;
                    }
                }
            }
            return needs;
        }
    }

    private static string Template(RuleAction action) => action switch
    {
        RuleAction.Move move => move.Destination,
        RuleAction.Copy copy => copy.Destination,
        RuleAction.Archive archive => archive.Destination,
        RuleAction.Extract extract => extract.Destination,
        RuleAction.MakeAlias alias => alias.Destination,
        RuleAction.Rename rename => rename.Pattern,
        _ => "",
    };
}
