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
}

/// <summary>Numeric comparison; every bound that is set must hold.</summary>
public sealed record NumberMatch
{
    public double? GreaterThan { get; init; }

    public double? AtLeast { get; init; }

    public double? LessThan { get; init; }

    public double? AtMost { get; init; }

    public double? EqualTo { get; init; }
}

/// <summary>Date test; <c>Before</c>/<c>After</c> are <c>yyyy-MM-dd</c> (local time), the day counts are relative to now.</summary>
public sealed record DateMatch
{
    public string? Before { get; init; }

    public string? After { get; init; }

    public double? OlderThanDays { get; init; }

    public double? NewerThanDays { get; init; }
}

public sealed record TagMatch
{
    public string? Has { get; init; }

    public string? Lacks { get; init; }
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
