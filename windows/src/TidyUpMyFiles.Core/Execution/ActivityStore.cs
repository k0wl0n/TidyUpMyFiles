using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using TidyUpMyFiles.Core.Model;

namespace TidyUpMyFiles.Core.Execution;

public enum ActivityStatus
{
    Done,
    Skipped,
    Failed,
    Undone,
}

public static class ActivityStatuses
{
    /// <summary>The lowercase text stored in the database and shown in CSV (same as the macOS raw values).</summary>
    public static string RawValue(this ActivityStatus status) => status switch
    {
        ActivityStatus.Done => "done",
        ActivityStatus.Skipped => "skipped",
        ActivityStatus.Failed => "failed",
        ActivityStatus.Undone => "undone",
        _ => throw new ArgumentOutOfRangeException(nameof(status)),
    };

    public static ActivityStatus? Parse(string? raw) => raw switch
    {
        "done" => ActivityStatus.Done,
        "skipped" => ActivityStatus.Skipped,
        "failed" => ActivityStatus.Failed,
        "undone" => ActivityStatus.Undone,
        _ => null,
    };
}

public enum UndoKind
{
    /// <summary>Move <c>CurrentPath</c> back to <c>OriginalPath</c> (move, rename, trash).</summary>
    MoveBack,

    /// <summary>Send the copy at <c>CurrentPath</c> to the Recycle Bin.</summary>
    TrashCopy,

    RestoreTags,
    RestoreColor,
}

