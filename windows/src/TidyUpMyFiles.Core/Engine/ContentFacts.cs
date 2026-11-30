using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using TidyUpMyFiles.Core.Model;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace TidyUpMyFiles.Core.Engine;

internal static class ConditionWalk
{
    /// <summary>True when this condition (or one nested inside it) satisfies <paramref name="predicate"/>.</summary>
    public static bool Contains(this Condition condition, Func<Condition, bool> predicate)
    {
        if (predicate(condition))
        {
            return true;
        }
        return condition switch
        {
            Condition.All all => all.Items.Any(item => item.Contains(predicate)),
            Condition.Any any => any.Items.Any(item => item.Contains(predicate)),
            Condition.Not not => not.Inner.Contains(predicate),
            _ => false,
        };
    }

    public static bool NeedsText(this Condition condition) => condition.Contains(item => item is Condition.Contents);

    public static bool NeedsDuplicates(this Condition condition) => condition.Contains(item => item is Condition.Duplicate);
}

/// <summary>Reads the text inside documents for <c>contents</c> conditions. Bounded so huge files stay quick.</summary>
public static class ContentReader
{
    /// <summary>Limit for PDF and word-processor text. Plain text is limited by <see cref="MaxPlainBytes"/> instead, as on macOS.</summary>
    internal const int MaxCharacters = 200_000;
    internal const int MaxPdfPages = 30;
    internal const int MaxPlainBytes = 1_000_000;

    // A backstop for word/document.xml full of markup; text itself is read in chunks and stops at MaxCharacters.
    private const long MaxDocxXmlCharacters = 20_000_000;

    private const string WordNamespace = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    // What macOS treats as text, source code, JSON or XML.
    private static readonly HashSet<string> PlainTextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "txt", "text", "md", "markdown", "csv", "tsv", "log", "tex", "srt", "vtt",
        "json", "xml", "yaml", "yml", "toml", "ini", "cfg", "conf", "sql", "env", "plist", "svg",
        "html", "htm", "css", "js", "mjs", "ts", "tsx", "jsx", "py", "swift", "java", "kt", "c", "h", "cpp", "hpp", "m",
        "cs", "go", "rs", "rb", "php", "sh", "zsh", "bash", "ps1", "psm1", "bat", "cmd", "r", "lua", "pl", "graphql", "proto",
    };

    /// <summary>The file's text, or null when it isn't a kind with text or can't be read.</summary>
    public static string? Text(string path) => LastAccess.Preserving(path, () => ReadText(path));

    private static string? ReadText(string path)
    {
        var extension = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        try
        {
            return extension switch
            {
                "pdf" => PdfText(path),
                "docx" => DocxText(path),
                "rtf" => Truncate(RtfText.Extract(File.ReadAllBytes(path))),
                _ when PlainTextExtensions.Contains(extension) => PlainText(path),
                _ => null,
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or XmlException)
        {
            return null;
        }
    }

    private static string Truncate(string text) => text.Length > MaxCharacters ? text[..MaxCharacters] : text;

    private static string PlainText(string path)
    {
        using var stream = File.OpenRead(path);
        var buffer = new byte[MaxPlainBytes];
        var length = stream.ReadAtLeast(buffer, MaxPlainBytes, throwOnEndOfStream: false);
        var bytes = buffer.AsSpan(0, length);
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            return Encoding.UTF8.GetString(bytes[3..]);
        }
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            return Encoding.Unicode.GetString(bytes[2..]);
        }
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return Encoding.BigEndianUnicode.GetString(bytes[2..]);
        }
        return Encoding.UTF8.GetString(bytes);
    }

    private static string? PdfText(string path)
    {
        try
        {
            using var document = PdfDocument.Open(path);
            var text = new StringBuilder();
            for (var number = 1; number <= Math.Min(document.NumberOfPages, MaxPdfPages); number++)
            {
                text.Append(ContentOrderTextExtractor.GetText(document.GetPage(number))).Append('\n');
                if (text.Length > MaxCharacters)
                {
                    break;
                }
            }
            return Truncate(text.ToString());
        }
#pragma warning disable CA1031 // PdfPig throws many exception types for damaged files; any of them means "no text".
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    /// <summary>The text runs of <c>word/document.xml</c>, one line per paragraph.</summary>
    private static string? DocxText(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry("word/document.xml");
        if (entry is null)
        {
            return null;
        }

        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = MaxDocxXmlCharacters };
        using var reader = XmlReader.Create(entry.Open(), settings);
        var text = new StringBuilder();
        try
        {
            ReadWordText(reader, text);
        }
        catch (XmlException) when (text.Length > 0)
        {
            // Too big or damaged further on: keep the text found so far.
        }
        return Truncate(text.ToString());
    }

    private static void ReadWordText(XmlReader reader, StringBuilder text)
    {
        var chunk = new char[8_192];
        var inText = false;
        while (text.Length <= MaxCharacters && reader.Read())
        {
            var isWord = reader.NamespaceURI == WordNamespace;
            switch (reader.NodeType)
            {
                case XmlNodeType.Element when isWord && reader.LocalName == "t":
                    inText = !reader.IsEmptyElement;
                    break;
                case XmlNodeType.Element when isWord && reader.LocalName == "tab":
                    text.Append('\t');
                    break;
                case XmlNodeType.Element when isWord && reader.LocalName is "br" or "cr":
                    text.Append('\n');
                    break;
                case XmlNodeType.EndElement when isWord && reader.LocalName == "t":
                    inText = false;
                    break;
                case XmlNodeType.EndElement when isWord && reader.LocalName == "p":
                    text.Append('\n');
                    break;
                case XmlNodeType.Text or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace when inText:
                    // In chunks: reader.Value would first build the whole (possibly huge) text node in memory.
                    int read;
                    while (text.Length <= MaxCharacters && (read = reader.ReadValueChunk(chunk, 0, chunk.Length)) > 0)
                    {
                        text.Append(chunk, 0, read);
                    }
                    break;
            }
        }
    }
}

