using System.Text;
using TidyUpMyFiles.Core.Model;

namespace TidyUpMyFiles.Core.Engine;

/// <summary>
/// Fills <c>{token}</c> placeholders in rename patterns and destination folders.
/// Tokens: <c>{name}</c> (without extension), <c>{ext}</c>, <c>{kind}</c>, <c>{counter}</c>,
/// <c>{date:FORMAT}</c> / <c>{created:…}</c> / <c>{modified:…}</c> / <c>{added:…}</c> / <c>{taken:…}</c> (Unicode date patterns),
/// and <c>{date|created|modified|added|taken}.{year|month|day|monthname}</c>. <c>taken</c> is a photo's EXIF date;
/// <c>date</c> is the moment the rule runs. Unknown tokens are left untouched so mistakes stay visible in the preview.
/// </summary>
public sealed class TokenRenderer(DateTimeOffset now, TimeZoneInfo timeZone)
{
    private static readonly HashSet<string> DateSources = ["date", "now", "created", "modified", "added", "taken"];

    public DateTimeOffset Now { get; } = now;

    public TimeZoneInfo TimeZone { get; } = timeZone;

    public static bool UsesCounter(string template) => template.Contains("{counter}", StringComparison.Ordinal);

    public string Render(string template, FileFacts facts, int counter = 1)
    {
        var output = new StringBuilder();
        var index = 0;
        while (index < template.Length)
        {
            var close = template[index] == '{' ? template.IndexOf('}', index) : -1;
            if (close < 0)
            {
                output.Append(template[index]);
                index++;
                continue;
            }

            var token = template[(index + 1)..close];
            output.Append(Value(token, facts, counter) ?? "{" + token + "}");
            index = close + 1;
        }
        return output.ToString();
    }

    private string? Value(string token, FileFacts facts, int counter)
    {
        switch (token)
        {
            case "name":
                return facts.BaseName;
            case "ext":
                return facts.Extension;
            case "kind":
                return facts.Kind.ToString().ToLowerInvariant();
            case "counter":
                return counter.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        var colon = token.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0)
        {
            var source = token[..colon];
            var format = token[(colon + 1)..];
            if (!DateSources.Contains(source) || format.Length == 0)
            {
                return null;
            }
            return DateNamed(source, facts) is { } date ? Formatted(date, format) : "unknown";
        }

        var parts = token.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2 && DateNamed(parts[0], facts) is { } named)
        {
            return parts[1] switch
            {
                "year" => Formatted(named, "yyyy"),
                "month" => Formatted(named, "MM"),
                "day" => Formatted(named, "dd"),
                "monthname" => Formatted(named, "MMMM"),
                _ => null,
            };
        }
        return null;
    }

    private DateTimeOffset? DateNamed(string name, FileFacts facts) => name switch
    {
        "date" or "now" => Now,
        "created" => facts.Created ?? facts.Modified,
        "modified" => facts.Modified,
        "taken" => facts.Taken ?? facts.Created ?? facts.Modified,
        "added" => facts.Added ?? facts.Created ?? facts.Modified,
        _ => null,
    };

    private string? Formatted(DateTimeOffset date, string format) =>
        DatePattern.Format(TimeZoneInfo.ConvertTime(date, TimeZone), format);
}
