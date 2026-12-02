using TidyUpMyFiles.Core.Execution;

namespace TidyUpMyFiles.Core.Tests;

public sealed class ActivityLogTests : SandboxTest
{
    private string Logs => Path.Combine(Root, "Logs");

    private ActivityStore LoggingStore() =>
        new(Path.Combine(Root, "logged.sqlite"), new ActivityLogFile(Logs));

    private string LogText()
    {
        var file = Assert.Single(Directory.GetFiles(Logs));
        var name = Path.GetFileName(file);
        Assert.True(name.StartsWith("activity-", StringComparison.Ordinal) && name.EndsWith(".log", StringComparison.Ordinal));
        return File.ReadAllText(file);
    }

    [Fact]
    public void SuccessfulStepsAndUndoAreWrittenToTheTextLog()
    {
        using var logged = LoggingStore();
        var batch = logged.BeginBatch("run now", Inbox);
        var stored = logged.Insert(new ActivityRecord
        {
            BatchId = batch, RuleName = "PDF files", Action = "move", Status = ActivityStatus.Done,
            SourcePath = @"C:\x\report.pdf", TargetPath = @"C:\x\PDF\report.pdf",
        });
        logged.SetStatus(ActivityStatus.Undone, stored.Id);

        var lines = LogText().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Contains("DONE", lines[0], StringComparison.Ordinal);
        Assert.Contains("MOVE", lines[0], StringComparison.Ordinal);
        Assert.Contains(@"report.pdf → C:\x\PDF\report.pdf", lines[0], StringComparison.Ordinal);
        Assert.Contains($"PDF files · run {batch} (run now)", lines[0], StringComparison.Ordinal);
        Assert.Contains("UNDONE", lines[1], StringComparison.Ordinal);
        Assert.EndsWith("(undo)", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public void LogFileIsUtf8WithoutBomAndLineFeeds()
    {
        using var logged = LoggingStore();
        var batch = logged.BeginBatch("watch", "x");
        logged.Insert(new ActivityRecord { BatchId = batch, RuleName = "R", Action = "move", Status = ActivityStatus.Done, SourcePath = "a", TargetPath = "b" });
        var bytes = File.ReadAllBytes(Directory.GetFiles(Logs)[0]);
        Assert.NotEqual(0xEF, bytes[0]);
        Assert.DoesNotContain((byte)'\r', bytes);
        Assert.Equal((byte)'\n', bytes[^1]);
    }

    [Fact]
    public void LineFormatPadsStatusAndActionColumns()
    {
        var record = new ActivityRecord
        {
            BatchId = 4, RuleName = "R", Action = "move", Status = ActivityStatus.Skipped,
            SourcePath = @"D:\x\a.pdf", Message = "a.pdf already exists",
        };
        Assert.Equal(@"T  SKIPPED  MOVE         D:\x\a.pdf  (a.pdf already exists)  · R · run 4 (watch)",
            ActivityLogFile.Line(record, "watch", "T"));
        Assert.Equal(@"T  FAILED   LONGERACTION12  D:\x\a.pdf  · R · run 4",
            ActivityLogFile.Line(record with { Status = ActivityStatus.Failed, Action = "longeraction12", Message = "" }, null, "T"));
    }

    [Fact]
    public void SkippedStepsExplainWhy()
    {
        using var logged = LoggingStore();
        var batch = logged.BeginBatch("watch", "/x");
        logged.Insert(new ActivityRecord
        {
            BatchId = batch, RuleName = "R", Action = "move", Status = ActivityStatus.Skipped,
            SourcePath = @"D:\x\a.pdf", Message = "a.pdf already exists",
        });
        Assert.Contains(@"SKIPPED  MOVE         D:\x\a.pdf  (a.pdf already exists)", LogText(), StringComparison.Ordinal);
    }

    [Fact]
    public void LogFileNameUsesTheMonth()
    {
        var file = new ActivityLogFile(Logs);
        Assert.Equal(Path.Combine(Logs, "activity-2026-11.log"), file.FilePathFor(new DateTime(2026, 11, 24)));
    }

    [Fact]
    public void RunSummariesCountStepsPerRun()
    {
        var first = Store.BeginBatch("run now", "/x");
        foreach (var name in new[] { "a", "b" })
        {
            Store.Insert(new ActivityRecord
            {
                BatchId = first, RuleName = "R", Action = "move", Status = ActivityStatus.Done, SourcePath = $"/x/{name}",
                Undo = new UndoInfo { Kind = UndoKind.MoveBack, OriginalPath = $"/x/{name}", CurrentPath = $"/y/{name}" },
            });
        }
        Store.Insert(new ActivityRecord { BatchId = first, RuleName = "R", Action = "trash", Status = ActivityStatus.Done, SourcePath = "/x/c" });
        Store.Insert(new ActivityRecord { BatchId = first, RuleName = "R", Action = "move", Status = ActivityStatus.Failed, SourcePath = "/x/d" });
        Store.BeginBatch("watch", "/x"); // nothing happened in this one
        var second = Store.BeginBatch("watch", "/y");
        Store.Insert(new ActivityRecord { BatchId = second, RuleName = "R", Action = "rename", Status = ActivityStatus.Skipped, SourcePath = "/y/e" });

        var runs = Store.Runs();
        Assert.Equal([second, first], runs.Select(run => run.Id));
        Assert.Equal(3, runs[1].Count(ActivityStatus.Done));
        Assert.Equal(1, runs[1].Count(ActivityStatus.Failed));
        Assert.Equal(new Dictionary<string, int> { ["move"] = 2, ["trash"] = 1 }, runs[1].ActionCounts);
        Assert.True(runs[1].CanUndo);
        Assert.False(runs[0].CanUndo);
    }

    [Fact]
    public void CsvQuotesAwkwardValues()
    {
        var record = new ActivityRecord
        {
            BatchId = 3, RuleName = "Bills, \"2026\"", Action = "move", Status = ActivityStatus.Done,
            SourcePath = "/x/a,b.pdf", TargetPath = "/y/a,b.pdf",
        };
        var csv = ActivityLogFile.Csv([record]).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("time,run,status,action,rule,from,to,message", csv[0]);
        Assert.Contains(",3,done,move,\"Bills, \"\"2026\"\"\",\"/x/a,b.pdf\",\"/y/a,b.pdf\",", csv[1], StringComparison.Ordinal);
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ,", csv[1]);
    }
}
