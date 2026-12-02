using System.Formats.Tar;
using System.IO.Compression;
using TidyUpMyFiles.Core.Platform;

namespace TidyUpMyFiles.Core.Execution;

/// <summary>How much one archive may unpack to, so a tiny "zip bomb" can't fill the disk.</summary>
internal sealed record ExtractLimits(long MaxBytes, int MaxEntries)
{
    public const long MaxBytesCeiling = 20L << 30;

    private const long MaxBytesFloor = 1L << 30;
    private const long MaxRatio = 100;
    private const int DefaultMaxEntries = 100_000;

    /// <summary>
    /// 100 times the archive's size (text and logs often shrink 10 to 50 times), at least 1 GB and at most 20 GB.
    /// </summary>
    public static ExtractLimits For(long archiveSize)
    {
        var scaled = archiveSize > MaxBytesCeiling / MaxRatio ? MaxBytesCeiling : archiveSize * MaxRatio;
        return new ExtractLimits(Math.Clamp(scaled, MaxBytesFloor, MaxBytesCeiling), DefaultMaxEntries);
    }
}

/// <summary>Zips items and unpacks .zip and .tar archives with what .NET has built in.</summary>
internal static class Archiver
{
    private const int UnixFileTypeMask = 0xF000;
    private const int UnixSymbolicLink = 0xA000;
    private const int MaxNamesInANote = 5;

    private static readonly string[] ExtractableExtensions = [".zip", ".tar", ".tar.gz", ".tgz"];

    private static readonly HashSet<string> DeviceNames = new(
        ["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
            .. Enumerable.Range(0, 10).SelectMany(number => new[] { $"COM{number}", $"LPT{number}" }),
            "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³"],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Symbolic links and junctions only. Other reparse points (OneDrive placeholders, deduplicated files) are
    /// ordinary items and get zipped.
    /// </summary>
    internal static bool IsLink(FileSystemInfo item) => item.LinkTarget is not null;

    public static bool CanExtract(string path) =>
        ExtractableExtensions.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Zips a file, or a folder with its top folder kept (like Finder's "Compress"). Links inside a folder are left out,
    /// never followed. The zip is written under a temporary name and only takes <paramref name="target"/> when finished;
    /// an unfinished one goes to the Recycle Bin.
    /// </summary>
    /// <returns>Notes for the activity log.</returns>
    public static IReadOnlyList<string> Zip(string source, string target, ITrashProvider trash, TargetClaim claim)
    {
        var sourceInfo = Directory.Exists(source) ? new DirectoryInfo(source) : (FileSystemInfo)new FileInfo(source);
        if (IsLink(sourceInfo))
        {
            throw new ExecutionException($"{sourceInfo.Name} is a link; zip the item it points to instead");
        }

        var temporary = Path.Combine(Path.GetDirectoryName(target)!, $"~tidyup-{Guid.NewGuid():N}.tmp");
        var linksLeftOut = new List<string>();
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                if (sourceInfo is DirectoryInfo folder)
                {
                    AddFolder(zip, folder, folder.Name, linksLeftOut);
                }
                else
                {
                    zip.CreateEntryFromFile(source, sourceInfo.Name, CompressionLevel.Optimal);
                }
            }

            try
            {
                File.Move(temporary, target, overwrite: false);
            }
            catch (IOException exception) when (NewItems.IsAlreadyThere(exception))
            {
                throw new TargetTakenException(target);
            }

            claim.MarkCreated();
        }
        catch (Exception failure) when (File.Exists(temporary))
        {
            throw new ExecutionException($"{ActionExecutor.PlainWords(failure)}. {SendAway(temporary, "zip", trash)}");
        }

        return linksLeftOut.Count == 0 ? [] : [$"Links were left out of the zip: {Names(linksLeftOut)}"];
    }

    private static void AddFolder(ZipArchive zip, DirectoryInfo folder, string entryName, List<string> linksLeftOut)
    {
        var children = folder.EnumerateFileSystemInfos().OrderBy(child => child.Name, StringComparer.Ordinal).ToList();
        if (children.Count == 0)
        {
            zip.CreateEntry(entryName + "/");
        }

        foreach (var child in children)
        {
            var childName = $"{entryName}/{child.Name}";
            if (IsLink(child))
            {
                linksLeftOut.Add(childName);
            }
            else if (child is DirectoryInfo childFolder)
            {
                AddFolder(zip, childFolder, childName, linksLeftOut);
            }
            else
            {
                zip.CreateEntryFromFile(child.FullName, childName, CompressionLevel.Optimal);
            }
        }
    }

