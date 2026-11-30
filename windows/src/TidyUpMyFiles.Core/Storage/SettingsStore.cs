using YamlDotNet.Core;

namespace TidyUpMyFiles.Core.Storage;

/// <summary>Non-secret settings. API keys live in the Windows Credential Manager, never here.</summary>
public sealed class SettingsStore(string? filePath = null)
{
    public string FilePath { get; } = filePath ?? AppPaths.SettingsFile;

    /// <summary>A missing or unreadable file gives the defaults.</summary>
    public AppSettings Load()
    {
        try
        {
            return AtomicFile.ReadAllText(FilePath) is { } text ? SettingsYaml.Decode(text) : new AppSettings();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or YamlException or InvalidDataException)
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings) => AtomicFile.Write(FilePath, SettingsYaml.Encode(settings));
}
