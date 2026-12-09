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
        !string.Equals(NormalizedFullPath(HomeDirectory), NormalizedFullPath(RealUserProfile), StringComparison.OrdinalIgnoreCase);

    private static string NormalizedFullPath(string path) =>
        Path.GetFullPath(StripDevicePrefix(path)).TrimEnd(Path.DirectorySeparatorChar);

    /// <summary>
    /// True for a demo home that is fully qualified and strictly inside the real profile's <c>AppData\Local\Temp</c>
    /// (links resolved). Only such a home may skip the real-profile AppData rule, because that folder lies in AppData.
    /// The known-folder API is used, not TMP/TEMP, which anyone can point at AppData itself.
    /// </summary>
    public static bool IsDemoHomeInsideTemp
    {
        get
        {
            if (!IsDemoHome || !Path.IsPathFullyQualified(HomeDirectory))
            {
                return false;
            }

            var temp = RealPath(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp"));
            var home = RealPath(HomeDirectory);
            return !string.Equals(home, temp, StringComparison.OrdinalIgnoreCase) && IsInside(home, temp);
        }
    }

    /// <summary>
    /// The path written the Windows way, with <c>\</c> (rules.yaml may use <c>/</c>, as the Mac app writes it).
    /// Slashes inside <c>{tokens}</c> stay, since date formats may use them.
    /// </summary>
    public static string WithNativeSeparators(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return path;
        }

        var characters = path.ToCharArray();
        var tokenDepth = 0;
        for (var index = 0; index < characters.Length; index++)
        {
            switch (characters[index])
            {
                case '{':
                    tokenDepth++;
                    break;
                case '}' when tokenDepth > 0:
                    tokenDepth--;
                    break;
                case '/' when tokenDepth == 0:
                    characters[index] = '\\';
                    break;
            }
        }

        return new string(characters);
    }

    /// <summary>
    /// A path as the person should read it: <c>~</c> expanded to the home folder (the demo folder in demo mode),
    /// Windows separators, device prefixes dropped. rules.yaml keeps <c>~\…</c>; only what is shown changes.
    /// </summary>
    public static string ForDisplay(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return path;
        }

        return WithNativeSeparators(StripDevicePrefix(ExpandTilde(path)));
    }

    /// <summary>Short text for cards: every path inside the home folder loses that prefix (<c>Documents\PDF</c>); others stay whole.</summary>
    public static string WithoutHome(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var home = WithNativeSeparators(HomeDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return text.Replace(home, "", StringComparison.OrdinalIgnoreCase);
    }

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
        var full = Path.GetFullPath(StripDevicePrefix(path));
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
        // Errors are not swallowed: SafetyGuard turns them into a refusal.
        var target = link.ResolveLinkTarget(returnFinalTarget: true);
        return target is null ? fallback : RealPath(target.FullName, depth + 1);
    }

    /// <summary>
    /// Turns <c>\\?\C:\x</c>, <c>\\.\C:\x</c> and <c>\\?\UNC\host\share</c> into the ordinary form. Other device
    /// paths (such as <c>GLOBALROOT</c>) keep their prefix so <see cref="HasDevicePrefix"/> can refuse them.
    /// </summary>
    internal static string StripDevicePrefix(string path)
    {
        var normalized = path.Length >= 2 && IsSeparator(path[0]) && IsSeparator(path[1])
            ? path.Replace('/', '\\')
            : path;
        foreach (var prefix in new[] { @"\\?\", @"\\.\" })
        {
            if (!normalized.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var rest = normalized[prefix.Length..];
            if (rest.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase))
            {
                return @"\\" + rest[4..];
            }

            if (rest.Length >= 2 && char.IsAsciiLetter(rest[0]) && rest[1] == ':' && (rest.Length == 2 || rest[2] == '\\'))
            {
                return rest;
            }
        }

        return normalized;
    }

    /// <summary>
    /// The full path with the <c>\\?\</c> (or <c>\\?\UNC\</c>) prefix. Raw Windows calls need it for paths over 260
    /// characters, because the apps don't declare themselves long-path aware.
    /// </summary>
    internal static string ExtendedLength(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return path;
        }

        var full = Path.GetFullPath(StripDevicePrefix(path));
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    internal static bool HasDevicePrefix(string strippedPath) =>
        strippedPath.StartsWith(@"\\?\", StringComparison.Ordinal)
        || strippedPath.StartsWith(@"\\.\", StringComparison.Ordinal)
        || strippedPath.StartsWith(@"\??\", StringComparison.Ordinal);

    private static bool IsSeparator(char character) => character is '\\' or '/';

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
