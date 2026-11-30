using TidyUpMyFiles.Core.Model;

namespace TidyUpMyFiles.Core.Storage;

public sealed class RulesStore(string? filePath = null)
{
    public string FilePath { get; } = filePath ?? AppPaths.RulesFile;

    /// <summary>A missing file means "no rules yet", not an error.</summary>
    public RulesConfig Load() =>
        AtomicFile.ReadAllText(FilePath) is { } text ? RulesYaml.Decode(text) : new RulesConfig();

    public void Save(RulesConfig config) => AtomicFile.Write(FilePath, RulesYaml.Encode(config));
}
