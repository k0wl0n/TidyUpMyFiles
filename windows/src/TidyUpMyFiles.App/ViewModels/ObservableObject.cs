using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using TidyUpMyFiles.Core.Engine;

namespace TidyUpMyFiles.App.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnChanged(name);
        return true;
    }

    /// <summary>An empty name tells bindings that everything may have changed.</summary>
    protected void OnChanged([CallerMemberName] string name = "") => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One entry of a picker: the stored value and the words shown for it.</summary>
public sealed record Choice<T>(T Value, string Title);

/// <summary>What every editor field needs from the rule editor around it.</summary>
public interface IEditorHost
{
    /// <summary>Whether "Allow scripts" is on in General.</summary>
    bool ShellAllowed { get; }

    /// <summary>Something was edited: save the rule (unless a field has an error) and refresh its preview.</summary>
    void Changed();

    /// <summary>Shows the folder picker; null when cancelled or the folder is off-limits.</summary>
    string? PickFolder(string startingAt);

    /// <summary>Null when the folder may be used, otherwise the plain reason it can't.</summary>
    string? FolderRefusal(string path);
}

public static class FolderPaths
{
    /// <summary>How a picked folder is stored in rules.yaml: <c>~</c> for the home folder and <c>/</c> between names, like the Mac app.</summary>
    public static string Stored(string fullPath) => RuleEngine.Abbreviate(fullPath).Replace('\\', '/');

    /// <summary>A plain folder (no <c>{tokens}</c>, not relative), so it can be checked before anything runs.</summary>
    public static bool IsLiteral(string text) =>
        text.Length > 0
        && !text.Contains('{', StringComparison.Ordinal)
        && (text == "~" || text.StartsWith("~/", StringComparison.Ordinal) || text.StartsWith(@"~\", StringComparison.Ordinal)
            || Path.IsPathFullyQualified(text));

    /// <summary>The last folder name, for short labels (<c>~/Pictures/Downloads</c> becomes <c>Downloads</c>).</summary>
    public static string LastName(string path)
    {
        var trimmed = path.TrimEnd('/', '\\');
        var index = trimmed.LastIndexOfAny(['/', '\\']);
        return index < 0 ? trimmed : trimmed[(index + 1)..];
    }
}
