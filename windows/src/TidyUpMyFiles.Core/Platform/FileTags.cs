using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Model;

namespace TidyUpMyFiles.Core.Platform;

/// <summary>
/// Tags and colour labels, the Windows stand-in for Finder tags. Tags live in Explorer's "Tags"
/// (<c>System.Keywords</c>) when the file type can hold them, otherwise in the <c>TidyUpMyFiles.Tags</c> stream.
/// Colours live in the <c>TidyUpMyFiles.Color</c> stream and are shown in the app only.
/// </summary>
public static class FileTags
{
    public static IReadOnlyList<string> Read(string path)
    {
        var keywords = PropertyStore.ReadKeywords(path);
        return keywords.Count > 0 ? keywords : AlternateStreams.ReadTags(path);
    }

    /// <summary>Replaces the item's tags. Like Finder tags, this leaves the modified and last-opened dates as they were.</summary>
    /// <exception cref="IOException">The tags couldn't be saved (for example on a drive that isn't NTFS).</exception>
    public static void Write(string path, IReadOnlyList<string> tags)
    {
        KeepingModificationDate(path, isFolder =>
        {
            if (!isFolder && PropertyStore.TryWriteKeywords(path, tags))
            {
                AlternateStreams.DeleteTags(path);
            }
            else
            {
                AlternateStreams.WriteTags(path, tags);
            }
        });
    }

    public static ColorLabel ReadColor(string path) => AlternateStreams.ReadColor(path);

    /// <exception cref="IOException">The colour couldn't be saved (for example on a drive that isn't NTFS).</exception>
    public static void WriteColor(string path, ColorLabel label) =>
        KeepingModificationDate(path, _ => AlternateStreams.WriteColor(path, label));

    private static void KeepingModificationDate(string path, Action<bool> change)
    {
        var isFolder = Directory.Exists(path);
        if (!isFolder && !File.Exists(path))
        {
            // Writing a stream to a missing path would create an empty file.
            throw new FileNotFoundException($"\"{Path.GetFileName(path)}\" no longer exists.", path);
        }
        var modified = isFolder ? Directory.GetLastWriteTimeUtc(path) : File.GetLastWriteTimeUtc(path);
        LastAccess.Preserving(path, () => change(isFolder));
        try
        {
            if (isFolder)
            {
                Directory.SetLastWriteTimeUtc(path, modified);
            }
            else
            {
                File.SetLastWriteTimeUtc(path, modified);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The tags are saved; a date that couldn't be put back is not worth failing over.
        }
    }
}
