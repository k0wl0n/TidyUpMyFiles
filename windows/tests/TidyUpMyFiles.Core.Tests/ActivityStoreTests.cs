using TidyUpMyFiles.Core.Execution;

namespace TidyUpMyFiles.Core.Tests;

public sealed class ActivityStoreTests : SandboxTest
{
    private ActivityRecord Add(long batch, string action = "move", ActivityStatus status = ActivityStatus.Done,
        string source = "/x/a", string rule = "R", string message = "", UndoInfo? undo = null, DateTimeOffset? at = null) =>
        Store.Insert(new ActivityRecord
        {
            BatchId = batch, RuleName = rule, Action = action, Status = status, SourcePath = source,
            Message = message, Undo = undo, Timestamp = at ?? DateTimeOffset.UtcNow,
        });

    private static UndoInfo MoveBack(string from = "/x/a", string to = "/y/a") =>
        new() { Kind = UndoKind.MoveBack, OriginalPath = from, CurrentPath = to };

    [Fact]
    public void InsertAssignsIdsAndRoundTripsEveryField()
    {
        var batch = Store.BeginBatch("run now", "/x");
        var undo = new UndoInfo
        {
            Kind = UndoKind.RestoreTags, OriginalPath = "/x/a", CurrentPath = "/x/a",
            PreviousTags = ["red", "work"], PreviousColor = 3, DisplacedTrashPath = "/trash/a",
        };
        var stored = Store.Insert(new ActivityRecord
        {
            BatchId = batch, RuleName = "R", Action = "tag", Status = ActivityStatus.Done, SourcePath = "/x/a",
            TargetPath = "/y/a", Message = "ok", Undo = undo, Timestamp = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000),
        });
        Assert.True(stored.Id > 0);
        var read = Assert.Single(Store.Query());
        Assert.Equal(stored, read);
        Assert.True(read.CanUndo);
    }

    [Fact]
    public void UndoJsonUsesTheSwiftKeysAndKindNames()
    {
        Assert.Equal("{\"kind\":\"moveBack\",\"originalPath\":\"/a\",\"currentPath\":\"/b\"}", MoveBack("/a", "/b").ToJson().Replace("\\/", "/", StringComparison.Ordinal));
        var swiftJson = "{\"kind\":\"trashCopy\",\"originalPath\":\"/a\",\"currentPath\":\"/b\",\"previousColor\":2,\"previousTags\":[\"x\"],\"displacedTrashPath\":\"/t\"}";
        var parsed = UndoInfo.FromJson(swiftJson);
        Assert.Equal(new UndoInfo
        {
            Kind = UndoKind.TrashCopy, OriginalPath = "/a", CurrentPath = "/b", PreviousColor = 2,
            PreviousTags = ["x"], DisplacedTrashPath = "/t",
        }, parsed);
        Assert.Null(UndoInfo.FromJson("not json"));
    }

    [Fact]
    public void CanUndoNeedsDoneOrFailedAndUndoData()
    {
        var batch = Store.BeginBatch("t", "/x");
        Assert.True(Add(batch, undo: MoveBack()).CanUndo);
        Assert.False(Add(batch).CanUndo);
        Assert.False(Add(batch, status: ActivityStatus.Undone, undo: MoveBack()).CanUndo);
        Assert.False(Add(batch, status: ActivityStatus.Skipped, undo: MoveBack()).CanUndo);
        Assert.True(Add(batch, status: ActivityStatus.Failed, undo: MoveBack()).CanUndo, "a failed step can leave a displaced item to put back");
        Assert.False(Add(batch, status: ActivityStatus.Failed).CanUndo);
    }

    [Fact]
    public void RunCanUndoWhenAnyStepHasUndoData()
    {
        var onlyFailedWithUndo = Store.BeginBatch("t", "/x");
        Add(onlyFailedWithUndo, status: ActivityStatus.Failed, undo: MoveBack());
        Add(onlyFailedWithUndo, status: ActivityStatus.Skipped);
        var nothingToPutBack = Store.BeginBatch("t", "/x");
        Add(nothingToPutBack);
        Add(nothingToPutBack, status: ActivityStatus.Undone, undo: MoveBack());

        var runs = Store.Runs().ToDictionary(run => run.Id);

        Assert.True(runs[onlyFailedWithUndo].CanUndo, "a failed step with undo data can be put back");
        Assert.False(runs[nothingToPutBack].CanUndo);
    }

    [Fact]
    public void QueryFiltersBySearchStatusActionAndSince()
    {
        var batch = Store.BeginBatch("t", "/x");
        var old = DateTimeOffset.UtcNow.AddDays(-3);
        Add(batch, source: "/x/invoice.pdf", rule: "Bills", at: old);
        Add(batch, action: "trash", source: "/x/photo.jpg");
        Add(batch, status: ActivityStatus.Failed, source: "/x/c.txt", message: "locked");

        Assert.Single(Store.Query(new ActivityQuery { Search = "invoice" }));
        Assert.Single(Store.Query(new ActivityQuery { Search = "bills" }));
        Assert.Single(Store.Query(new ActivityQuery { Search = "locked" }));
        Assert.Single(Store.Query(new ActivityQuery { Status = ActivityStatus.Failed }));
        Assert.Single(Store.Query(new ActivityQuery { Action = "trash" }));
        Assert.Equal(2, Store.Query(new ActivityQuery { Since = DateTimeOffset.UtcNow.AddDays(-1) }).Count);
        Assert.Equal(2, Store.Query(new ActivityQuery { Limit = 2 }).Count);
        Assert.Equal("/x/c.txt", Store.Query()[0].SourcePath);
    }

    [Fact]
    public void RecordsInBatchAreNewestFirst()
    {
        var first = Store.BeginBatch("t", "/x");
        var second = Store.BeginBatch("t", "/x");
        Add(first, source: "/1");
        Add(first, source: "/2");
        Add(second, source: "/3");
        Assert.Equal(["/2", "/1"], Store.RecordsInBatch(first).Select(record => record.SourcePath));
    }

    [Fact]
    public void LastUndoableSkipsUndoneAndRecordsWithoutUndoData()
    {
        var first = Store.BeginBatch("t", "/x");
        var second = Store.BeginBatch("t", "/x");
        Assert.Null(Store.LastUndoable());
        Assert.Null(Store.LastUndoableBatch());
        var kept = Add(first, undo: MoveBack());
        var undone = Add(second, undo: MoveBack());
        Add(second);
        Assert.Equal(undone.Id, Store.LastUndoable()?.Id);
        Assert.Equal(second, Store.LastUndoableBatch());

        Store.SetStatus(ActivityStatus.Undone, undone.Id, "undone by hand");
        Assert.Equal(kept.Id, Store.LastUndoable()?.Id);
        Assert.Equal(first, Store.LastUndoableBatch());
        var reread = Store.Query(new ActivityQuery { Status = ActivityStatus.Undone }).Single();
        Assert.Equal("undone by hand", reread.Message);
    }

    [Fact]
    public void UpdateWritesStatusAndMessage()
    {
        var batch = Store.BeginBatch("t", "/x");
        var stored = Add(batch, message: "first");
        Store.Update(stored with { Status = ActivityStatus.Failed, Message = "second" });
        var read = Assert.Single(Store.Query());
        Assert.Equal(ActivityStatus.Failed, read.Status);
        Assert.Equal("second", read.Message);
    }

    [Fact]
    public void TidiedCountCountsDistinctSourcesOfDoneFileActions()
    {
        var batch = Store.BeginBatch("t", "/x");
        Add(batch, source: "/x/a");
        Add(batch, action: "copy", source: "/x/a");
        Add(batch, action: "rename", source: "/x/b");
        Add(batch, action: "tag", source: "/x/c");
        Add(batch, status: ActivityStatus.Failed, source: "/x/d");
        Add(batch, source: "/x/old", at: DateTimeOffset.UtcNow.AddDays(-2));
        Assert.Equal(2, Store.TidiedCount(DateTimeOffset.UtcNow.AddDays(-1)));
    }

    [Fact]
    public void DatabaseSurvivesReopeningAndSharesTheSchema()
    {
        var path = Path.Combine(Root, "reopen", "activity.sqlite");
        using (var first = new ActivityStore(path))
        {
            var batch = first.BeginBatch("t", "/x");
            first.Insert(new ActivityRecord { BatchId = batch, RuleName = "R", Action = "move", Status = ActivityStatus.Done, SourcePath = "/x/a" });
        }
        using var second = new ActivityStore(path);
        Assert.Single(second.Query());
        Assert.Null(second.LogDirectory);
    }

    [Fact]
    public void ConcurrentWritersDoNotLoseRecords()
    {
        var batch = Store.BeginBatch("t", "/x");
        Parallel.For(0, 40, index => Add(batch, source: $"/x/{index}"));
        Assert.Equal(40, Store.Query(new ActivityQuery { Limit = 100 }).Count);
    }
}
