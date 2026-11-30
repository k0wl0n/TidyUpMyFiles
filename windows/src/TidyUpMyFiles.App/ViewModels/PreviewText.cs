using System.Globalization;
using System.IO;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;

namespace TidyUpMyFiles.App.ViewModels;

/// <summary>A short coloured line under a waiting item or in its detail panel.</summary>
public sealed record PreviewNote(string Text, string Glyph, string BrushKey);

/// <summary>One numbered step in the detail panel.</summary>
public sealed record PreviewStepLine(int Number, string Text, string BrushKey);

/// <summary>The words of the Preview screen (Windows wording: Recycle Bin, Explorer).</summary>
public static class PreviewText
{
    private const string Orange = "WarningBrush";
    private const string Red = "DangerBrush";
    private const string Green = "DoneBrush";

    public static string Abbreviated(string path) => RuleEngine.Abbreviate(path);

    public static string Size(long bytes) => AppModel.FormatBytes(bytes);

    public static string VerbTitle(string verb) => verb switch
    {
        "move" => "MOVE",
        "copy" => "COPY",
        "rename" => "RENAME",
        "trash" => "RECYCLE",
        "archive" => "ZIP",
        "extract" => "EXTRACT",
        "alias" => "SHORTCUT",
        "shortcut" => "SHORTCUT",
        "add_tags" or "remove_tags" => "TAGS",
        "set_color" => "COLOR",
        "open" => "OPEN",
        _ => verb.ToUpperInvariant(),
    };

    public static string VerbBrushKey(string verb) => verb switch
    {
        "move" => "SectionRulesBrush",
        "copy" or "archive" or "extract" or "alias" => "SectionActivityBrush",
        "rename" => "SectionAiBrush",
        "trash" => "SectionSmartTrashBrush",
        _ => "SectionGeneralBrush",
    };

    /// <summary>"PDF · 1.2 MB · added 3 Nov 2026"</summary>
    public static string Meta(PreviewDetail detail)
    {
        List<string> parts = [KindTitle(detail.Kind)];
        if (detail.Size is { } size)
        {
            parts.Add(Size(size));
        }

        if (detail.Added is { } added)
        {
            parts.Add($"added {added.LocalDateTime.ToString("d MMM yyyy", CultureInfo.CurrentCulture)}");
        }

        return string.Join(" · ", parts);
    }

    public static string Sentence(PreviewDetail detail) => $"{detail.Item.RuleName}: {detail.Item.Summary}";

    public static string StepText(StepPreview step)
    {
        var to = (step.FinalTo ?? step.PlannedTo) is { } path ? Abbreviated(path) : "";
        return step.Verb switch
        {
            "move" => $"Move to {to}",
            "copy" => $"Copy to {to} (original stays)",
            "rename" => $"Rename to “{Path.GetFileName(step.FinalTo ?? step.PlannedTo ?? "")}”",
            "archive" => $"Zip to {to} (original stays)",
            "trash" => "Move to the Recycle Bin",
            _ => new PlannedStep(step.Action, step.From, step.PlannedTo).Summary,
        };
    }

    /// <summary>The short badges on a row: name conflicts and new folders.</summary>
    public static IReadOnlyList<PreviewNote> Warnings(PreviewDetail detail)
    {
        List<PreviewNote> notes = [];
        foreach (var step in detail.Steps)
        {
            switch (step.Conflict)
            {
                case PreviewConflict.Numbered numbered:
                    notes.Add(new PreviewNote($"Name taken → “{numbered.Name}”", "", Orange));
                    break;
                case PreviewConflict.Skipped:
                    notes.Add(new PreviewNote("Name taken → skipped", "", Red));
                    break;
                case PreviewConflict.Replaces:
                    notes.Add(new PreviewNote("Replaces existing file", "", Red));
                    break;
                case PreviewConflict.Blocked:
                    notes.Add(new PreviewNote("Name taken, replacing not allowed", "", Red));
                    break;
                case PreviewConflict.MovesExistingAside aside:
                    notes.Add(new PreviewNote($"Existing file → “{aside.Name}”", "", Orange));
                    break;
            }
        }

        if (detail.CreatesFolder)
        {
            notes.Add(new PreviewNote("Creates folder", "", Green));
        }

        return notes;
    }

    /// <summary>The longer explanations in the detail panel.</summary>
    public static IReadOnlyList<PreviewNote> Explanations(PreviewDetail detail)
    {
        List<PreviewNote> notes = [];
        foreach (var step in detail.Steps)
        {
            switch (step.Conflict)
            {
                case PreviewConflict.Numbered numbered:
                    notes.Add(new PreviewNote(
                        $"A file named “{Path.GetFileName(step.PlannedTo ?? "")}” is already there (or another waiting item takes that name), so this one will be saved as “{numbered.Name}”. Nothing is overwritten.",
                        "", Orange));
                    break;
                case PreviewConflict.Skipped:
                    notes.Add(new PreviewNote("A file with the same name is already there and the rule says “skip”, so this item stays where it is.", "", Red));
                    break;
                case PreviewConflict.Replaces:
                    notes.Add(new PreviewNote("The file already at the destination goes to the Recycle Bin first, then this one takes its place. Undo brings both back.", "", Red));
                    break;
                case PreviewConflict.Blocked:
                    notes.Add(new PreviewNote("The rule asks to replace the existing file but “Allow replacing existing files” is off for it, so this item stays where it is.", "", Red));
                    break;
                case PreviewConflict.MovesExistingAside aside:
                    notes.Add(new PreviewNote(
                        $"A file with this name is already there. It will be renamed to “{aside.Name}” and this item takes the name. Undo swaps them back.",
                        "", Orange));
                    break;
            }

            if (step.CreatesFolder && (step.PlannedTo is { } planned) && Path.GetDirectoryName(planned) is { } folder)
            {
                notes.Add(new PreviewNote($"The folder {Abbreviated(folder)} doesn't exist yet and will be created.", "", Green));
            }
        }

        if (notes.Count == 0 && !detail.GoesToTrash)
        {
            notes.Add(new PreviewNote("No conflicts: the destination is free.", "", Green));
        }

        notes.Add(new PreviewNote("Every step is logged and can be undone from Activity.", "", "InfoBrush"));
        return notes;
    }

    private static string KindTitle(FileKind kind) => kind.Title();
}