/// <summary>Plain text of an RTF document: control words, font tables and other hidden groups are dropped.</summary>
internal static class RtfText
{
    private static readonly HashSet<string> HiddenGroups = new(StringComparer.Ordinal)
    {
        "fonttbl", "colortbl", "stylesheet", "info", "pict", "object", "fldinst", "header", "headerl", "headerr", "headerf",
        "footer", "footerl", "footerr", "footerf", "listtable", "listoverridetable", "rsidtbl", "generator", "xmlnstbl",
        "themedata", "colorschememapping", "latentstyles", "datastore", "filetbl", "revtbl", "pgdsctbl", "footnote",
    };

    public static string Extract(byte[] rtfBytes)
    {
        // RTF is 7-bit text; characters outside ASCII arrive as \'hh bytes or \uN escapes.
        var rtf = Encoding.Latin1.GetString(rtfBytes);
        var text = new StringBuilder();
        var pendingBytes = new List<byte>();
        var codePage = 1252;
        var groups = new Stack<(bool Hidden, int UnicodeFallback)>();
        var hidden = false;
        var unicodeFallback = 1;
        var charactersToSkip = 0;

        void Emit(string value)
        {
            if (pendingBytes.Count > 0)
            {
                text.Append(Decode(pendingBytes, codePage));
                pendingBytes.Clear();
            }
            if (!hidden)
            {
                text.Append(value);
            }
        }

        var index = 0;
        while (index < rtf.Length)
        {
            var character = rtf[index];
            if (character == '{')
            {
                Emit("");
                groups.Push((hidden, unicodeFallback));
                index++;
            }
            else if (character == '}')
            {
                Emit("");
                if (groups.Count > 0)
                {
                    (hidden, unicodeFallback) = groups.Pop();
                }
                index++;
            }
            else if (character is '\r' or '\n')
            {
                index++;
            }
            else if (character != '\\')
            {
                index++;
                if (charactersToSkip > 0)
                {
                    charactersToSkip--;
                    continue;
                }
                Emit(character.ToString());
            }
            else if (index + 1 < rtf.Length && char.IsAsciiLetter(rtf[index + 1]))
            {
                var (word, parameter, next) = ReadControlWord(rtf, index + 1);
                index = next;
                switch (word)
                {
                    case "par" or "line" or "sect" or "page" or "row":
                        Emit("\n");
                        break;
                    case "tab" or "cell":
                        Emit("\t");
                        break;
                    case "emdash":
                        Emit("\u2014");
                        break;
                    case "endash":
                        Emit("\u2013");
                        break;
                    case "bullet":
                        Emit("\u2022");
                        break;
                    case "lquote":
                        Emit("\u2018");
                        break;
                    case "rquote":
                        Emit("\u2019");
                        break;
                    case "ldblquote":
                        Emit("\u201C");
                        break;
                    case "rdblquote":
                        Emit("\u201D");
                        break;
                    case "u" when parameter is { } code:
                        Emit(((char)(code < 0 ? code + 65_536 : code)).ToString());
                        charactersToSkip = unicodeFallback;
                        break;
                    case "uc" when parameter is { } count:
                        unicodeFallback = count;
                        break;
                    case "ansicpg" when parameter is { } page:
                        codePage = page;
                        break;
                    default:
                        if (HiddenGroups.Contains(word))
                        {
                            hidden = true;
                        }
                        break;
                }
            }
            else
            {
                var symbol = index + 1 < rtf.Length ? rtf[index + 1] : '\\';
                index += 2;
                switch (symbol)
                {
                    case '\'' when index + 2 <= rtf.Length:
                        var hex = rtf.Substring(index, 2);
                        index += 2;
                        if (charactersToSkip > 0)
                        {
                            charactersToSkip--;
                        }
                        else if (!hidden && byte.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
                        {
                            pendingBytes.Add(value);
                        }
                        break;
                    case '*':
                        hidden = true;
                        break;
                    case '\\' or '{' or '}':
                        Emit(symbol.ToString());
                        break;
                    case '~':
                        Emit("\u00A0");
                        break;
                    case '_':
                        Emit("\u2011");
                        break;
                    case '\r' or '\n':
                        Emit("\n");
                        break;
                }
            }
        }
        Emit("");
        return text.ToString();
    }

    private static (string Word, int? Parameter, int Next) ReadControlWord(string rtf, int start)
    {
        var index = start;
        while (index < rtf.Length && char.IsAsciiLetter(rtf[index]))
        {
            index++;
        }
        var word = rtf[start..index];

        var numberStart = index;
        if (index < rtf.Length && rtf[index] == '-')
        {
            index++;
        }
        while (index < rtf.Length && char.IsAsciiDigit(rtf[index]))
        {
            index++;
        }
        int? parameter = int.TryParse(rtf.AsSpan(numberStart, index - numberStart), NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out var number) ? number : null;

        // One space after a control word only ends it.
        if (index < rtf.Length && rtf[index] == ' ')
        {
            index++;
        }
        return (word, parameter, index);
    }

    private static string Decode(List<byte> bytes, int codePage)
    {
        Encoding encoding;
        try
        {
            encoding = CodePagesEncodingProvider.Instance.GetEncoding(codePage) ?? Encoding.GetEncoding(codePage);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException)
        {
            encoding = Encoding.Latin1;
        }
        return encoding.GetString([.. bytes]);
    }
}

/// <summary>
/// Finds items with identical content among a folder's items. Sizes are compared first; only same-size
/// files are fingerprinted (SHA-256). The earliest arrival counts as the original, later ones as duplicates.
/// </summary>
public sealed class DuplicateIndex
{
    private readonly Lock gate = new();
    private readonly Dictionary<long, List<string>> bySize = [];
    private readonly Dictionary<string, string> hashes = new(StringComparer.OrdinalIgnoreCase);

