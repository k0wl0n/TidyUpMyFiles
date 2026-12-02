using TidyUpMyFiles.Core.Model;
using YamlDotNet.RepresentationModel;

namespace TidyUpMyFiles.Core.Storage;

public sealed record SmartTrashSettings
{
    public bool Enabled { get; init; }

    public double OlderThanDays { get; init; } = 30;

    /// <summary>When set, the oldest items also go once the Trash is bigger than this.</summary>
    public double? MaxSizeGB { get; init; }

    /// <summary>The person has seen the first summary and agreed to automatic emptying.</summary>
    public bool Confirmed { get; init; }
}

public enum AIProviderKind
{
    Ollama, OpenAI, Anthropic, Gemini,
}

public static class AIProviderKinds
{
    public static string DisplayName(this AIProviderKind kind) => kind switch
    {
        AIProviderKind.Ollama => "Ollama (local)",
        AIProviderKind.OpenAI => "OpenAI-compatible",
        AIProviderKind.Anthropic => "Anthropic",
        AIProviderKind.Gemini => "Google Gemini",
        _ => kind.ToString(),
    };

    public static bool IsLocal(this AIProviderKind kind) => kind == AIProviderKind.Ollama;

    public static string DefaultEndpoint(this AIProviderKind kind) => kind switch
    {
        AIProviderKind.Ollama => "http://localhost:11434",
        AIProviderKind.OpenAI => "https://api.openai.com/v1",
        AIProviderKind.Anthropic => "https://api.anthropic.com",
        AIProviderKind.Gemini => "https://generativelanguage.googleapis.com",
        _ => "",
    };

    public static string DefaultModel(this AIProviderKind kind) => kind switch
    {
        AIProviderKind.Ollama => "llama3.2",
        AIProviderKind.OpenAI => "gpt-4o-mini",
        AIProviderKind.Anthropic => "claude-haiku-5-5",
        AIProviderKind.Gemini => "gemini-2.5-flash",
        _ => "",
    };
}

public sealed record AISettings
{
    public bool Enabled { get; init; }

    public AIProviderKind Provider { get; init; } = AIProviderKind.Ollama;

    public string Endpoint { get; init; } = AIProviderKind.Ollama.DefaultEndpoint();

    public string Model { get; init; } = AIProviderKind.Ollama.DefaultModel();

    /// <summary>Only these folders may be analysed.</summary>
    public EquatableList<string> AllowedFolders { get; init; } = EquatableList.Empty<string>();

    /// <summary>Folders whose file contents (first few KB of text) may be sent; otherwise only names and metadata.</summary>
    public EquatableList<string> ReadContentsFolders { get; init; } = EquatableList.Empty<string>();
}

public sealed record AppSettings
{
    public bool Paused { get; init; }

    public bool AllowShellScripts { get; init; }

    /// <summary>Kept so settings from the Mac load unchanged; Windows never runs Shortcuts.</summary>
    public bool AllowShortcuts { get; init; }

    public double StableSeconds { get; init; } = 2;

    /// <summary>Folders are re-checked this often so age-based rules fire without a file event.</summary>
    public double RescanMinutes { get; init; } = 15;

    /// <summary>A notification after the watcher or a scheduled check tidies something.</summary>
    public bool NotifyAfterBackgroundRuns { get; init; } = true;

    public SmartTrashSettings SmartTrash { get; init; } = new();

    public AISettings Ai { get; init; } = new();
}

/// <summary>Reads and writes settings.yaml. The file format is shared with the Mac app.</summary>
public static class SettingsYaml
{
    public static AppSettings Decode(string text) =>
        YamlDocuments.ParseRoot(text) is { } root ? ReadSettings(YamlValues.AsMap(root)) : new AppSettings();

    public static string Encode(AppSettings settings) => YamlDocuments.Emit(WriteSettings(settings));

