using System.Globalization;

namespace TidyUpMyFiles.Core.Model;

/// <summary>Accepts plain numbers and sizes such as "10 MB" or "1.5GB" (1 KB = 1000 bytes, like Finder).</summary>
public static class SizeParser
{
    private static readonly (string Suffix, double Multiplier)[] Units =
        [("tb", 1e12), ("gb", 1e9), ("mb", 1e6), ("kb", 1e3), ("b", 1)];

    public static double? Parse(string text)
    {
        var trimmed = text.Trim(' ', '\t').ToLowerInvariant();
        foreach (var (suffix, multiplier) in Units)
        {
            if (trimmed.EndsWith(suffix, StringComparison.Ordinal))
            {
                var number = trimmed[..^suffix.Length].Trim(' ', '\t');
                return TryParseNumber(number) * multiplier;
            }
        }
        return TryParseNumber(trimmed);
    }

    internal static double? TryParseNumber(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
}