    public DuplicateIndex(IEnumerable<string> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        foreach (var path in items)
        {
            if (RegularFileSize(path) is not { } size)
            {
                continue;
            }
            if (!bySize.TryGetValue(size, out var paths))
            {
                bySize[size] = paths = [];
            }
            paths.Add(path);
        }
    }

    /// <summary>The earlier item <paramref name="path"/> duplicates, or null when it is unique or itself the original.</summary>
    public string? OriginalFor(string path)
    {
        if (RegularFileSize(path) is not { } size)
        {
            return null;
        }

        var key = Key(path);
        List<string> others;
        lock (gate)
        {
            others = bySize.TryGetValue(size, out var paths)
                ? [.. paths.Where(other => !string.Equals(Key(other), key, StringComparison.OrdinalIgnoreCase))]
                : [];
        }
        if (others.Count == 0 || Hash(path) is not { } mine)
        {
            return null;
        }

        var twins = others.Where(other => Hash(other) == mine).ToList();
        if (twins.Count == 0)
        {
            return null;
        }

        var earliest = twins.Append(path).Aggregate((best, next) => IsEarlier(next, best) ? next : best);
        return string.Equals(Key(earliest), key, StringComparison.OrdinalIgnoreCase) ? null : earliest;
    }

    // Regular files only: folders, links and empty files are never duplicates.
    private static long? RegularFileSize(string path)
    {
        var info = new FileInfo(path);
        return info.Exists && !info.Attributes.HasFlag(FileAttributes.ReparsePoint) && info.Length > 0 ? info.Length : null;
    }

    private static string Key(string path)
    {
        try
        {
            return PathTools.Canonical(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Path.GetFullPath(path);
        }
    }

    private string? Hash(string path)
    {
        var key = Key(path);
        lock (gate)
        {
            if (hashes.TryGetValue(key, out var cached))
            {
                return cached;
            }
        }

        var digest = LastAccess.Preserving(path, () => FileHash(path));
        if (digest is null)
        {
            return null;
        }

        lock (gate)
        {
            hashes[key] = digest;
        }
        return digest;
    }

    private static string? FileHash(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // Windows has no "date added", so arrival is the creation time; equal dates fall back to name order.
    private static bool IsEarlier(string first, string second)
    {
        static DateTime Arrival(string path) => File.Exists(path) ? File.GetCreationTimeUtc(path) : DateTime.MaxValue;

        var (a, b) = (Arrival(first), Arrival(second));
        return a == b
            ? string.CompareOrdinal(Path.GetFileName(first), Path.GetFileName(second)) < 0
            : a < b;
    }
}
