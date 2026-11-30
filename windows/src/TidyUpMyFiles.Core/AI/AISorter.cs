using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.Core.AI;

/// <summary>What the model is told about one file. Contents are included only for folders the person opted in.</summary>
public sealed record AIFileInput
{
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    [JsonPropertyName("extension")]
    public required string Extension { get; init; }

    [JsonPropertyName("kind")]
    public required string Kind { get; init; }

    [JsonPropertyName("sizeBytes")]
    public long SizeBytes { get; init; }

    [JsonPropertyName("created")]
    public string? Created { get; init; }

    [JsonPropertyName("modified")]
    public string? Modified { get; init; }

    [JsonPropertyName("added")]
    public string? Added { get; init; }

    [JsonPropertyName("downloadedFrom")]
    public string? DownloadedFrom { get; init; }

    [JsonPropertyName("contentExcerpt")]
    public string? ContentExcerpt { get; init; }
}

public sealed record AISuggestion(
    [property: JsonPropertyName("file")] string File,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("destination")] string? Destination,
    [property: JsonPropertyName("new_name")] string? NewName);

/// <summary>A suggestion tied to a real file, ready for the preview screen.</summary>
/// <param name="Rule">A one-off rule that performs the suggestion; it runs only after the person approves.</param>
public sealed record AISuggestionItem(AISuggestion Suggestion, string File, string FolderPath, Rule Rule, EquatableList<PlannedStep> Steps)
{
    public string Id => File;

    public string Summary => string.Join(", then ", Steps.Select(step => step.Summary));
}

public sealed class AISorter(IAIProvider provider, AISettings settings, SafetyGuard? guardrail = null)
{
    internal const string SystemPrompt =
        "You help tidy a Windows PC's folders. For each file, suggest a short category, a destination folder "
        + "(an absolute path or one starting with ~/) and optionally a clearer file name that keeps the extension. "
        + "Reply with JSON only: {\"suggestions\":[{\"file\":\"<exact name>\",\"category\":\"...\",\"destination\":\"~/...\",\"new_name\":\"...\"}]}. "
        + "Leave out files you are unsure about. Never suggest paths inside AppData, Windows or Program Files folders, or app folders.";

    private const int ExcerptBytes = 2_000;

    private static readonly HashSet<string> TextExtensions =
        ["txt", "md", "csv", "json", "xml", "html", "yaml", "yml", "log", "rtf", "tex"];

    // Keeps names readable for the model instead of escaping every non-ASCII letter.
    private static readonly JsonSerializerOptions PayloadOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly SafetyGuard guardrail = guardrail ?? new SafetyGuard();

    public bool IsAllowed(WatchedFolder folder) => Contains(settings.AllowedFolders, folder);

    private bool MayReadContents(WatchedFolder folder) => Contains(settings.ReadContentsFolders, folder);

    private static bool Contains(IEnumerable<string> folders, WatchedFolder folder) =>
        folders.Any(path => PathTools.SamePath(PathTools.ExpandTilde(path), folder.FullPath));

    public IReadOnlyList<AIFileInput> Inputs(IReadOnlyList<FileFacts> facts, WatchedFolder folder)
    {
        var includeContents = MayReadContents(folder);
        return [.. facts.Select(file => new AIFileInput
        {
            Name = file.FileName,
            Extension = file.Extension,
            Kind = file.Kind.ToString().ToLowerInvariant(),
            SizeBytes = file.Size,
            Created = Day(file.Created),
            Modified = Day(file.Modified),
            Added = Day(file.Added),
            DownloadedFrom = file.SourceUrls.Count > 0 ? file.SourceUrls[0] : null,
            ContentExcerpt = includeContents && !file.IsDirectory && TextExtensions.Contains(file.Extension.ToLowerInvariant())
                ? Excerpt(file.Path)
                : null,
        })];
    }

    private static string? Day(DateTimeOffset? date) =>
        date?.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string? Excerpt(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[ExcerptBytes];
            var read = stream.Read(buffer, 0, buffer.Length);
            return Encoding.UTF8.GetString(buffer, 0, read);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static IReadOnlyList<AISuggestion> Parse(string reply)
    {
        var start = reply.IndexOf('{', StringComparison.Ordinal);
        var end = reply.LastIndexOf('}');
        if (start < 0 || end < start)
        {
            throw AIException.UnexpectedReply(reply);
        }

        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(reply[start..(end + 1)]);
            if (envelope?.Suggestions is { } suggestions && suggestions.All(item => item?.File is not null && item.Category is not null))
            {
                return suggestions;
            }
        }
        catch (JsonException)
        {
            // Falls through to the same plain error.
        }

        throw AIException.UnexpectedReply(reply);
    }

