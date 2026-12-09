using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.App.ViewModels;

/// <summary>Icon and colour of each ready-made rule (Segoe Fluent Icons glyph, Theme.xaml brush).</summary>
public static class TemplateStyle
{
    public static string Glyph(string id) => id switch
    {
        "screenshots" => "",
        "old-installers" => "",
        "images" => "",
        "pdf" => "",
        "archives" => "",
        "duplicates" => "",
        "documents" => "",
        "spreadsheets" => "",
        "presentations" => "",
        "videos" => "",
        "audio" => "",
        "code" => "",
        "ebooks" => "",
        "fonts" => "",
        _ => "",
    };

    public static string BrushKey(string id) => id switch
    {
        "screenshots" or "documents" => "SectionRulesBrush",
        "old-installers" or "duplicates" => "SectionSmartTrashBrush",
        "images" or "spreadsheets" => "SectionActivityBrush",
        "pdf" or "presentations" => "SectionPreviewBrush",
        "archives" or "fonts" => "SectionAiBrush",
        "videos" => "TemplateVideosBrush",
        "audio" => "TemplateAudioBrush",
        "code" => "SectionGeneralBrush",
        "ebooks" => "TemplateEbooksBrush",
        _ => "SectionOverviewBrush",
    };

    /// <summary>The card's description, naming the folder the rule would be added to.</summary>
    public static string Detail(Template template, string? target)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (target is null || PathTools.SamePath(PathTools.ExpandTilde(target), PathTools.ExpandTilde(template.FolderPath)))
        {
            return template.Detail;
        }

        var place = PathTools.ForDisplay(target);
        return template.Detail
            .Replace($"in {PathTools.ForDisplay(ScreenshotLocation.FolderPath)} (where your Windows saves them)", $"in {place}", StringComparison.Ordinal)
            .Replace("in Downloads", $"in {place}", StringComparison.Ordinal);
    }

    /// <summary>Menu entries: add a ready-made rule to its usual folder, any watched folder, or a folder picked now.</summary>
    public static IReadOnlyList<MenuEntry> AddToFolderEntries(AppModel model, Template template)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(template);
        var usual = FolderPaths.Stored(PathTools.ExpandTilde(template.FolderPath));
        var paths = new[] { usual }.Concat(model.Config.Folders.Select(folder => folder.Path)
            .Where(path => !PathTools.SamePath(PathTools.ExpandTilde(path), PathTools.ExpandTilde(usual))));
        List<MenuEntry> entries = [MenuEntry.Header($"Add “{template.Title}” to")];
        foreach (var path in paths)
        {
            var added = model.IsInstalled(template, path);
            var label = PathTools.ForDisplay(path);
            entries.Add(new MenuEntry(added ? $"{label} ✓" : label, () => model.Install(template, path), Enabled: !added));
        }

        entries.Add(MenuEntry.Separator);
        entries.Add(new MenuEntry("Another Folder…", () => model.InstallInPickedFolder(template)));
        return entries;
    }
}

/// <summary>A ready-made rule card; <c>target</c> null adds the rule to its usual folder.</summary>
public sealed class TemplateCardModel
{
    private readonly AppModel model;

    public TemplateCardModel(AppModel model, Template template, string? target)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(template);
        this.model = model;
        Template = template;
        Target = target;
        TargetPath = target ?? template.FolderPath;
        TargetName = PathTools.ForDisplay(TargetPath);
        AddCommand = new RelayCommand(Add);
        MoreMenu = new MenuSource(() => TemplateStyle.AddToFolderEntries(model, template));
    }

    public Template Template { get; }

    public string? Target { get; }

    public string TargetPath { get; }

    public string TargetName { get; }

    public string Title => Template.Title;

    /// <summary>The description with short paths (<c>Documents\PDF</c>); <see cref="FullDetail"/> has them whole.</summary>
    public string Detail => PathTools.WithoutHome(FullDetail);

    public string FullDetail => TemplateStyle.Detail(Template, Target);

    public string Glyph => TemplateStyle.Glyph(Template.Id);

    public string BrushKey => TemplateStyle.BrushKey(Template.Id);

    public bool AddedHere => model.IsInstalled(Template, TargetPath);

    public string AddedLabel => Target is null ? "Added" : "Added here";

    public string AddedName => $"{Template.Title} already added to {TargetName}";

    /// <summary>The button names the folder only ("Add to Downloads"); its accessible name and tooltip have the full path.</summary>
    public string AddTitle => $"Add to {(FolderPaths.LastName(TargetName) is { Length: > 0 } name ? name : TargetName)}";

    public string AddName => $"Add {Template.Title} to {TargetName}";

    public string AddHelp => $"Add this rule to {TargetName} in preview mode";

    public string MoreTitle => AddedHere ? "Other folder" : "More";

    /// <summary>"In Downloads · Documents" (folder names; <see cref="UsedInName"/> has the full paths): where this rule is already used.</summary>
    public string? UsedInText
    {
        get
        {
            var paths = model.FoldersHaving(Template).Select(folder => FolderPaths.LastName(folder.DisplayPath) is { Length: > 0 } name ? name : folder.DisplayPath).ToList();
            if (paths.Count == 0)
            {
                return null;
            }

            var more = paths.Count > 3 ? $" +{paths.Count - 3}" : "";
            return "In " + string.Join(" · ", paths.Take(3)) + more;
        }
    }

    public string UsedInName => "Already used in " + string.Join(", ", model.FoldersHaving(Template).Select(folder => folder.DisplayPath));

    public RelayCommand AddCommand { get; }

    public MenuSource MoreMenu { get; }

    public void Add() => model.Install(Template, TargetPath);
}

/// <summary>A ready-made rule card on a folder's page that can be ticked; the ticks belong to the page.</summary>
public sealed class SelectableTemplateModel : ObservableObject
{
    private readonly ISet<string> ticked;
    private readonly Action changed;

    public SelectableTemplateModel(AppModel model, Template template, string folderPath, ISet<string> ticked, Action changed)
    {
        ArgumentNullException.ThrowIfNull(ticked);
        Card = new TemplateCardModel(model, template, folderPath);
        this.ticked = ticked;
        this.changed = changed;
    }

    /// <summary>Title, description, icon and the "More" menu, as on every ready-made card.</summary>
    public TemplateCardModel Card { get; }

    public Template Template => Card.Template;

    public bool AddedHere => Card.AddedHere;

    /// <summary>The page already names the folder, so the description leaves it out.</summary>
    public string Detail => Templates.FolderPageDetail(Template);

    public string FullDetail => Card.FullDetail;

    /// <summary>Always false once the rule is in this folder.</summary>
    public bool IsSelected
    {
        get => !AddedHere && ticked.Contains(Template.Id);
        set
        {
            if (AddedHere || value == IsSelected)
            {
                return;
            }

            if (value)
            {
                ticked.Add(Template.Id);
            }
            else
            {
                ticked.Remove(Template.Id);
            }

            OnChanged();
            OnChanged(nameof(IsChecked));
            OnChanged(nameof(AccessibleName));
            changed();
        }
    }

    /// <summary>What the tick box shows: ticked when chosen, and also when the rule is already in this folder.</summary>
    public bool IsChecked
    {
        get => AddedHere || IsSelected;
        set
        {
            IsSelected = value;
            OnChanged();
        }
    }

    public string AccessibleName => $"{Template.Title}, {(AddedHere ? "already added here" : IsSelected ? "selected" : "not selected")}";

    internal void Refresh()
    {
        OnChanged(nameof(IsSelected));
        OnChanged(nameof(IsChecked));
        OnChanged(nameof(AccessibleName));
    }
}
