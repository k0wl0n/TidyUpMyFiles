namespace TidyUpMyFiles.App.ViewModels;

/// <summary>One line of a drop-down menu: a command, a section title, a separator or a submenu.</summary>
public sealed record MenuEntry(
    string Title,
    Action? Run = null,
    bool Enabled = true,
    bool Checked = false,
    IReadOnlyList<MenuEntry>? Children = null,
    bool IsHeader = false,
    bool IsSeparator = false)
{
    public static MenuEntry Separator { get; } = new("", IsSeparator: true);

    public static MenuEntry Header(string title) => new(title, Enabled: false, IsHeader: true);
}

/// <summary>Builds a menu's entries when it opens, so they always match the rules as they are now.</summary>
public sealed class MenuSource(Func<IReadOnlyList<MenuEntry>> build)
{
    public IReadOnlyList<MenuEntry> Build() => build();
}
