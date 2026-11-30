using System.Globalization;
using System.Text;
using TidyUpMyFiles.Core.Engine;

namespace TidyUpMyFiles.Core.Execution;

/// <summary>
/// Appends one readable line per step to a monthly file, e.g. <c>activity-2026-11.log</c>:
/// <c>2026-11-24 13:05:12  DONE     MOVE         ~\Downloads\a.pdf → ~\Documents\PDF\a.pdf  · PDF files · run 12 (run now)</c>.
/// Files are UTF-8 without a byte order mark and use <c>\n</c>, like the macOS app's.
/// </summary>
public sealed class ActivityLogFile(string directory)
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Lock gate = new();

    public string Directory { get; } = directory;

    public string FilePathFor(DateTime date) =>
        Path.Combine(Directory, $"activity-{date.ToString("yyyy-MM", CultureInfo.InvariantCulture)}.log");

    public static string Line(ActivityRecord record, string? trigger, string time)
    {
        static string Pad(string text, int width) => text.Length >= width ? text + " " : text.PadRight(width);

        var line = $"{time}  {Pad(record.Status.RawValue().ToUpperInvariant(), 8)} {Pad(record.Action.ToUpperInvariant(), 12)} {RuleEngine.Abbreviate(record.SourcePath)}";
        if (record.TargetPath is { } target)
        {
            line += $" → {RuleEngine.Abbreviate(target)}";
        }

        if (record.Message.Length > 0 && record.Status != ActivityStatus.Done)
        {
            line += $"  ({record.Message})";
        }

        line += $"  · {record.RuleName} · run {record.BatchId}";
        if (!string.IsNullOrEmpty(trigger))
        {
            line += $" ({trigger})";
        }

        return line;
    }

    public void Write(ActivityRecord record, string? trigger)
    {
        var now = DateTime.Now;
        var text = Line(record, trigger, now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)) + "\n";
        lock (gate)
        {
            try
            {
                System.IO.Directory.CreateDirectory(Directory);
                File.AppendAllText(FilePathFor(now), text, Utf8NoBom);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // The database stays the record of truth; a log file that can't be written is skipped.
            }
        }
    }

    /// <summary>Records as CSV (time, run, status, action, rule, from, to, message) for spreadsheets.</summary>
    public static string Csv(IEnumerable<ActivityRecord> records)
    {
        static string Field(string value) =>
            value.AsSpan().IndexOfAny(",\"\n") < 0 ? value : "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

        StringBuilder builder = new();
        builder.Append("time,run,status,action,rule,from,to,message\n");
        foreach (var record in records)
        {
            string[] fields =
            [
                record.Timestamp.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                record.BatchId.ToString(CultureInfo.InvariantCulture),
                record.Status.RawValue(),
                record.Action,
                record.RuleName,
                record.SourcePath,
                record.TargetPath ?? "",
                record.Message,
            ];
            builder.Append(string.Join(',', fields.Select(Field))).Append('\n');
        }

        return builder.ToString();
    }
}
