using System.Globalization;
using TidyUpMyFiles.Core.Model;

namespace TidyUpMyFiles.App.ViewModels;

/// <summary>The inputs for one condition or action. Edits tell the host; a field with <see cref="Error"/> is not saved.</summary>
public abstract class FieldsModel(IEditorHost host) : ObservableObject
{
    private string? error;

    protected IEditorHost Host { get; } = host;

    /// <summary>Why the current input can't be used; the last good value is kept until it is fixed.</summary>
    public string? Error
    {
        get => error;
        protected set => Set(ref error, value);
    }

    /// <summary>Sets a field and, when it changed, tells the host.</summary>
    protected void Edit<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string name = "")
    {
        if (Set(ref field, value, name))
        {
            Host.Changed();
        }
    }

    protected static string FormatNumber(double value) => value.ToString("0.###", CultureInfo.CurrentCulture);

    protected static double? ParseNumber(string text) =>
        (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var number)
         || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number))
        && double.IsFinite(number) && number >= 0
            ? number
            : null;

    protected const string NumberError = "Type a number, like 10.";

    public static IReadOnlyList<Choice<bool>> YesNo { get; } = [new(true, "yes"), new(false, "no")];

    public static IReadOnlyList<Choice<ColorLabel>> ColorLabels { get; } =
        [.. Enum.GetValues<ColorLabel>().Select(label => new Choice<ColorLabel>(label, label.ToString()))];

    public static IReadOnlyList<Choice<ConflictPolicy>> ConflictPolicies { get; } =
    [
        new(ConflictPolicy.Rename, "Add a number to the new file"),
        new(ConflictPolicy.RenameExisting, "Rename the existing file"),
        new(ConflictPolicy.Skip, "Skip"),
        new(ConflictPolicy.Overwrite, "Old file to Recycle Bin, then replace (needs permission)"),
    ];

    public const string ConflictHelp =
        "What happens when a file with the same name is already there. Nothing is ever deleted for good.";

    public const string TokenHint =
        "Tokens: {name} {ext} {kind} {counter} {date:yyyy-MM-dd} {added.year} {added.month} {created:…} {modified:…}";
}

public enum TextOperator
{
    Contains, StartsWith, EndsWith, EqualsText, Regex, Glob,
}

/// <summary>Name, "Downloaded from" and "Contents": how to compare, and the text.</summary>
public sealed class TextFieldsModel : FieldsModel
{
    private readonly bool caseSensitive;
    private TextOperator textOperator;
    private string value;

    public TextFieldsModel(TextMatch match, IEditorHost host)
        : base(host)
    {
        ArgumentNullException.ThrowIfNull(match);
        caseSensitive = match.CaseSensitive;
        (textOperator, value) = match switch
        {
            { StartsWith: { } text } => (TextOperator.StartsWith, text),
            { EndsWith: { } text } => (TextOperator.EndsWith, text),
            { EqualsText: { } text } => (TextOperator.EqualsText, text),
            { Regex: { } text } => (TextOperator.Regex, text),
            { Glob: { } text } => (TextOperator.Glob, text),
            _ => (TextOperator.Contains, match.Contains ?? ""),
        };
    }

    public static IReadOnlyList<Choice<TextOperator>> Operators { get; } =
    [
        new(TextOperator.Contains, "contains"),
        new(TextOperator.StartsWith, "starts with"),
        new(TextOperator.EndsWith, "ends with"),
        new(TextOperator.EqualsText, "is"),
        new(TextOperator.Regex, "matches regex"),
        new(TextOperator.Glob, "matches pattern (*, ?)"),
    ];

    public TextOperator Operator
    {
        get => textOperator;
        set => Edit(ref textOperator, value);
    }

    public string Value
    {
        get => value;
        set => Edit(ref this.value, value ?? "");
    }

    public TextMatch Match => textOperator switch
    {
        TextOperator.StartsWith => new TextMatch { StartsWith = value, CaseSensitive = caseSensitive },
        TextOperator.EndsWith => new TextMatch { EndsWith = value, CaseSensitive = caseSensitive },
        TextOperator.EqualsText => new TextMatch { EqualsText = value, CaseSensitive = caseSensitive },
        TextOperator.Regex => new TextMatch { Regex = value, CaseSensitive = caseSensitive },
        TextOperator.Glob => new TextMatch { Glob = value, CaseSensitive = caseSensitive },
        _ => new TextMatch { Contains = value, CaseSensitive = caseSensitive },
    };
}

