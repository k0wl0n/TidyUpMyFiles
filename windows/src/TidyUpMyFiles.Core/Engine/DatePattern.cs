using System.Globalization;
using System.Text;

namespace TidyUpMyFiles.Core.Engine;

/// <summary>
/// Name tokens use Unicode date patterns (<c>yyyy-MM-dd</c>, <c>EEEE d MMMM</c>), the same on macOS and Windows.
/// This turns them into .NET format strings.
/// </summary>
public static class DatePattern
{
    /// <summary>
    /// Letters .NET reads differently, or not at all, are escaped so they print as typed instead of changing meaning.
    /// Week numbers and other rare fields therefore stay literal.
    /// </summary>
    public static string ToDotNet(string unicodePattern)
    {
        var result = new StringBuilder();
        var index = 0;
        while (index < unicodePattern.Length)
        {
            var character = unicodePattern[index];
            if (character == '\'')
            {
                index = AppendQuoted(unicodePattern, index, result);
                continue;
            }

            var end = index;
            while (end < unicodePattern.Length && unicodePattern[end] == character)
            {
                end++;
            }
            AppendField(character, end - index, result);
            index = end;
        }
        return result.ToString();
    }

    /// <summary>
    /// Formats a date with a Unicode pattern; English names, like the macOS formatter.
    /// Null when .NET still rejects the pattern, so the caller can leave the token as typed.
    /// </summary>
    public static string? Format(DateTimeOffset date, string unicodePattern) =>
        FormatDotNet(date, ToDotNet(unicodePattern));

    internal static string? FormatDotNet(DateTimeOffset date, string format)
    {
        try
        {
            // A single letter alone would be read as a standard format such as "d" (short date).
            return date.ToString(format.Length == 1 ? "%" + format : format, CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    // 'text' is kept as quoted text; '' is a literal apostrophe.
    private static int AppendQuoted(string pattern, int start, StringBuilder result)
    {
        if (start + 1 < pattern.Length && pattern[start + 1] == '\'')
        {
            result.Append(@"\'");
            return start + 2;
        }

        var index = start + 1;
        result.Append('\'');
        while (index < pattern.Length)
        {
            if (pattern[index] == '\'')
            {
                if (index + 1 < pattern.Length && pattern[index + 1] == '\'')
                {
                    // An apostrophe inside the quoted text: close, escape it, reopen.
                    result.Append(@"'\''");
                    index += 2;
                    continue;
                }
                result.Append('\'');
                return index + 1;
            }
            // .NET reads a backslash inside quotes as an escape; ICU keeps it.
            result.Append(pattern[index] == '\\' ? @"\\" : pattern[index].ToString());
            index++;
        }
        // An unclosed quote: close it so .NET accepts the pattern.
        result.Append('\'');
        return index;
    }

    private static void AppendField(char letter, int count, StringBuilder result)
    {
        switch (letter)
        {
            case 'y':
                result.Append(count == 2 ? "yy" : "yyyy");
                break;
            case 'M' or 'L':
                result.Append('M', Math.Min(count, 4));
                break;
            case 'd':
                result.Append('d', Math.Min(count, 2));
                break;
            case 'E':
                result.Append(count == 4 ? "dddd" : "ddd");
                break;
            case 'a':
                result.Append("tt");
                break;
            case 'H' or 'h' or 'm' or 's':
                result.Append(letter, Math.Min(count, 2));
                break;
            case 'S':
                result.Append('f', Math.Min(count, 7));
                break;
            case '\\' or '%' or '"':
                for (var repeat = 0; repeat < count; repeat++)
                {
                    result.Append('\\').Append(letter);
                }
                break;
            case var other when char.IsAsciiLetter(other):
                for (var repeat = 0; repeat < count; repeat++)
                {
                    result.Append('\\').Append(other);
                }
                break;
            default:
                result.Append(letter, count);
                break;
        }
    }
}