    /// <summary>Asks the model about up to <paramref name="limit"/> items in an allowed folder. Nothing is changed here.</summary>
    public async Task<IReadOnlyList<AISuggestionItem>> SuggestAsync(WatchedFolder folder, IEnumerable<string> items, int limit = 40,
        CancellationToken cancellationToken = default)
    {
        if (!IsAllowed(folder))
        {
            return [];
        }

        // Files only: moving whole folders (often your own project or destination folders) is never suggested.
        var facts = items.Select(ReadFacts).OfType<FileFacts>().Where(file => !file.IsDirectory).Take(limit).ToList();
        if (facts.Count == 0)
        {
            return [];
        }

        var payload = JsonSerializer.Serialize(new Dictionary<string, object> { ["files"] = Inputs(facts, folder) }, PayloadOptions);
        var reply = await provider.CompleteAsync(SystemPrompt, payload, cancellationToken).ConfigureAwait(false);
        return Items(Parse(reply), facts, folder);
    }

    private static FileFacts? ReadFacts(string path)
    {
        try
        {
            return FileFactsReader.Read(path, FactNeeds.None);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Plans each suggestion through the rule engine; destinations the safety guard refuses are dropped.</summary>
    public IReadOnlyList<AISuggestionItem> Items(IEnumerable<AISuggestion> suggestions, IReadOnlyList<FileFacts> facts, WatchedFolder folder)
    {
        var engine = new RuleEngine(DateTimeOffset.Now, TimeZoneInfo.Local);
        List<AISuggestionItem> result = [];
        foreach (var suggestion in suggestions)
        {
            if (facts.FirstOrDefault(candidate => candidate.FileName == suggestion.File) is not { IsDirectory: false } file)
            {
                continue;
            }

            List<RuleAction> actions = [];
            var newName = suggestion.NewName?.Trim(' ', '\t');
            if (!string.IsNullOrEmpty(newName) && newName != file.FileName)
            {
                actions.Add(new RuleAction.Rename(PathTools.SanitizeFileName(newName), ConflictPolicy.Rename));
            }

            var destination = suggestion.Destination?.Trim(' ', '\t');
            if (!string.IsNullOrEmpty(destination))
            {
                var resolved = PathTools.ResolveFolder(destination, folder.FullPath);
                if (!guardrail.IsAllowed(resolved) || PathTools.IsInside(resolved, file.Path) || PathTools.SamePath(resolved, file.Path))
                {
                    continue;
                }

                // Already where the AI suggests: nothing to move.
                if (PathTools.SamePath(resolved, Path.GetDirectoryName(file.Path) ?? "") && actions.Count == 0)
                {
                    continue;
                }

                actions.Add(new RuleAction.Move(destination, CreateFolders: true, ConflictPolicy.Rename));
            }

            if (actions.Count == 0)
            {
                continue;
            }

            var rule = new Rule($"AI: {suggestion.Category}", new Condition.Name(new TextMatch { EqualsText = file.FileName }), [.. actions],
                Mode: RuleMode.Preview);
            result.Add(new AISuggestionItem(suggestion, file.Path, folder.FullPath, rule, [.. engine.Plan(rule, file)]));
        }

        return result;
    }

    /// <summary>Turns a suggestion into a lasting rule: same extension goes to the same place. Starts in preview mode.</summary>
    public static Rule PermanentRule(AISuggestionItem item)
    {
        var extension = Path.GetExtension(item.File).TrimStart('.');
        Condition condition = extension.Length == 0
            ? new Condition.Name(new TextMatch { EqualsText = Path.GetFileName(item.File) })
            : new Condition.FileExtension([extension]);
        RuleAction[] moves = [.. item.Rule.Actions.Where(action => action.Verb == "move")];
        RuleAction[] actions = moves.Length == 0 ? [.. item.Rule.Actions] : moves;
        return new Rule(item.Suggestion.Category, condition, [.. actions], Mode: RuleMode.Preview);
    }

    private sealed class Envelope
    {
        [JsonPropertyName("suggestions")]
        public List<AISuggestion>? Suggestions { get; set; }
    }
}
