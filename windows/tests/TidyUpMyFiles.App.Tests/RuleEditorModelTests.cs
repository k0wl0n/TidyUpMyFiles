using System.IO;
using TidyUpMyFiles.App.ViewModels;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Model;

namespace TidyUpMyFiles.App.Tests;

public sealed class RuleEditorModelTests
{
    [Fact]
    public void ActionEditor_ShortcutShowsMacOnlyNote()
    {
        var host = new FakeHost();
        var item = new ActionItemModel(new RuleAction.Move("~/Documents", true, ConflictPolicy.Rename), host);

        item.Type = ActionType.Shortcut;

        var fields = Assert.IsType<ShortcutFieldsModel>(item.Fields);
        Assert.Equal("Shortcuts are a Mac feature; this step is skipped on Windows", fields.Note);
        Assert.Equal(new RuleAction.RunShortcut(""), item.Build());
        Assert.Equal(1, host.Changes);
    }

    [Fact]
    public void ActionEditor_ColourAndScriptsExplainWindows()
    {
        var host = new FakeHost();

        var colour = new ActionItemModel(new RuleAction.SetColor(ColorLabel.Red), host);
        var script = new ActionItemModel(new RuleAction.Shell("Write-Output $env:TIDYUP_FILE"), host);

        Assert.Equal("Only TidyUpMyFiles sees this colour.", ((ColorFieldsModel)colour.Fields).Note);
        Assert.Contains("PowerShell", ((ShellFieldsModel)script.Fields).Note, StringComparison.Ordinal);
        Assert.Contains("General", ((ShellFieldsModel)script.Fields).Note, StringComparison.Ordinal);
        Assert.Equal("Shortcut (.lnk)", ActionItemModel.Types.Single(option => option.Value == ActionType.Alias).Title);
    }

    [Fact]
    public void ActionList_MovesAndDeletesSteps()
    {
        var host = new FakeHost();
        var list = new ActionListModel([new RuleAction.Trash(), new RuleAction.Open()], host);

        list.MoveDown(list.Items[0]);
        list.Delete(list.Items[1]);
        list.Add();

        Assert.Equal<RuleAction>(
            [new RuleAction.Open(), new RuleAction.Move("~/Documents", true, ConflictPolicy.Rename)], list.Build());
        Assert.Equal("2.", list.Items[1].Number);
    }

    [Fact]
    public void ConditionEditor_EditsSizeDateAndTags()
    {
        var host = new FakeHost();
        var root = new ConditionRootModel(new Condition.All([new Condition.Size(new NumberMatch { GreaterThan = 10_000_000 })]), host);
        var group = (GroupConditionModel)root.Node;
        var size = (SizeFieldsModel)((LeafConditionModel)group.Children[0]).Fields;

        Assert.Equal("10", size.AmountText);
        Assert.Equal(1e6, size.Unit);
        size.AmountText = "2";
        size.Unit = 1e9;
        size.IsGreater = false;

        group.AddOrGroup();
        var date = (LeafConditionModel)((GroupConditionModel)group.Children[1]).Children[0];
        date.Type = LeafType.Modified;
        var dateFields = (DateFieldsModel)date.Fields;
        dateFields.Operator = DateOperator.Before;
        dateFields.Day = new DateTime(2026, 1, 31);

        group.AddCondition();
        var tag = (LeafConditionModel)group.Children[2];
        tag.Type = LeafType.Tag;
        var tagFields = (TagFieldsModel)tag.Fields;
        tagFields.Has = false;
        tagFields.Tag = "Done";

        Assert.Equal(
            new Condition.All(
            [
                new Condition.Size(new NumberMatch { LessThan = 2e9 }),
                new Condition.Any([new Condition.Modified(new DateMatch { Before = "2026-01-31" })]),
                new Condition.Tag(new TagMatch { Lacks = "Done" }),
            ]),
            root.Build());
    }

    [Fact]
    public void ConditionEditor_WrapsAndUnwrapsNot()
    {
        var host = new FakeHost();
        var root = new ConditionRootModel(new Condition.Kind(FileKind.Pdf), host);

        ((LeafConditionModel)root.Node).WrapInNot();
        Assert.Equal(new Condition.Not(new Condition.Kind(FileKind.Pdf)), root.Build());

        ((NotConditionModel)root.Node).RemoveNot();
        Assert.Equal(new Condition.Kind(FileKind.Pdf), root.Build());
    }

    [Fact]
    public void ConditionEditor_BadNumberIsAnErrorAndNotSaved()
    {
        var host = new FakeHost();
        var root = new ConditionRootModel(new Condition.AgeDays(new NumberMatch { GreaterThan = 30 }), host);
        var fields = (NumberFieldsModel)((LeafConditionModel)root.Node).Fields;

        fields.AmountText = "thirty";

        Assert.NotNull(fields.Error);
        Assert.True(root.HasErrors);
        Assert.Equal(new Condition.AgeDays(new NumberMatch { GreaterThan = 30 }), root.Build());
    }

    [Fact]
    public void FolderPaths_StoresHomeAsTildeWithForwardSlashes()
    {
        Assert.Equal("~/Pictures/Shots", FolderPaths.Stored(Path.Combine(PathTools.HomeDirectory, "Pictures", "Shots")));
        Assert.Equal("~", FolderPaths.Stored(PathTools.HomeDirectory));
        Assert.Equal("D:/Data/Scans", FolderPaths.Stored(@"D:\Data\Scans"));
    }

    private sealed class FakeHost : IEditorHost
    {
        public int Changes { get; private set; }

        public bool ShellAllowed => false;

        public void Changed() => Changes++;

        public string? PickFolder(string startingAt) => null;

        public string? FolderRefusal(string path) => null;
    }
}
