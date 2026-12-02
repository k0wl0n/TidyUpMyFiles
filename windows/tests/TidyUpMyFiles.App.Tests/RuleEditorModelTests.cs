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
    public void Destination_ShowsTheFullPathAndStoresTheTildeAgain()
    {
        var host = new FakeHost();
        var item = new ActionItemModel(new RuleAction.Move(@"~\Pictures\Screenshots", true, ConflictPolicy.Rename), host);
        var fields = (DestinationFieldsModel)item.Fields;
        var home = PathTools.HomeDirectory;

        Assert.Equal(Path.Combine(home, "Pictures", "Screenshots"), fields.Destination);
        Assert.Equal(new RuleAction.Move(@"~\Pictures\Screenshots", true, ConflictPolicy.Rename), item.Build());

        fields.Destination = Path.Combine(home, "Documents", "PDF");
        Assert.Equal(new RuleAction.Move(@"~\Documents\PDF", true, ConflictPolicy.Rename), item.Build());

        fields.Destination = @"D:\Photos6";
        Assert.Equal(new RuleAction.Move(@"D:\Photos6", true, ConflictPolicy.Rename), item.Build());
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
            [new RuleAction.Open(), new RuleAction.Move(@"~\Documents", true, ConflictPolicy.Rename)], list.Build());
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
    public void FolderPaths_StoresHomeAsTildeWithBackslashes()
    {
        Assert.Equal(@"~\Pictures\Shots", FolderPaths.Stored(Path.Combine(PathTools.HomeDirectory, "Pictures", "Shots")));
        Assert.Equal(@"~\Downloads", FolderPaths.Stored(Path.Combine(PathTools.HomeDirectory, "Downloads")));
        Assert.Equal("~", FolderPaths.Stored(PathTools.HomeDirectory));
        Assert.Equal(@"D:\Photos", FolderPaths.Stored(@"D:\Photos"));
    }

    public static TheoryData<Condition> DocumentedShapes()
    {
        TheoryData<Condition> shapes = [];
        foreach (var make in new Func<TextMatch, Condition>[] { match => new Condition.Name(match), match => new Condition.SourceUrl(match), match => new Condition.Contents(match) })
        {
            shapes.Add(make(new TextMatch { Contains = "a" }));
            shapes.Add(make(new TextMatch { StartsWith = "a" }));
            shapes.Add(make(new TextMatch { EndsWith = "a" }));
            shapes.Add(make(new TextMatch { EqualsText = "a" }));
            shapes.Add(make(new TextMatch { Regex = "^a$" }));
            shapes.Add(make(new TextMatch { Glob = "a*" }));
            shapes.Add(make(new TextMatch { Contains = "a", CaseSensitive = true }));
            shapes.Add(make(new TextMatch { StartsWith = "Inv", EndsWith = ".pdf" }));
            shapes.Add(make(new TextMatch()));
        }

        foreach (var make in new Func<NumberMatch, Condition>[] { match => new Condition.Size(match), match => new Condition.AgeDays(match) })
        {
            shapes.Add(make(new NumberMatch { GreaterThan = 1_234_567 }));
            shapes.Add(make(new NumberMatch { AtLeast = 5e6 }));
            shapes.Add(make(new NumberMatch { LessThan = 3 }));
            shapes.Add(make(new NumberMatch { AtMost = 3 }));
            shapes.Add(make(new NumberMatch { EqualTo = 7 }));
            shapes.Add(make(new NumberMatch { GreaterThan = 1e6, LessThan = 9e6 }));
            shapes.Add(make(new NumberMatch()));
        }

        foreach (var make in new Func<DateMatch, Condition>[]
        {
            match => new Condition.Created(match), match => new Condition.Modified(match), match => new Condition.Added(match),
            match => new Condition.LastOpened(match), match => new Condition.Taken(match),
        })
        {
            shapes.Add(make(new DateMatch { Before = "2026-01-31" }));
            shapes.Add(make(new DateMatch { After = "2026-01-31" }));
            shapes.Add(make(new DateMatch { OlderThanDays = 7 }));
            shapes.Add(make(new DateMatch { NewerThanDays = 0.5 }));
            shapes.Add(make(new DateMatch { OlderThanDays = 7, NewerThanDays = 30 }));
            shapes.Add(make(new DateMatch { Before = "not a day" }));
        }

        shapes.Add(new Condition.FileExtension(["jpg", "png"]));
        shapes.Add(new Condition.FileExtension([" jpg", ""]));
        shapes.Add(new Condition.Kind(FileKind.Other));
        shapes.Add(new Condition.Tag(new TagMatch { Has = "A" }));
        shapes.Add(new Condition.Tag(new TagMatch { Lacks = "B" }));
        shapes.Add(new Condition.Tag(new TagMatch { Has = "A", Lacks = "B" }));
        shapes.Add(new Condition.Color(ColorLabel.Gray));
        shapes.Add(new Condition.IsFolder(true));
        shapes.Add(new Condition.IsEmpty(true));
        shapes.Add(new Condition.Duplicate(false));
        shapes.Add(new Condition.All([]));
        shapes.Add(new Condition.Any([new Condition.Not(new Condition.All([new Condition.Size(new NumberMatch { AtLeast = 1 })]))]));
        return shapes;
    }

    [Theory]
    [MemberData(nameof(DocumentedShapes))]
    public void ConditionEditor_KeepsEveryDocumentedShapeAsItIs(Condition condition)
    {
        var host = new FakeHost();

        var root = new ConditionRootModel(condition, host);

        Assert.Equal(condition, root.Build());
        Assert.Equal(0, host.Changes);
    }

    [Fact]
    public void ConditionEditor_ShowsAShapeItCannotEditAsReadOnly()
    {
        var host = new FakeHost();
        var root = new ConditionRootModel(new Condition.Size(new NumberMatch { GreaterThan = 1e6, LessThan = 9e6 }), host);

        var fields = Assert.IsType<NoteFieldsModel>(((LeafConditionModel)root.Node).Fields);

        Assert.Contains("rules.yaml", fields.Note, StringComparison.Ordinal);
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