/// <summary>A comma-separated list (extensions, tags).</summary>
public sealed class ListFieldsModel(IEnumerable<string> items, string placeholder, string accessibleName, IEditorHost host)
    : FieldsModel(host)
{
    private string text = string.Join(", ", items);

    public string Placeholder { get; } = placeholder;

    public string AccessibleName { get; } = accessibleName;

    public string Text
    {
        get => text;
        set => Edit(ref text, value ?? "");
    }

    public EquatableList<string> Items =>
        [.. text.Split(',').Select(item => item.Trim()).Where(item => item.Length > 0)];
}

public sealed class KindFieldsModel(FileKind kind, IEditorHost host) : FieldsModel(host)
{
    private FileKind kind = kind;

    public static IReadOnlyList<Choice<FileKind>> Kinds { get; } =
        [.. Enum.GetValues<FileKind>().Select(kind => new Choice<FileKind>(kind, kind.Title()))];

    public FileKind Kind
    {
        get => kind;
        set => Edit(ref this.kind, value);
    }
}

/// <summary>Larger or smaller than an amount in KB, MB or GB (stored in bytes).</summary>
public sealed class SizeFieldsModel : FieldsModel
{
    private static readonly double[] UnitSizes = [1e3, 1e6, 1e9];
    private bool isGreater;
    private string amountText;
    private double amount;
    private double unit;

    public SizeFieldsModel(NumberMatch match, IEditorHost host)
        : base(host)
    {
        ArgumentNullException.ThrowIfNull(match);
        isGreater = match.LessThan is null;
        var bytes = match.GreaterThan ?? match.LessThan ?? 0;
        unit = UnitSizes.LastOrDefault(size => bytes >= size, 1e3);
        amount = bytes / unit;
        amountText = FormatNumber(amount);
    }

    public static IReadOnlyList<Choice<bool>> Comparisons { get; } = [new(true, "larger than"), new(false, "smaller than")];

    public static IReadOnlyList<Choice<double>> Units { get; } = [new(1e3, "KB"), new(1e6, "MB"), new(1e9, "GB")];

    public bool IsGreater
    {
        get => isGreater;
        set => Edit(ref isGreater, value);
    }

    public string AmountText
    {
        get => amountText;
        set
        {
            if (!Set(ref amountText, value ?? ""))
            {
                return;
            }

            var parsed = ParseNumber(amountText);
            Error = parsed is null ? NumberError : null;
            if (parsed is { } number)
            {
                amount = number;
            }

            Host.Changed();
        }
    }

    /// <summary>Changing the unit keeps the number: 10 MB becomes 10 GB.</summary>
    public double Unit
    {
        get => unit;
        set => Edit(ref unit, value);
    }

    public NumberMatch Match => isGreater ? new NumberMatch { GreaterThan = amount * unit } : new NumberMatch { LessThan = amount * unit };
}

/// <summary>More or less than a number of days.</summary>
public sealed class NumberFieldsModel : FieldsModel
{
    private bool isGreater;
    private string amountText;
    private double amount;

    public NumberFieldsModel(NumberMatch match, string unitLabel, IEditorHost host)
        : base(host)
    {
        ArgumentNullException.ThrowIfNull(match);
        UnitLabel = unitLabel;
        isGreater = match.LessThan is null;
        amount = match.GreaterThan ?? match.LessThan ?? match.AtLeast ?? match.AtMost ?? 0;
        amountText = FormatNumber(amount);
    }

    public static IReadOnlyList<Choice<bool>> Comparisons { get; } = [new(true, "more than"), new(false, "less than")];

    public string UnitLabel { get; }

    public string AmountName => $"Amount in {UnitLabel}";

    public bool IsGreater
    {
        get => isGreater;
        set => Edit(ref isGreater, value);
    }

    public string AmountText
    {
        get => amountText;
        set
        {
            if (!Set(ref amountText, value ?? ""))
            {
                return;
            }

            var parsed = ParseNumber(amountText);
            Error = parsed is null ? NumberError : null;
            if (parsed is { } number)
            {
                amount = number;
            }

            Host.Changed();
        }
    }

    public NumberMatch Match => isGreater ? new NumberMatch { GreaterThan = amount } : new NumberMatch { LessThan = amount };
}

public enum DateOperator
{
    OlderThan, NewerThan, Before, After,
}

