using System.Collections.ObjectModel;
using System.ComponentModel;
using TidyUpMyFiles.Core.AI;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Platform;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.App.ViewModels;

/// <summary>Where API keys are kept. The app uses Windows Credential Manager; tests use a fake.</summary>
public interface IApiKeyStore
{
    string? Read(AIProviderKind kind);

    /// <summary>False when the key could not be kept; any older key is still there.</summary>
    bool Save(AIProviderKind kind, string key);

    void Delete(AIProviderKind kind);
}

public sealed class CredentialManagerKeys : IApiKeyStore
{
    public string? Read(AIProviderKind kind) => CredentialStore.Read(kind);

    public bool Save(AIProviderKind kind, string key) => CredentialStore.Save(kind, key);

    public void Delete(AIProviderKind kind) => CredentialStore.Delete(kind);
}

/// <summary>One watched folder in the AI tab, with the two choices the person can make for it.</summary>
public sealed class AIFolderChoice : ObservableObject
{
    private readonly AIModel owner;

    public AIFolderChoice(AIModel owner, string path)
    {
        this.owner = owner;
        Path = path;
        AskCommand = new RelayCommand(() => owner.Ask(this), () => owner.CanAsk);
    }

    public string Path { get; }

    public string DisplayPath => PathTools.WithNativeSeparators(Path);

    public RelayCommand AskCommand { get; }

    public bool Allowed
    {
        get => owner.Settings.AllowedFolders.Contains(Path);
        set
        {
            owner.SetMembership(Path, allowed: value, readContents: ReadContents && value);
            OnChanged("");
        }
    }

    public bool ReadContents
    {
        get => owner.Settings.ReadContentsFolders.Contains(Path);
        set
        {
            owner.SetMembership(Path, allowed: Allowed, readContents: value);
            OnChanged("");
        }
    }
}

/// <summary>The AI tab: provider settings, the key (never shown again once saved), allowed folders and the suggestions waiting for approval.</summary>
public sealed class AIModel : ObservableObject, IDisposable
{
    public const string KeyTooLongMessage = "This key is too long to keep in Windows Credential Manager. The old key (if any) is still saved.";

    private readonly AppModel model;
    private readonly IApiKeyStore keys;
    private bool keySaved;
    private string? keyMessage;