    private static AppSettings ReadSettings(YamlMap map)
    {
        var defaults = new AppSettings();
        return new AppSettings
        {
            Paused = Flag(map, "paused", defaults.Paused),
            AllowShellScripts = Flag(map, "allow_shell_scripts", defaults.AllowShellScripts),
            AllowShortcuts = Flag(map, "allow_shortcuts", defaults.AllowShortcuts),
            StableSeconds = Number(map, "stable_seconds") ?? defaults.StableSeconds,
            RescanMinutes = Number(map, "rescan_minutes") ?? defaults.RescanMinutes,
            NotifyAfterBackgroundRuns = Flag(map, "notify_after_background_runs", defaults.NotifyAfterBackgroundRuns),
            SmartTrash = map.Optional("smart_trash") is { } smartTrash ? ReadSmartTrash(YamlValues.AsMap(smartTrash)) : defaults.SmartTrash,
            Ai = map.Optional("ai") is { } ai ? ReadAi(YamlValues.AsMap(ai)) : defaults.Ai,
        };
    }

    private static YamlMappingNode WriteSettings(AppSettings settings)
    {
        var map = YamlNodes.Map();
        map.Add("paused", YamlNodes.Flag(settings.Paused));
        map.Add("allow_shell_scripts", YamlNodes.Flag(settings.AllowShellScripts));
        map.Add("allow_shortcuts", YamlNodes.Flag(settings.AllowShortcuts));
        map.Add("stable_seconds", YamlNodes.Number(settings.StableSeconds));
        map.Add("rescan_minutes", YamlNodes.Number(settings.RescanMinutes));
        map.Add("notify_after_background_runs", YamlNodes.Flag(settings.NotifyAfterBackgroundRuns));
        map.Add("smart_trash", WriteSmartTrash(settings.SmartTrash));
        map.Add("ai", WriteAi(settings.Ai));
        return map;
    }

    private static SmartTrashSettings ReadSmartTrash(YamlMap map)
    {
        var defaults = new SmartTrashSettings();
        return new SmartTrashSettings
        {
            Enabled = Flag(map, "enabled", defaults.Enabled),
            OlderThanDays = Number(map, "older_than_days") ?? defaults.OlderThanDays,
            MaxSizeGB = Number(map, "max_size_gb"),
            Confirmed = Flag(map, "confirmed", defaults.Confirmed),
        };
    }

    private static YamlMappingNode WriteSmartTrash(SmartTrashSettings settings)
    {
        var map = YamlNodes.Map();
        map.Add("enabled", YamlNodes.Flag(settings.Enabled));
        map.Add("older_than_days", YamlNodes.Number(settings.OlderThanDays));
        if (settings.MaxSizeGB is { } maxSize)
        {
            map.Add("max_size_gb", YamlNodes.Number(maxSize));
        }
        map.Add("confirmed", YamlNodes.Flag(settings.Confirmed));
        return map;
    }

    private static AISettings ReadAi(YamlMap map)
    {
        var provider = map.Optional("provider") is { } kind ? YamlValues.AsEnum<AIProviderKind>(kind) : AIProviderKind.Ollama;
        return new AISettings
        {
            Enabled = Flag(map, "enabled", false),
            Provider = provider,
            Endpoint = map.Optional("endpoint") is { } endpoint ? YamlValues.AsString(endpoint) : provider.DefaultEndpoint(),
            Model = map.Optional("model") is { } model ? YamlValues.AsString(model) : provider.DefaultModel(),
            AllowedFolders = Strings(map, "allowed_folders"),
            ReadContentsFolders = Strings(map, "read_contents_folders"),
        };
    }

    private static YamlMappingNode WriteAi(AISettings settings)
    {
        var map = YamlNodes.Map();
        map.Add("enabled", YamlNodes.Flag(settings.Enabled));
        map.Add("provider", YamlNodes.Text(YamlNames.ToYaml(settings.Provider)));
        map.Add("endpoint", YamlNodes.Text(settings.Endpoint));
        map.Add("model", YamlNodes.Text(settings.Model));
        map.Add("allowed_folders", YamlNodes.TextList(settings.AllowedFolders));
        map.Add("read_contents_folders", YamlNodes.TextList(settings.ReadContentsFolders));
        return map;
    }

    private static bool Flag(YamlMap map, string key, bool fallback) =>
        map.Optional(key) is { } node ? YamlValues.AsBool(node) : fallback;

    private static double? Number(YamlMap map, string key) =>
        map.Optional(key) is { } node ? YamlValues.AsDouble(node) : null;

    private static EquatableList<string> Strings(YamlMap map, string key) =>
        map.Optional(key) is { } node ? YamlValues.AsList(node, YamlValues.AsString) : EquatableList.Empty<string>();
}
