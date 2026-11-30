namespace TidyUpMyFiles.Core.Engine;

public static class PathTools
{
    private const int MaxLinkDepth = 16;

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static string RealUserProfile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>
    /// The home folder rules see as <c>~</c>. <c>TIDYUP_DEMO_HOME</c> swaps in a throwaway folder (demo and
    /// screenshot mode): <c>~</c>, the Recycle Bin, settings and logs then all live inside it.
    /// </summary>
    public static string HomeDirectory
    {
        get
        {
            var demo = Environment.GetEnvironmentVariable("TIDYUP_DEMO_HOME");
            return string.IsNullOrEmpty(demo) ? RealUserProfile : demo;
        }
    }

    public static bool IsDemoHome =>
        !string.Equals(HomeDirectory, RealUserProfile, StringComparison.OrdinalIgnoreCase);

    public static string ExpandTilde(string path)
    {
        if (path == "~")
        {
            return HomeDirectory;
        }

        if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith(@"~\", StringComparison.Ordinal))
        {
            return Path.Combine(HomeDirectory, path[2..]);
        }

        return path;
    }

    /// <summary>Resolves a destination template that was already rendered: <c>~</c> expands, relative paths sit beside the file.</summary>
    public static string ResolveFolder(string rendered, string relativeToFolder)
    {
        var expanded = ExpandTilde(rendered);
        if (Path.IsPathFullyQualified(expanded))
        {
            return Path.GetFullPath(expanded);
        }

        return Path.GetFullPath(Path.Combine(relativeToFolder, expanded.TrimStart('\\', '/')));
    }

    /// <summary>Makes a rendered name safe as a single Windows file name.</summary>
    public static string SanitizeFileName(string name)
    {
        var cleaned = new string([.. name.Select(character => IsForbidden(character) ? '-' : character)]);
        cleaned = cleaned.TrimEnd('.', ' ').TrimStart(' ');
        if (cleaned.Length == 0)
        {
            return "untitled";
        }

        var dot = cleaned.IndexOf('.', StringComparison.Ordinal);
        var stem = dot < 0 ? cleaned : cleaned[..dot];
        return ReservedNames.Contains(stem.TrimEnd(' ')) ? "_" + cleaned : cleaned;
    }

    private static bool IsForbidden(char character) =>
        character < ' ' || character is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|';

    /// <summary><c>report.pdf</c> becomes <c>report 2.pdf</c> (the counter starts at 2, like Explorer).</summary>
    public static string Numbered(string fileName, int counter)
    {
        var extension = Path.GetExtension(fileName);
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        if (baseName.Length == 0)
        {
            baseName = fileName;
            extension = "";
        }

        return $"{baseName} {counter}{extension}";
    }

    /// <summary>True when <paramref name="path"/> is somewhere inside <paramref name="folder"/> (never the folder itself).</summary>
    public static bool IsInside(string path, string folder)
    {
        var basePath = RealPath(folder);
        var prefix = basePath.EndsWith('\\') ? basePath : basePath + "\\";
        return RealPath(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The full path with links and junctions resolved, also for paths that don't exist yet.</summary>
    public static string Canonical(string path) => RealPath(path);

    public static bool SamePath(string a, string b) =>
        string.Equals(RealPath(a), RealPath(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Resolves links along the deepest existing part of the path and appends the rest unchanged.</summary>
    private static string RealPath(string path, int depth = 0)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? "";
        var current = root;
        var remaining = full[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index < remaining.Length; index++)
        {
            var next = Path.Combine(current, remaining[index]);
            var info = ExistingInfo(next);
            if (info is null)
            {
                return Path.Combine([current, .. remaining[index..]]);
            }

            current = info.LinkTarget is not null && depth < MaxLinkDepth ? ResolveLink(info, next, depth) : next;
        }

        return current;
    }

    private static string ResolveLink(FileSystemInfo link, string fallback, int depth)
    {
        try
        {
            var target = link.ResolveLinkTarget(returnFinalTarget: true);
            return target is null ? fallback : RealPath(target.FullName, depth + 1);
        }
        catch (IOException)
        {
            return fallback;
        }
    }

    private static FileSystemInfo? ExistingInfo(string path)
    {
        var directory = new DirectoryInfo(path);
        if (directory.Exists)
        {
            return directory;
        }

        var file = new FileInfo(path);
        return file.Exists ? file : null;
    }
}