/// <summary>A day count ("more than 7 days ago") or a calendar day ("before 2026-01-31").</summary>
public sealed class DateFieldsModel : FieldsModel
{
    private const string DayFormat = "yyyy-MM-dd";
    private DateOperator dateOperator;
    private string daysText;
    private double days;
    private DateTime? day;

    public DateFieldsModel(DateMatch match, IEditorHost host)
        : base(host)
    {
        ArgumentNullException.ThrowIfNull(match);
        dateOperator = match switch
        {
            { NewerThanDays: not null } => DateOperator.NewerThan,
            { Before: not null } => DateOperator.Before,
            { After: not null } => DateOperator.After,
            _ => DateOperator.OlderThan,
        };
        days = match.OlderThanDays ?? match.NewerThanDays ?? 0;
        daysText = FormatNumber(days);
        day = DateTime.TryParseExact(match.Before ?? match.After, DayFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed
            : DateTime.Today;
    }

    public static IReadOnlyList<Choice<DateOperator>> Operators { get; } =
    [
        new(DateOperator.OlderThan, "is more than N days ago"),
        new(DateOperator.NewerThan, "is within the last N days"),
        new(DateOperator.Before, "is before"),
        new(DateOperator.After, "is after"),
    ];

    /// <summary>Switching starts again from 7 days or today, as on the Mac.</summary>
    public DateOperator Operator
    {
        get => dateOperator;
        set
        {
            if (!Set(ref dateOperator, value))
            {
                return;
            }

            days = 7;
            daysText = FormatNumber(days);
            day = DateTime.Today;
            Error = null;
            OnChanged(nameof(DaysText));
            OnChanged(nameof(Day));
            OnChanged(nameof(ShowsDays));
            OnChanged(nameof(ShowsDay));
            Host.Changed();
        }
    }

    public bool ShowsDays => dateOperator is DateOperator.OlderThan or DateOperator.NewerThan;

    public bool ShowsDay => !ShowsDays;

    public string DaysText
    {
        get => daysText;
        set
        {
            if (!Set(ref daysText, value ?? ""))
            {
                return;
            }

            var parsed = ParseNumber(daysText);
            Error = parsed is null ? NumberError : null;
            if (parsed is { } number)
            {
                days = number;
            }

            Host.Changed();
        }
    }

    public DateTime? Day
    {
        get => day;
        set
        {
            if (!Set(ref day, value))
            {
                return;
            }

            Error = value is null ? "Pick a day." : null;
            Host.Changed();
        }
    }

    public DateMatch Match
    {
        get
        {
            var text = (day ?? DateTime.Today).ToString(DayFormat, CultureInfo.InvariantCulture);
            return dateOperator switch
            {
                DateOperator.NewerThan => new DateMatch { NewerThanDays = days },
                DateOperator.Before => new DateMatch { Before = text },
                DateOperator.After => new DateMatch { After = text },
                _ => new DateMatch { OlderThanDays = days },
            };
        }
    }
}

public sealed class TagFieldsModel(TagMatch match, IEditorHost host) : FieldsModel(host)
{
    private bool has = match?.Lacks is null;
    private string tag = match?.Has ?? match?.Lacks ?? "";

    public static IReadOnlyList<Choice<bool>> Comparisons { get; } = [new(true, "has"), new(false, "doesn't have")];

    public bool Has
    {
        get => has;
        set => Edit(ref has, value);
    }

    public string Tag
    {
        get => tag;
        set => Edit(ref tag, value ?? "");
    }

    public TagMatch Match => has ? new TagMatch { Has = tag } : new TagMatch { Lacks = tag };
}

/// <summary>Colour labels have no Explorer equivalent; the app keeps them next to the file and shows them itself.</summary>
public sealed class ColorFieldsModel(ColorLabel label, IEditorHost host) : FieldsModel(host)
{
    private ColorLabel label = label;

    public ColorLabel Label
    {
        get => label;
        set => Edit(ref this.label, value);
    }

    public string Note { get; } = "Only TidyUpMyFiles sees this colour.";
}

/// <summary>A yes/no question such as "Is a folder".</summary>
public sealed class FlagFieldsModel(bool value, IReadOnlyList<Choice<bool>> choices, IEditorHost host) : FieldsModel(host)
{
    private bool value = value;

    public IReadOnlyList<Choice<bool>> Choices { get; } = choices;

    public bool Value
    {
        get => value;
        set => Edit(ref this.value, value);
    }
}
