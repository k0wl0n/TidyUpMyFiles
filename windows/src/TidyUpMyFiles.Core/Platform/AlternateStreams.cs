using System.Globalization;
using System.Text;
using TidyUpMyFiles.Core.Model;

namespace TidyUpMyFiles.Core.Platform;

/// <summary>
/// NTFS alternate data streams beside a file: tags for types that can't hold <c>System.Keywords</c>, the colour
/// label, and the browser's <c>Zone.Identifier</c> download note.
/// </summary>
internal static class AlternateStreams
{
    public const string TagsStream = "TidyUpMyFiles.Tags";
    public const string ColorStream = "TidyUpMyFiles.Color";
    public const string ZoneIdentifierStream = "Zone.Identifier";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public static IReadOnlyList<string> ReadTags(string path) =>
        ReadStream(path, TagsStream) is { } text ? SplitTags(text) : [];

    /// <summary>One tag per line. An empty list removes the stream.</summary>
    public static void WriteTags(string path, IReadOnlyList<string> tags)
    {
        if (tags.Count == 0)
        {
            DeleteStream(path, TagsStream);
            return;
        }
        WriteStream(path, TagsStream, string.Join('\n', tags), "tags");
    }

    public static void DeleteTags(string path) => DeleteStream(path, TagsStream);

    public static ColorLabel ReadColor(string path)
    {
        var text = ReadStream(path, ColorStream)?.Trim();
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
               && Enum.IsDefined(typeof(ColorLabel), number)
            ? (ColorLabel)number
            : ColorLabel.None;
    }

    /// <summary>Stores the label as its number; <see cref="ColorLabel.None"/> removes the stream.</summary>
    public static void WriteColor(string path, ColorLabel label)
    {
        if (label == ColorLabel.None)
        {
            DeleteStream(path, ColorStream);
            return;
        }
        WriteStream(path, ColorStream, ((int)label).ToString(CultureInfo.InvariantCulture), "the colour");
    }

    /// <summary>The download address, then the page it came from, as browsers record them.</summary>
    public static IReadOnlyList<string> ReadSourceUrls(string path)
    {
        if (ReadStream(path, ZoneIdentifierStream) is not { } text)
        {
            return [];
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split('\n'))
        {
            var separator = line.IndexOf('=', StringComparison.Ordinal);
            if (separator > 0)
            {
                values[line[..separator].Trim()] = line[(separator + 1)..].Trim();
            }
        }

        var urls = new List<string>();
        foreach (var key in (string[])["HostUrl", "ReferrerUrl"])
        {
            if (values.TryGetValue(key, out var url) && url.Length > 0)
            {
                urls.Add(url);
            }
        }
        return urls;
    }

    private static string StreamPath(string path, string stream) => $"{Path.GetFullPath(path)}:{stream}";

    private static List<string> SplitTags(string text) =>
        [.. text.Split('\n').Select(line => line.Trim('\r')).Where(line => line.Length > 0)];

    // A missing stream, a missing file or a drive without streams all read as "nothing stored".
    private static string? ReadStream(string path, string stream)
    {
        try
        {
            return File.ReadAllText(StreamPath(path, stream), Utf8);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static void WriteStream(string path, string stream, string text, string what)
    {
        try
        {
            File.WriteAllText(StreamPath(path, stream), text, Utf8);
        }
        catch (Exception error) when (error is IOException or NotSupportedException or ArgumentException)
        {
            throw new IOException(
                $"Couldn't save {what} for \"{Path.GetFileName(path)}\". The drive it is on may not support them (only NTFS drives do).",
                error);
        }
    }

    private static void DeleteStream(string path, string stream)
    {
        try
        {
            File.Delete(StreamPath(path, stream));
        }
        catch (Exception error) when (error is IOException or NotSupportedException or ArgumentException)
        {
            // Nothing stored, or a drive without streams: there is nothing to remove.
        }
    }
}
