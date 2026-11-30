namespace TidyUpMyFiles.App;

/// <summary>The main window's sections, in sidebar order.</summary>
public enum AppSection
{
    Overview, Rules, Preview, Activity, SmartTrash, Ai, General,
}

public static class AppSections
{
    public static IReadOnlyList<AppSection> All { get; } = Enum.GetValues<AppSection>();

    /// <summary>The name used by <c>TIDYUP_START_SECTION</c> (same names as the Mac app).</summary>
    public static string RawName(this AppSection section) => section switch
    {
        AppSection.SmartTrash => "smartTrash",
        _ => section.ToString().ToLowerInvariant(),
    };

    public static AppSection? Parse(string? rawName) =>
        All.Cast<AppSection?>().FirstOrDefault(section => section!.Value.RawName() == rawName);

    public static string Title(this AppSection section) => section switch
    {
        AppSection.Overview => "Overview",
        AppSection.Rules => "Rules",
        AppSection.Preview => "Preview",
        AppSection.Activity => "Activity",
        AppSection.SmartTrash => "Smart Trash",
        AppSection.Ai => "AI Assistant",
        AppSection.General => "Settings",
        _ => section.ToString(),
    };

    public static string Subtitle(this AppSection section) => section switch
    {
        AppSection.Overview => "Everything at a glance",
        AppSection.Rules => "What to look for and what to do",
        AppSection.Preview => "Waiting for your OK — nothing has happened yet",
        AppSection.Activity => "Every step, searchable and undoable",
        AppSection.SmartTrash => "Let old Recycle Bin items go",
        AppSection.Ai => "Optional suggestions, always reviewed by you",
        AppSection.General => "Watching, startup, import and export",
        _ => "",
    };

    /// <summary>Shown when hovering over the sidebar item.</summary>
    public static string Tooltip(this AppSection section) => section switch
    {
        AppSection.Overview => "Scan your folders and tidy them with one button",
        AppSection.Rules => "What to look for and where it goes — ready-made rules and your own",
        AppSection.Preview => "Everything waiting for your OK, with each file's from → to",
        AppSection.Activity => "What happened to every file, with Undo and readable log files",
        AppSection.SmartTrash => "Optionally let old items leave the Recycle Bin after a while",
        AppSection.Ai => "Optional AI suggestions for where files should go — always reviewed by you",
        AppSection.General => "Watching, startup, notifications, import and export",
        _ => "",
    };

    /// <summary>A Segoe Fluent Icons / Segoe MDL2 Assets glyph, chosen to read like the Mac app's symbol.</summary>
    public static string Glyph(this AppSection section) => section switch
    {
        AppSection.Overview => "",
        AppSection.Rules => "",
        AppSection.Preview => "",
        AppSection.Activity => "",
        AppSection.SmartTrash => "",
        AppSection.Ai => "",
        AppSection.General => "",
        _ => "",
    };

    /// <summary>Resource key of a drawn symbol (Theme.xaml) that replaces the glyph, or null to use the glyph.</summary>
    public static string? ShapeKey(this AppSection section) => section switch
    {
        AppSection.Overview => "SparklesGeometry",
        AppSection.Ai => "WandGeometry",
        _ => null,
    };

    /// <summary>Resource key of the section's icon tile brush (Theme.xaml).</summary>
    public static string TileBrushKey(this AppSection section) => $"Section{section}Brush";
}