/// <summary>What is needed to reverse one step. The JSON matches the macOS app's, so either app can read the database.</summary>
public sealed record UndoInfo
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    [JsonPropertyName("kind")]
    public required UndoKind Kind { get; init; }

    [JsonPropertyName("originalPath")]
    public required string OriginalPath { get; init; }

    [JsonPropertyName("currentPath")]
    public required string CurrentPath { get; init; }

    [JsonPropertyName("previousTags")]
    [JsonConverter(typeof(TagListConverter))]
    public EquatableList<string>? PreviousTags { get; init; }

    [JsonPropertyName("previousColor")]
    public int? PreviousColor { get; init; }

    /// <summary>A file that <c>overwrite</c> displaced: it went to the Recycle Bin here and returns to <c>CurrentPath</c> on undo.</summary>
    [JsonPropertyName("displacedTrashPath")]
    public string? DisplacedTrashPath { get; init; }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>Null when the text is not valid undo data.</summary>
    public static UndoInfo? FromJson(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<UndoInfo>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

public sealed record ActivityRecord
{
    public long Id { get; init; }

    public required long BatchId { get; init; }

    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;

    public required string RuleName { get; init; }

    public required string Action { get; init; }

    public required ActivityStatus Status { get; init; }

    public required string SourcePath { get; init; }

    public string? TargetPath { get; init; }

    public string Message { get; init; } = "";

    public UndoInfo? Undo { get; init; }

    /// <summary>
    /// Done steps, and failed steps that still left something to put back (an item moved aside or to the Recycle Bin
    /// by <c>overwrite</c> or <c>rename_existing</c> before the move itself failed).
    /// </summary>
    public bool CanUndo => Status is ActivityStatus.Done or ActivityStatus.Failed && Undo is not null;
}

public sealed record ActivityQuery
{
    public string Search { get; init; } = "";

    public ActivityStatus? Status { get; init; }

    public string? Action { get; init; }

    public DateTimeOffset? Since { get; init; }

    public int Limit { get; init; } = 500;
}

/// <summary>One run (batch) of steps, summarised for the Activity screen and the run report.</summary>
public sealed record RunSummary(long Id, DateTimeOffset StartedAt, string Trigger, string Folder)
{
    public Dictionary<ActivityStatus, int> StatusCounts { get; } = [];

    /// <summary>Steps carried out (including ones undone later), by action.</summary>
    public Dictionary<string, int> ActionCounts { get; } = [];

    public int Total => StatusCounts.Values.Sum();

    public int Count(ActivityStatus status) => StatusCounts.GetValueOrDefault(status);

    /// <summary>Steps (done, or failed with something to put back) that still have undo data.</summary>
    public int UndoableCount { get; internal set; }

    public bool CanUndo => UndoableCount > 0;
}

public sealed class ActivityStoreException(string message) : Exception($"Activity database: {message}");

/// <summary>Activity log and undo data in SQLite. All access is serialized through a lock.</summary>
public sealed class ActivityStore : IDisposable
{
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS batches (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            started_at REAL NOT NULL,
            trigger TEXT NOT NULL,
            folder TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS activities (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            batch_id INTEGER NOT NULL REFERENCES batches(id),
            timestamp REAL NOT NULL,
            rule_name TEXT NOT NULL,
            action TEXT NOT NULL,
            status TEXT NOT NULL,
            source_path TEXT NOT NULL,
            target_path TEXT,
            message TEXT NOT NULL DEFAULT '',
            undo_json TEXT
        );
        CREATE INDEX IF NOT EXISTS activities_timestamp ON activities(timestamp);
        CREATE INDEX IF NOT EXISTS activities_batch ON activities(batch_id);
        """;

    private readonly Lock gate = new();
    private readonly SqliteConnection connection;
    private readonly ActivityLogFile? logFile;
    private readonly Dictionary<long, string> batchTriggers = [];

    /// <summary>With <paramref name="logFile"/>, every step is also written to a readable monthly text log.</summary>
    public ActivityStore(string filePath, ActivityLogFile? logFile = null)
    {
        this.logFile = logFile;
        var folder = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        // Pooling is off so Dispose releases the file at once.
        var builder = new SqliteConnectionStringBuilder { DataSource = filePath, Pooling = false };
        connection = new SqliteConnection(builder.ConnectionString);
        try
        {
            connection.Open();
            Execute("PRAGMA journal_mode=WAL;");
            Execute(Schema);
        }
        catch (SqliteException error)
        {
            connection.Dispose();
            throw new ActivityStoreException(error.Message);
        }
    }

    public string? LogDirectory => logFile?.Directory;

    public void Dispose() => connection.Dispose();

    // Writing

    public long BeginBatch(string trigger, string folder, DateTimeOffset? at = null)
    {
        lock (gate)
        {
            Run("INSERT INTO batches (started_at, trigger, folder) VALUES ($started, $trigger, $folder)",
                ("$started", ToUnixSeconds(at ?? DateTimeOffset.UtcNow)), ("$trigger", trigger), ("$folder", folder));
            var id = LastInsertedId();
            batchTriggers[id] = trigger;
            return id;
        }
    }

    /// <summary>Stores the record and returns it with its new id.</summary>
    public ActivityRecord Insert(ActivityRecord record)
    {
        lock (gate)
        {
            Run("""
                INSERT INTO activities (batch_id, timestamp, rule_name, action, status, source_path, target_path, message, undo_json)
                VALUES ($batch, $timestamp, $rule, $action, $status, $source, $target, $message, $undo)
                """,
                ("$batch", record.BatchId), ("$timestamp", ToUnixSeconds(record.Timestamp)), ("$rule", record.RuleName),
                ("$action", record.Action), ("$status", record.Status.RawValue()), ("$source", record.SourcePath),
                ("$target", record.TargetPath), ("$message", record.Message), ("$undo", record.Undo?.ToJson()));
            var stored = record with { Id = LastInsertedId() };
            logFile?.Write(stored, batchTriggers.GetValueOrDefault(record.BatchId));
            return stored;
        }
    }

    /// <summary>Saves the status and message of an existing record (the rest of a step never changes).</summary>
    public void Update(ActivityRecord record) => SetStatus(record.Status, record.Id, record.Message);

    public void SetStatus(ActivityStatus status, long id, string? message = null)
    {
        lock (gate)
        {
            if (message is not null)
            {
                Run("UPDATE activities SET status = $status, message = $message WHERE id = $id",
                    ("$status", status.RawValue()), ("$message", message), ("$id", id));
            }
            else
            {
                Run("UPDATE activities SET status = $status WHERE id = $id", ("$status", status.RawValue()), ("$id", id));
            }

            if (status == ActivityStatus.Undone && Select("SELECT * FROM activities WHERE id = $id", ("$id", id)).FirstOrDefault() is { } record)
            {
                logFile?.Write(record, "undo");
            }
        }
    }

    /// <summary>One summary per run (newest first): when, what started it, and how many steps of each kind.</summary>
    public IReadOnlyList<RunSummary> Runs(int limit = 200)
    {
        lock (gate)
        {
            const string Sql = "SELECT b.id, b.started_at, b.trigger, b.folder, a.status, a.action, COUNT(*), "
                + "SUM(CASE WHEN a.status IN ('done', 'failed') AND a.undo_json IS NOT NULL THEN 1 ELSE 0 END) "
                + "FROM batches b JOIN activities a ON a.batch_id = b.id "
                + "WHERE b.id IN (SELECT DISTINCT batch_id FROM activities ORDER BY batch_id DESC LIMIT $limit) "
                + "GROUP BY b.id, a.status, a.action ORDER BY b.id DESC";
            using var command = Prepare(Sql, ("$limit", (long)limit));
            using var reader = command.ExecuteReader();
            List<long> order = [];
            Dictionary<long, RunSummary> runs = [];
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                if (!runs.TryGetValue(id, out var run))
                {
                    run = new RunSummary(id, FromUnixSeconds(reader.GetDouble(1)), Text(reader, 2) ?? "", Text(reader, 3) ?? "");
                    runs[id] = run;
                    order.Add(id);
                }

                var status = ActivityStatuses.Parse(Text(reader, 4)) ?? ActivityStatus.Failed;
                var action = Text(reader, 5) ?? "";
                var count = (int)reader.GetInt64(6);
                run.UndoableCount += (int)reader.GetInt64(7);
                run.StatusCounts[status] = run.StatusCounts.GetValueOrDefault(status) + count;
                if (status is ActivityStatus.Done or ActivityStatus.Undone)
                {
                    run.ActionCounts[action] = run.ActionCounts.GetValueOrDefault(action) + count;
                }
            }

            return [.. order.Select(id => runs[id])];
        }
    }

    // Reading

    public IReadOnlyList<ActivityRecord> Query(ActivityQuery? query = null)
    {
        query ??= new ActivityQuery();
        List<string> clauses = [];
        List<(string Name, object? Value)> values = [];
        if (query.Search.Length > 0)
        {
            clauses.Add("(source_path LIKE $search OR IFNULL(target_path, '') LIKE $search OR rule_name LIKE $search OR message LIKE $search)");
            values.Add(("$search", $"%{query.Search}%"));
        }

        if (query.Status is { } status)
        {
            clauses.Add("status = $status");
            values.Add(("$status", status.RawValue()));
        }

        if (query.Action is { } action)
        {
            clauses.Add("action = $action");
            values.Add(("$action", action));
        }

        if (query.Since is { } since)
        {
            clauses.Add("timestamp >= $since");
            values.Add(("$since", ToUnixSeconds(since)));
        }

        values.Add(("$limit", (long)query.Limit));
        var whereClause = clauses.Count == 0 ? "" : "WHERE " + string.Join(" AND ", clauses);
        return Select($"SELECT * FROM activities {whereClause} ORDER BY id DESC LIMIT $limit", [.. values]);
    }

    public IReadOnlyList<ActivityRecord> RecordsInBatch(long batchId) =>
        Select("SELECT * FROM activities WHERE batch_id = $batch ORDER BY id DESC", ("$batch", batchId));

    public ActivityRecord? LastUndoable() =>
        Select("SELECT * FROM activities WHERE status IN ('done', 'failed') AND undo_json IS NOT NULL ORDER BY id DESC LIMIT 1")
            .FirstOrDefault();

    /// <summary>The most recent batch that still has something to undo.</summary>
    public long? LastUndoableBatch() => LastUndoable()?.BatchId;

    /// <summary>Files tidied (moved, copied, renamed or trashed) since <paramref name="since"/>.</summary>
    public int TidiedCount(DateTimeOffset since)
    {
        lock (gate)
        {
            using var command = Prepare("""
                SELECT COUNT(DISTINCT source_path) FROM activities
                WHERE status = 'done' AND action IN ('move', 'copy', 'rename', 'trash') AND timestamp >= $since
                """, ("$since", ToUnixSeconds(since)));
            return Convert.ToInt32(command.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture);
        }
    }

    // SQLite plumbing

    private static double ToUnixSeconds(DateTimeOffset date) => date.ToUnixTimeMilliseconds() / 1000.0;

    private static DateTimeOffset FromUnixSeconds(double seconds) => DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(seconds * 1000));

    private static string? Text(SqliteDataReader reader, int column) => reader.IsDBNull(column) ? null : reader.GetString(column);

    private void Execute(string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private SqliteCommand Prepare(string sql, params (string Name, object? Value)[] values)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    private void Run(string sql, params (string Name, object? Value)[] values)
    {
        using var command = Prepare(sql, values);
        command.ExecuteNonQuery();
    }

    private long LastInsertedId()
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT last_insert_rowid()";
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private List<ActivityRecord> Select(string sql, params (string Name, object? Value)[] values)
    {
        lock (gate)
        {
            using var command = Prepare(sql, values);
            using var reader = command.ExecuteReader();
            List<ActivityRecord> rows = [];
            while (reader.Read())
            {
                rows.Add(Row(reader));
            }

            return rows;
        }
    }

    private static ActivityRecord Row(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        BatchId = reader.GetInt64(1),
        Timestamp = FromUnixSeconds(reader.GetDouble(2)),
        RuleName = Text(reader, 3) ?? "",
        Action = Text(reader, 4) ?? "",
        Status = ActivityStatuses.Parse(Text(reader, 5)) ?? ActivityStatus.Failed,
        SourcePath = Text(reader, 6) ?? "",
        TargetPath = Text(reader, 7),
        Message = Text(reader, 8) ?? "",
        Undo = Text(reader, 9) is { } json ? UndoInfo.FromJson(json) : null,
    };
}

internal sealed class TagListConverter : JsonConverter<EquatableList<string>>
{
    public override EquatableList<string>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(JsonSerializer.Deserialize<string[]>(ref reader, options) ?? []);

    public override void Write(Utf8JsonWriter writer, EquatableList<string> value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value.ToArray(), options);
}