    /// <summary>
    /// Unpacks into <paramref name="folder"/>, which must not exist yet. Every entry must stay inside it, files are only
    /// ever created (never replaced), links in the archive are not made, and the limits stop a "zip bomb". On any
    /// problem it throws and the caller sends the unfinished folder to the Recycle Bin.
    /// </summary>
    /// <returns>Notes for the activity log.</returns>
    public static IReadOnlyList<string> Extract(string archive, string folder, ExtractLimits limits, TargetClaim claim)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
        var unpacking = new Unpacking(archive, Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), limits);
        NewItems.CreateFolder(unpacking.Folder);
        claim.MarkCreated();
        if (archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            ExtractZip(unpacking);
        }
        else
        {
            ExtractTar(unpacking);
        }

        var notes = new List<string>();
        if (unpacking.Links.Count > 0)
        {
            notes.Add($"Links inside the archive were not made: {Names(unpacking.Links)}");
        }

        if (unpacking.Special.Count > 0)
        {
            notes.Add($"Special items inside the archive were left out: {Names(unpacking.Special)}");
        }

        return notes;
    }

    private static void ExtractZip(Unpacking unpacking)
    {
        using var zip = ZipFile.OpenRead(unpacking.Archive);

        // The whole list is known up front, so a bad entry or a bomb is refused before anything is written.
        if (zip.Entries.Count > unpacking.Limits.MaxEntries)
        {
            throw unpacking.TooManyEntries();
        }

        var planned = zip.Entries.Select(entry => (Entry: entry, Path: unpacking.SafePath(entry.FullName))).ToList();
        if (planned.Sum(item => item.Entry.Length) > unpacking.Limits.MaxBytes)
        {
            throw unpacking.TooBig();
        }

        foreach (var (entry, path) in planned)
        {
            if (path is null)
            {
                continue;
            }

            if (((entry.ExternalAttributes >> 16) & UnixFileTypeMask) == UnixSymbolicLink)
            {
                unpacking.Links.Add(entry.FullName);
            }
            else if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(path);
            }
            else
            {
                using var data = entry.Open();
                unpacking.WriteFile(path, data, entry.LastWriteTime.UtcDateTime);
            }
        }
    }

    private static void ExtractTar(Unpacking unpacking)
    {
        using var file = new FileStream(unpacking.Archive, FileMode.Open, FileAccess.Read, FileShare.Read);
        using Stream stream = unpacking.Archive.EndsWith(".tar", StringComparison.OrdinalIgnoreCase)
            ? file
            : new GZipStream(file, CompressionMode.Decompress);
        using var reader = new TarReader(stream);
        var count = 0;
        while (reader.GetNextEntry() is { } entry)
        {
            if (++count > unpacking.Limits.MaxEntries)
            {
                throw unpacking.TooManyEntries();
            }

            if (entry.EntryType is TarEntryType.GlobalExtendedAttributes)
            {
                continue;
            }

            var path = unpacking.SafePath(entry.Name);
            if (path is null)
            {
                continue;
            }

            switch (entry.EntryType)
            {
                case TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile:
                    unpacking.WriteFile(path, entry.DataStream ?? Stream.Null, entry.ModificationTime.UtcDateTime);
                    break;
                case TarEntryType.Directory:
                    Directory.CreateDirectory(path);
                    break;
                case TarEntryType.SymbolicLink or TarEntryType.HardLink:
                    unpacking.Links.Add(entry.Name);
                    break;
                default:
                    unpacking.Special.Add(entry.Name);
                    break;
            }
        }
    }

    /// <summary>Sends an unfinished result to the Recycle Bin and says where it went, or where it still is.</summary>
    public static string SendAway(string path, string what, ITrashProvider trash)
    {
        try
        {
            return $"The unfinished {what} went to the Recycle Bin ({trash.Trash(path)}).";
        }
#pragma warning disable CA1031 // Reported in the message instead.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            return $"The unfinished {what} is still at {path} ({ActionExecutor.PlainWords(exception)}).";
        }
    }

    private static string Names(List<string> names) => names.Count <= MaxNamesInANote
        ? string.Join(", ", names)
        : $"{string.Join(", ", names.Take(MaxNamesInANote))} and {names.Count - MaxNamesInANote} more";

    private sealed class Unpacking(string archive, string folder, ExtractLimits limits)
    {
        public string Archive { get; } = archive;

        public string Folder { get; } = folder;

        public ExtractLimits Limits { get; } = limits;

        public List<string> Links { get; } = [];

        public List<string> Special { get; } = [];

        private long written;

        private string ArchiveName => Path.GetFileName(Archive);

        public ExecutionException TooManyEntries() =>
            new($"{ArchiveName} holds more than {Limits.MaxEntries:N0} items, so it was not unpacked");

        public ExecutionException TooBig() =>
            new($"{ArchiveName} would unpack to more than {Limits.MaxBytes:N0} bytes, so unpacking stopped to protect the disk");

        /// <summary>
        /// Where an entry goes inside the folder, or null for the folder itself ("./"). Anything that could land
        /// elsewhere is refused: absolute or drive paths, "..", alternate data streams, device names, and names Windows
        /// would silently change (a trailing dot or space).
        /// </summary>
        public string? SafePath(string entryName)
        {
            if (entryName.Length == 0 || entryName[0] is '/' or '\\' || entryName.Contains(':', StringComparison.Ordinal)
                || entryName.Contains('\0', StringComparison.Ordinal))
            {
                throw Unsafe(entryName);
            }

            var segments = new List<string>();
            foreach (var segment in entryName.Split('/', '\\'))
            {
                if (segment.Length == 0 || segment == ".")
                {
                    continue;
                }

                var stem = segment.Split('.')[0].TrimEnd(' ');
                if (segment == ".." || segment[^1] is '.' or ' ' || DeviceNames.Contains(stem))
                {
                    throw Unsafe(entryName);
                }

                segments.Add(segment);
            }

            if (segments.Count == 0)
            {
                return null;
            }

            var path = Path.GetFullPath(Path.Combine([Folder, .. segments]));
            if (!path.StartsWith(Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw Unsafe(entryName);
            }

            return path;
        }

        public void WriteFile(string path, Stream data, DateTime modifiedUtc)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81_920];
                int read;
                while ((read = data.Read(buffer, 0, buffer.Length)) > 0)
                {
                    written += read;
                    if (written > Limits.MaxBytes)
                    {
                        throw TooBig();
                    }

                    output.Write(buffer, 0, read);
                }
            }

            try
            {
                File.SetLastWriteTimeUtc(path, modifiedUtc);
            }
            catch (ArgumentOutOfRangeException)
            {
                // A date Windows can't store keeps the time it was unpacked.
            }
        }

        private ExecutionException Unsafe(string entryName) =>
            new($"{ArchiveName} has an unsafe item \"{entryName}\" (it points outside its folder or at a device), so unpacking stopped");
    }
}
