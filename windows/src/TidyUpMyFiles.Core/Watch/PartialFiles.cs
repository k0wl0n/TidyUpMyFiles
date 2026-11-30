namespace TidyUpMyFiles.Core.Watch;

/// <summary>Names that mean "still downloading or being written", and system clutter that is never a person's file.</summary>
public static class PartialFiles
{
    public static readonly IReadOnlySet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "crdownload", "download", "part", "partial", "tmp", "temp", "opdownload", "!qb",
    };

    public static readonly IReadOnlySet<string> JunkNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Icon\r", "Thumbs.db", "desktop.ini",
    };

    public static bool IsPartial(string path) => Extensions.Contains(Path.GetExtension(path).TrimStart('.'));

    /// <summary>Firefox and others create the final name early and keep the data in a sibling <c>.part</c> file.</summary>
    public static bool HasPartialSibling(string path) => Extensions.Any(extension => File.Exists(path + "." + extension));

    public static bool ShouldIgnore(string path)
    {
        var name = Path.GetFileName(path);
        return name.StartsWith('.') || JunkNames.Contains(name) || IsPartial(path);
    }
}
