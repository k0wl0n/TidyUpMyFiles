using System.IO;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;

namespace TidyUpMyFiles.App;

/// <summary>What a finished run did, in words: shown as a card, in a notification, and linked to Activity.</summary>
public sealed class RunReport
{
    private static readonly string[] SummaryOrder =
        ["move", "copy", "rename", "archive", "extract", "alias", "trash", "add_tags", "remove_tags", "set_color", "open", "shortcut", "shell"];

    private RunReport(string title, bool cancelled, IReadOnlyList<long> batchIds, IReadOnlyList<ActivityRecord> records)
    {
        Title = title;
        Cancelled = cancelled;
        BatchIds = batchIds;
        Done = [.. records.Where(record => record.Status == ActivityStatus.Done)];
        Skipped = records.Count(record => record.Status == ActivityStatus.Skipped);
        Failed = records.Count(record => record.Status == ActivityStatus.Failed);
    }

    public Guid Id { get; } = Guid.NewGuid();

    public string Title { get; }

    public DateTimeOffset FinishedAt { get; } = DateTimeOffset.Now;

    public bool Cancelled { get; }

    public IReadOnlyList<long> BatchIds { get; }

    public IReadOnlyList<ActivityRecord> Done { get; }

    public int Skipped { get; }

    public int Failed { get; }

    /// <summary>Null when nothing was carried out, skipped or failed (nothing worth reporting).</summary>
    public static RunReport? From(IEnumerable<ProcessResult> results, string title, bool cancelled)
    {
        var list = results.ToList();
        var records = list.SelectMany(result => result.Records).ToList();
        if (records.Count == 0)
        {
            return null;
        }

        return new RunReport(title, cancelled, [.. list.Select(result => result.BatchId).OfType<long>()], records);
    }

    /// <summary>A report rebuilt from logged steps (used to show the latest run).</summary>
    public static RunReport? FromRecords(IReadOnlyList<ActivityRecord> records, IReadOnlyList<long> batchIds, string title) =>
        records.Count == 0 ? null : new RunReport(title, cancelled: false, batchIds, records);

    /// <summary>"12 moved · 1 to Recycle Bin · 2 renamed"</summary>
    public string Summary
    {
        get
        {
            var counts = Done.GroupBy(record => record.Action).ToDictionary(group => group.Key, group => group.Count());
            var parts = SummaryOrder.Where(counts.ContainsKey).Select(action => $"{counts[action]} {PastTense(action)}").ToList();
            if (Skipped > 0)
            {
                parts.Add($"{Skipped} skipped");
            }

            if (Failed > 0)
            {
                parts.Add($"{Failed} failed");
            }

            return parts.Count == 0 ? "Nothing changed" : string.Join(" · ", parts);
        }
    }

    /// <summary>The first few moves, as "a.pdf → ~\Documents\PDF".</summary>
    public IReadOnlyList<string> Examples =>
    [
        .. Done.Take(3).Select(record =>
        {
            var name = Path.GetFileName(record.SourcePath);
            return record.TargetPath is { } target
                ? $"{name} → {RuleEngine.Abbreviate(Path.GetDirectoryName(target) ?? target)}"
                : $"{name} → {PastTense(record.Action)}";
        }),
    ];

    /// <summary>Title and text of the notification after a background run.</summary>
    public (string Title, string Body) NotificationText()
    {
        var more = Done.Count > 3 ? $"\n…and {Done.Count - 3} more" : "";
        return ($"TidyUpMyFiles: {Summary}", string.Join("\n", Examples) + more);
    }

    public static string PastTense(string action) => action switch
    {
        "move" => "moved",
        "copy" => "copied",
        "rename" => "renamed",
        "archive" => "zipped",
        "extract" => "extracted",
        "alias" => "shortcuts made",
        "shortcut" => "Shortcuts run",
        "trash" => "to Recycle Bin",
        "add_tags" or "remove_tags" => "tagged",
        "set_color" => "labelled",
        "open" => "opened",
        "shell" => "scripts run",
        "empty_trash" => "removed from Recycle Bin",
        _ => action,
    };
}
