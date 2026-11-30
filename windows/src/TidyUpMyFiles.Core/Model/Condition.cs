using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TidyUpMyFiles.Core.Model;

/// <summary>Text test used by <c>name</c> and <c>source_url</c>. Every field that is set must hold.</summary>
public sealed record TextMatch
{
    public string? Contains { get; init; }

    public string? StartsWith { get; init; }

    public string? EndsWith { get; init; }

    public string? EqualsText { get; init; }

    public string? Regex { get; init; }

    /// <summary>Shell-style pattern such as <c>Invoice-*.pdf</c> (<c>*</c>, <c>?</c>, <c>[abc]</c>).</summary>
    public string? Glob { get; init; }

    public bool CaseSensitive { get; init; }

    public bool Matches(string text)
    {
        // Mac file names are often decomposed (e + accent); compare composed text like Swift does.
        text = text.Normalize(NormalizationForm.FormC);
        var subject = Normalized(text);
        if (Contains is not null && !subject.Contains(Normalized(Contains), StringComparison.Ordinal))
        {
            return false;
        }
        if (StartsWith is not null && !subject.StartsWith(Normalized(StartsWith), StringComparison.Ordinal))
        {
            return false;
        }
        if (EndsWith is not null && !subject.EndsWith(Normalized(EndsWith), StringComparison.Ordinal))
        {
            return false;
        }
        if (EqualsText is not null && subject != Normalized(EqualsText))
        {
            return false;
        }
        if (Regex is not null && !RegexMatches(text))
        {
            return false;
        }
        return Glob is null || Model.Glob.IsMatch(Glob.Normalize(NormalizationForm.FormC), text, ignoreCase: !CaseSensitive);
    }

    private string Normalized(string value)
    {
        var composed = value.Normalize(NormalizationForm.FormC);
        return CaseSensitive ? composed : composed.ToLowerInvariant();
    }

    // An invalid pattern, or one that takes more than a second, never matches.
    private bool RegexMatches(string text)
    {
        var options = CaseSensitive ? RegexOptions.CultureInvariant : RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
        try
        {
            return new Regex(Regex!, options, TimeSpan.FromSeconds(1)).IsMatch(text);
        }
        catch (Exception error) when (error is ArgumentException or RegexMatchTimeoutException)
        {
            return false;
        }
    }
}

/// <summary>Numeric comparison; every bound that is set must hold.</summary>
public sealed record NumberMatch
{
    public double? GreaterThan { get; init; }

    public double? AtLeast { get; init; }

    public double? LessThan { get; init; }

    public double? AtMost { get; init; }

    public double? EqualTo { get; init; }

    public bool Matches(double value) =>
        !(GreaterThan is { } greater && !(value > greater))
        && !(AtLeast is { } least && !(value >= least))
        && !(LessThan is { } less && !(value < less))
        && !(AtMost is { } most && !(value <= most))
        && !(EqualTo is { } equal && value != equal);
}

/// <summary>Date test; <c>Before</c>/<c>After</c> are <c>yyyy-MM-dd</c> (local time), the day counts are relative to now.</summary>
public sealed record DateMatch
{
    public string? Before { get; init; }

    public string? After { get; init; }

    public double? OlderThanDays { get; init; }

    public double? NewerThanDays { get; init; }

    private const double SecondsPerDay = 86_400;

    /// <summary>Days are counted in <paramref name="timeZone"/> (the engine's; the machine's when null).</summary>
    public bool Matches(DateTimeOffset? date, DateTimeOffset now, TimeZoneInfo? timeZone = null)
    {
        if (date is not { } value)
        {
            return false;
        }
        if (Before is not null && !(ParseDay(Before, timeZone) is { } before && value < before))
        {
            return false;
        }
        if (After is not null
            && !(ParseDay(After, timeZone) is { } after && value >= after.AddSeconds(SecondsPerDay)))
        {
            return false;
        }
        var ageDays = (now - value).TotalSeconds / SecondsPerDay;
        return !(OlderThanDays is { } older && !(ageDays > older))
            && !(NewerThanDays is { } newer && !(ageDays < newer));
    }

    /// <summary>Midnight at the start of a <c>yyyy-MM-dd</c> day, or null when the text isn't a day.</summary>
    internal static DateTimeOffset? ParseDay(string text, TimeZoneInfo? timeZone = null)
    {
        if (!DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            return null;
        }
        var zone = timeZone ?? TimeZoneInfo.Local;
        var local = DateTime.SpecifyKind(day, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local))
        {
            local = local.AddHours(1);
        }
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }
}

public sealed record TagMatch
{
    public string? Has { get; init; }

    public string? Lacks { get; init; }

    public bool Matches(IReadOnlyList<string> tags)
    {
        var lowered = tags.Select(tag => tag.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        return !(Has is not null && !lowered.Contains(Has.ToLowerInvariant()))
            && !(Lacks is not null && lowered.Contains(Lacks.ToLowerInvariant()));
    }
}

/// <summary>Finder color labels, numbered as Finder stores them.</summary>
public enum ColorLabel
{
    None = 0, Gray, Green, Purple, Blue, Yellow, Red, Orange,
}

#pragma warning disable CA1716 // Not is the name of the YAML key, kept on purpose.
public abstract record Condition
{
    public sealed record All(EquatableList<Condition> Items) : Condition;

    public sealed record Any(EquatableList<Condition> Items) : Condition;

    public sealed record Not(Condition Inner) : Condition;

    public sealed record Name(TextMatch Match) : Condition;

    public sealed record FileExtension(EquatableList<string> Extensions) : Condition;

    public sealed record Kind(FileKind Value) : Condition;

    public sealed record Size(NumberMatch Match) : Condition;

    public sealed record Created(DateMatch Match) : Condition;

    public sealed record Modified(DateMatch Match) : Condition;

    public sealed record Added(DateMatch Match) : Condition;

    public sealed record AgeDays(NumberMatch Match) : Condition;

    public sealed record Tag(TagMatch Match) : Condition;

    public sealed record Color(ColorLabel Value) : Condition;

    public sealed record SourceUrl(TextMatch Match) : Condition;

    public sealed record IsFolder(bool Value) : Condition;

    /// <summary>Same content as another item in the folder that arrived earlier.</summary>
    public sealed record Duplicate(bool Value) : Condition;

    /// <summary>Text inside the file (plain text, PDF, Word, RTF…).</summary>
    public sealed record Contents(TextMatch Match) : Condition;

    /// <summary>When a photo was taken (EXIF), else when the file was created.</summary>
    public sealed record Taken(DateMatch Match) : Condition;

    /// <summary>When the file was last opened.</summary>
    public sealed record LastOpened(DateMatch Match) : Condition;

    /// <summary>Zero-byte file or folder with nothing visible inside.</summary>
    public sealed record IsEmpty(bool Value) : Condition;

    public bool IsGroup => this is All or Any or Not;
}