    public AIModel(AppModel model, IApiKeyStore keys)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(keys);
        this.model = model;
        this.keys = keys;
        keySaved = keys.Read(Settings.Provider) is not null;
        RemoveKeyCommand = new RelayCommand(RemoveKey);
        ApproveCommand = new RelayCommand(item => model.ApproveAI([(AISuggestionItem)item!]));
        SkipCommand = new RelayCommand(item => Skip([(AISuggestionItem)item!]));
        MakeRuleCommand = new RelayCommand(item => model.MakePermanentRule((AISuggestionItem)item!));
        ApproveAllCommand = new RelayCommand(() => model.ApproveAI(Suggestions), () => Suggestions.Count > 0);
        SkipAllCommand = new RelayCommand(() => Skip(Suggestions), () => Suggestions.Count > 0);
        RebuildFolders();
        model.PropertyChanged += OnModelChanged;
    }

    public AISettings Settings => model.Settings.Ai;

    public IReadOnlyList<Choice<AIProviderKind>> Providers { get; } =
        [.. Enum.GetValues<AIProviderKind>().Select(kind => new Choice<AIProviderKind>(kind, kind.DisplayName()))];

    public ObservableCollection<AIFolderChoice> Folders { get; } = [];

    public RelayCommand RemoveKeyCommand { get; }

    public RelayCommand ApproveCommand { get; }

    public RelayCommand SkipCommand { get; }

    public RelayCommand MakeRuleCommand { get; }

    public RelayCommand ApproveAllCommand { get; }

    public RelayCommand SkipAllCommand { get; }

    public IReadOnlyList<AISuggestionItem> Suggestions => model.AiSuggestions;

    public bool HasSuggestions => Suggestions.Count > 0;

    public bool HasNoFolders => Folders.Count == 0;

    public bool CanAsk => Settings.Enabled && !model.Busy;

    public bool Enabled
    {
        get => Settings.Enabled;
        set => Update(ai => ai with { Enabled = value });
    }

    public AIProviderKind Provider
    {
        get => Settings.Provider;
        set
        {
            if (value == Settings.Provider)
            {
                return;
            }

            Update(ai => ai with { Provider = value, Endpoint = value.DefaultEndpoint(), Model = value.DefaultModel() });
            keySaved = keys.Read(value) is not null;
            KeyMessage = null;
            OnChanged("");
        }
    }

    public string Endpoint
    {
        get => Settings.Endpoint;
        set
        {
            Update(ai => ai with { Endpoint = value.Trim() });
            OnChanged(nameof(DataNotice));
        }
    }

    public string ModelName
    {
        get => Settings.Model;
        set => Update(ai => ai with { Model = value.Trim() });
    }

    public bool NeedsKey => !Settings.Provider.IsLocal();

    public bool KeySaved => keySaved;

    /// <summary>A plain sentence about the last key action; null when there is nothing to say.</summary>
    public string? KeyMessage
    {
        get => keyMessage;
        private set => Set(ref keyMessage, value);
    }

    public bool DataStaysHere => Settings.Provider.IsLocal() && IsLocalAddress(Settings.Endpoint);

    public string DataNotice => DataStaysHere
        ? "Data stays on this PC (local Ollama)."
        : $"File names and details leave this PC and go to {Settings.Endpoint}.";

    /// <summary>Keeps the key in Windows Credential Manager. The text is never stored anywhere else.</summary>
    public void SaveKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length == 0)
        {
            return;
        }

        if (key.Length > CredentialStore.MaxKeyLength)
        {
            KeyMessage = KeyTooLongMessage;
            return;
        }

        if (keys.Save(Settings.Provider, key))
        {
            keySaved = true;
            KeyMessage = "Key saved in Windows Credential Manager.";
        }
        else
        {
            KeyMessage = "Windows would not keep this key. The old key (if any) is still saved.";
        }

        OnChanged(nameof(KeySaved));
    }

    public void RemoveKey()
    {
        keys.Delete(Settings.Provider);
        keySaved = false;
        KeyMessage = "Key removed.";
        OnChanged(nameof(KeySaved));
    }

    public void Dispose() => model.PropertyChanged -= OnModelChanged;

    internal void SetMembership(string path, bool allowed, bool readContents) => Update(ai => ai with
    {
        AllowedFolders = WithMember(ai.AllowedFolders, path, allowed),
        ReadContentsFolders = WithMember(ai.ReadContentsFolders, path, readContents),
    });

    internal void Ask(AIFolderChoice choice)
    {
        if (model.Config.Folders.FirstOrDefault(folder => folder.Path == choice.Path) is { } folder)
        {
            model.RequestAISuggestions(folder);
        }
    }

    private static EquatableList<string> WithMember(EquatableList<string> list, string path, bool member)
    {
        var others = list.Where(entry => entry != path);
        return new EquatableList<string>(member ? others.Append(path) : others);
    }

    /// <summary>True only when the address's host is this PC itself (localhost, 127.x.x.x or ::1), never a look-alike name.</summary>
    public static bool IsLocalAddress(string endpoint)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return uri.IsLoopback;
    }

    private void Skip(IReadOnlyList<AISuggestionItem> items)
    {
        var ids = items.Select(item => item.Id).ToHashSet();
        model.AiSuggestions = [.. model.AiSuggestions.Where(item => !ids.Contains(item.Id))];
    }

    private void Update(Func<AISettings, AISettings> change)
    {
        model.Settings = model.Settings with { Ai = change(model.Settings.Ai) };
        model.SaveSettings();
    }

    private void RebuildFolders()
    {
        Folders.Clear();
        foreach (var folder in model.Config.Folders)
        {
            Folders.Add(new AIFolderChoice(this, folder.Path));
        }

        OnChanged(nameof(HasNoFolders));
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppModel.Config):
                RebuildFolders();
                break;
            case nameof(AppModel.AiSuggestions):
                OnChanged(nameof(Suggestions));
                OnChanged(nameof(HasSuggestions));
                ApproveAllCommand.Refresh();
                SkipAllCommand.Refresh();
                break;
            case nameof(AppModel.Busy) or nameof(AppModel.Settings):
                foreach (var folder in Folders)
                {
                    folder.AskCommand.Refresh();
                }

                OnChanged(nameof(CanAsk));
                break;
        }
    }
}
