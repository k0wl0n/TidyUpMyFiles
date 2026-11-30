using System.Text.RegularExpressions;
using TidyUpMyFiles.Core.Engine;

namespace TidyUpMyFiles.Core.Platform;

/// <summary>
/// Recognises the <c>$R…</c> items and <c>$I…</c> index files directly in <c>X:\$Recycle.Bin\&lt;SID&gt;\</c>. Undo and
/// Smart Trash both use it before they touch anything in the Recycle Bin.
/// </summary>
internal static partial class RecycleBinPaths
{
    [GeneratedRegex(@"^[A-Za-z]:\\\$Recycle\.Bin\\S-1-[0-9-]+\\\$R[^\\/:*?""<>|]+$", RegexOptions.IgnoreCase)]
    private static partial Regex Item();

    [GeneratedRegex(@"^[A-Za-z]:\\\$Recycle\.Bin\\S-1-[0-9-]+\\\$I[^\\/:*?""<>|]+$", RegexOptions.IgnoreCase)]
    private static partial Regex Index();

    [GeneratedRegex(@"^[A-Za-z]:\\\$Recycle\.Bin\\S-1-[0-9-]+$", RegexOptions.IgnoreCase)]
    private static partial Regex SidFolder();

    /// <summary>The path when it is exactly a <c>$R…</c> item (no <c>/</c>, no <c>..</c>, nothing Windows would rewrite).</summary>
    public static string? ExactItem(string path) => Exact(path, Item());

    /// <summary>The path when it is exactly a <c>$I…</c> index file.</summary>
    public static string? ExactIndex(string path) => Exact(path, Index());

    /// <summary>The <c>$I…</c> file Windows keeps beside a <c>$R…</c> item.</summary>
    public static string IndexFileOf(string item) =>
        Path.Combine(Path.GetDirectoryName(item)!, "$I" + Path.GetFileName(item)[2..]);

    /// <summary>
    /// The item with its folder's links resolved, or null unless it is exactly a <c>$R…</c> item and its folder is
    /// still a <c>&lt;SID&gt;</c> folder of the bin after links are resolved.
    /// </summary>
    public static string? ValidatedItem(string path, Func<string, string>? canonicalize = null)
    {
        if (ExactItem(path) is not { } item)
        {
            return null;
        }

        string canonicalFolder;
        try
        {
            canonicalFolder = (canonicalize ?? PathTools.Canonical)(Path.GetDirectoryName(item)!);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }

        var canonical = Path.Combine(canonicalFolder, Path.GetFileName(item));
        return SidFolder().IsMatch(canonicalFolder) && ExactItem(canonical) is not null ? canonical : null;
    }

    /// <summary>The path (without a <c>\\?\</c> prefix) when it is already in Windows' own full form and matches; otherwise null.</summary>
    private static string? Exact(string path, Regex pattern)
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
}
