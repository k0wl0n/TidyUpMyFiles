using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TidyUpMyFiles.App.ViewModels;
using TidyUpMyFiles.App.Views;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Storage;
using TidyUpMyFiles.Core.Trash;
using Condition = TidyUpMyFiles.Core.Model.Condition;

namespace TidyUpMyFiles.App.Tests;

/// <summary>Lays out the Overview and Rules screens off-screen with every condition and action, and fails on XAML or binding errors.</summary>
public sealed class ViewsSmokeTests : IDisposable
{
    private string Root { get; } = Path.Combine(Path.GetTempPath(), $"TidyUpMyFilesViewTests-{Guid.NewGuid()}");

    [Fact]
    public void Screens_LayOutEveryEditorWithoutBindingErrors()
    {
        var inbox = Path.Combine(Root, "Inbox");
        Directory.CreateDirectory(inbox);
        var rulesFile = Path.Combine(Root, "rules.yaml");
        new RulesStore(rulesFile).Save(new RulesConfig(Folders: [new WatchedFolder(inbox, Rules: [EveryStepRule(), new Rule("Second", new Condition.All([]), [])])]));

        var sampleRoot = PreparePreviewSample(out var sampleInbox, out var sampleOutput, out var sampleRules);

        OnStaThread(() =>
        {
            var bindingErrors = new BindingErrorListener();
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Listeners.Add(bindingErrors);
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
            if (Application.Current is null)
            {
                new App().InitializeComponent();
            }

            LayOutPreviewAndActivity(sampleRoot, sampleInbox, sampleOutput, sampleRules);

            using var model = new AppModel(new AppModelOptions
            {
                RulesFile = rulesFile,
                SettingsFile = Path.Combine(Root, "settings.yaml"),
                DatabaseFile = Path.Combine(Root, "activity.sqlite"),
                Trash = new FolderTrash(Path.Combine(Root, "Trash")),
                TrashListing = new FolderTrashListing(Path.Combine(Root, "Trash")),
                Opener = new NoOpener(),
                PostToUi = action => action(),
                ReadOnly = true,
            });
            var window = new MainWindow(model)
            {
                ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000,
            };
            window.Show();
            window.UpdateLayout();

            window.StageScene("rule-editor");
            window.UpdateLayout();
            Assert.NotEmpty(Descendants<RuleEditor>(window));
            Assert.NotEmpty(Descendants<ConditionEditor>(window));
            Assert.NotEmpty(Descendants<ActionEditor>(window));
            Assert.Contains(Descendants<TextBlock>(window), text => text.Text == "Shortcuts are a Mac feature; this step is skipped on Windows");
            Assert.Contains(Descendants<TextBlock>(window), text => text.Text == "Only TidyUpMyFiles sees this colour.");

            window.StageScene("rules-folder");
            window.UpdateLayout();
            Assert.Contains(Descendants<TextBlock>(window), text => text.Text == "Include items in subfolders" || text.Text.StartsWith("Ready-made rules for", StringComparison.Ordinal));
            var buttons = Descendants<Button>(window).Select(button => button.Content as string).ToList();
            Assert.Contains("Select All", buttons);
            Assert.Contains("Deselect All", buttons);
            Assert.Contains("Make All Live (2 in preview)", buttons);
            Assert.False(Descendants<Button>(window).Single(button => button.Content as string == "Add Rules").IsEnabled);
            var cards = Descendants<CheckBox>(window).Where(box => box.DataContext is SelectableTemplateModel).ToList();
            Assert.Equal(Templates.All.Count, cards.Count);
            Assert.Equal("Tick to add this rule with the others", cards[0].ToolTip);
            Assert.True(ToolTipService.GetShowOnDisabled(cards[0]), "added (disabled) cards still explain themselves");

            var folderRow = Descendants<ListBoxItem>(window).First(item => item.DataContext is FolderRowModel);
            var rowMenu = RulesView.OpenRowMenu(folderRow);
            Assert.NotNull(rowMenu);
            Assert.Contains(rowMenu!.Items.OfType<MenuItem>(), item => item.Header as string == "Make All Live");
            rowMenu.IsOpen = false;

            var question = RulesView.MakeAllLiveDialog("2 rules will start moving files in D:\\Scans. Make them live?");
            Assert.Equal(["Make Live", "Cancel"], question.Buttons.Select(button => button.Text));
            Assert.Equal("Make all live?", question.Heading);

            model.Section = AppSection.Overview;
            window.UpdateLayout();
            Assert.Contains(Descendants<TextBlock>(window), text => text.Text == "Ready when you are.");

            window.StageScene("smart-trash");
            window.UpdateLayout();
            Assert.Contains(Descendants<TextBlock>(window), text => text.Text == "Remove old items from the Recycle Bin");

            window.StageScene("ai-suggestions");
            window.UpdateLayout();
            Assert.Contains(Descendants<TextBlock>(window), text => text.Text == "AI sorting (optional)");

            window.StageScene("general");
            window.UpdateLayout();
            Assert.Contains(Descendants<CheckBox>(window), box => !box.IsEnabled && (string?)box.Content == "Allow “Run a Shortcut” steps");

            window.Close();
            PresentationTraceSources.DataBindingSource.Listeners.Remove(bindingErrors);
            Assert.Empty(bindingErrors.Errors);
        });
    }

    [Fact]
    public void RuleEditor_LiveStaysLiveAfterOpeningAnotherRule()
    {
        var inbox = Path.Combine(Root, "Inbox");
        Directory.CreateDirectory(inbox);
        var rulesFile = Path.Combine(Root, "rules.yaml");
        new RulesStore(rulesFile).Save(new RulesConfig(Folders:
            [new WatchedFolder(inbox, Rules: [new Rule("First", new Condition.All([]), []), new Rule("Second", new Condition.All([]), [])])]));

        OnStaThread(() =>
        {
            if (Application.Current is null)
            {
                new App().InitializeComponent();
            }

            using var model = new AppModel(new AppModelOptions
            {
                RulesFile = rulesFile,
                SettingsFile = Path.Combine(Root, "settings.yaml"),
                DatabaseFile = Path.Combine(Root, "activity.sqlite"),
                Trash = new FolderTrash(Path.Combine(Root, "Trash")),
                TrashListing = new FolderTrashListing(Path.Combine(Root, "Trash")),
                Opener = new NoOpener(),
                PostToUi = action => action(),
                ReadOnly = true,
            });
            var window = new MainWindow(model)
            {
                ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000,
            };
            window.Show();
            model.Section = AppSection.Rules;
            window.UpdateLayout();
            var rules = Descendants<RulesView>(window).Single().Model;
            var folder = model.Config.Folders[0];

            rules.SelectRule(folder.Id, folder.Rules[0].Id);
            window.UpdateLayout();
            Descendants<RadioButton>(window).Single(radio => radio.Content as string == "Live").IsChecked = true;
            window.UpdateLayout();
            Assert.Equal(RuleMode.Live, model.Config.Folders[0].Rules[0].Mode);

            rules.SelectRule(folder.Id, folder.Rules[1].Id);
            window.UpdateLayout();

            Assert.Equal(RuleMode.Live, model.Config.Folders[0].Rules[0].Mode);
            Assert.Equal(RuleMode.Preview, model.Config.Folders[0].Rules[1].Mode);
            window.Close();
        });
    }

    /// <summary>Sample files for the Preview and Activity screens, in their own folder so they don't mix with the editor test.</summary>
    private string PreparePreviewSample(out string inbox, out string output, out string rulesFile)
    {
        var sampleRoot = Path.Combine(Root, "Preview");
        inbox = Path.Combine(sampleRoot, "Inbox");
        output = Path.Combine(sampleRoot, "Out");
        Directory.CreateDirectory(inbox);
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "note 0.txt"), "already here");
        for (var index = 0; index < 40; index++)
        {
            File.WriteAllText(Path.Combine(inbox, $"note {index}.txt"), "x");
        }

        File.WriteAllText(Path.Combine(inbox, "old.log"), "x");
        rulesFile = Path.Combine(sampleRoot, "rules.yaml");
        new RulesStore(rulesFile).Save(new RulesConfig(Folders:
        [
            new WatchedFolder(inbox, Rules:
            [
                new Rule("Notes", new Condition.FileExtension(["txt"]), [new RuleAction.Move(output, true, ConflictPolicy.Rename)]),
                new Rule("Logs", new Condition.FileExtension(["log"]), [new RuleAction.Trash()]),
            ]),
        ]));
        return sampleRoot;
    }

    private static void LayOutPreviewAndActivity(string sampleRoot, string inbox, string output, string rulesFile)
    {
        {
            var bindingErrors = new BindingErrorListener();
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Listeners.Add(bindingErrors);
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
            // Posted work runs here, on this thread, when the test asks (pumping the real dispatcher would start the whole app).
            System.Collections.Concurrent.ConcurrentQueue<Action> posted = new();
            using var model = new AppModel(new AppModelOptions
            {
                RulesFile = rulesFile,
                SettingsFile = Path.Combine(sampleRoot, "settings.yaml"),
                DatabaseFile = Path.Combine(sampleRoot, "activity.sqlite"),
                Trash = new FolderTrash(Path.Combine(sampleRoot, "Trash")),
                TrashListing = new FolderTrashListing(Path.Combine(sampleRoot, "Trash")),
                Opener = new NoOpener(),
                Guardrail = new SafetyGuard(sampleRoot, [Path.Combine(sampleRoot, "AppData")]),
                PostToUi = posted.Enqueue,
                ReadOnly = true,
            });
            var store = model.Organizer!.Store;
            var batch = store.BeginBatch("approved", inbox);
            store.Insert(new ActivityRecord
            {
                BatchId = batch, RuleName = "Notes", Action = "move", Status = ActivityStatus.Done, SourcePath = Path.Combine(inbox, "a.txt"),
                TargetPath = Path.Combine(output, "a.txt"),
                Undo = new UndoInfo { Kind = UndoKind.MoveBack, OriginalPath = Path.Combine(inbox, "a.txt"), CurrentPath = Path.Combine(output, "a.txt") },
            });
            store.Insert(new ActivityRecord
            {
                BatchId = batch, RuleName = "Notes", Action = "move", Status = ActivityStatus.Failed, SourcePath = Path.Combine(inbox, "b.txt"),
                Message = "The file is open in another program.",
            });
            model.RefreshActivity();
            model.LastRun = RunReport.FromRecords([.. store.RecordsInBatch(batch).Reverse()], [batch], "Approved items");

            var window = new MainWindow(model)
            {
                ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000,
            };
            window.Show();
            model.SimulateAll();
            PumpUntil(posted, () => !model.Busy && model.PreviewDetails.Count == 41 && !model.InspectingPreviews);
            Assert.Equal(41, model.PreviewDetails.Count);

            window.StageScene("preview-folded");
            window.UpdateLayout();
            Assert.Contains(Descendants<TextBlock>(window), text => text.Text == "41");
            Assert.Contains(Descendants<TextBlock>(window), text => text.Text.Contains("and 37 more", StringComparison.Ordinal)
                || text.Text.Contains("and 38 more", StringComparison.Ordinal));
            Assert.Contains(Descendants<Button>(window), button => button.Content as string == "See What Happened");

            window.StageScene("preview-attention");
            window.UpdateLayout();
            Assert.Contains(Descendants<TextBlock>(window), text => text.Text.StartsWith("1 item(s)", StringComparison.Ordinal));

            window.StageScene("activity-steps");
            window.UpdateLayout();
            Assert.NotEmpty(Descendants<DataGrid>(window));
            model.Section = AppSection.Activity;
            window.UpdateLayout();
            Assert.Contains(Descendants<TextBlock>(window), text => text.Text == "Export CSV…");

            window.Close();
            PresentationTraceSources.DataBindingSource.Listeners.Remove(bindingErrors);
            Assert.Empty(bindingErrors.Errors);
        }
    }

    private static void PumpUntil(System.Collections.Concurrent.ConcurrentQueue<Action> posted, Func<bool> done)
    {
        var watch = Stopwatch.StartNew();
        while (!done() && watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            while (posted.TryDequeue(out var action))
            {
                action();
            }

            Thread.Sleep(20);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }

    private static Rule EveryStepRule() => new(
        "Every step",
        new Condition.All(
        [
            new Condition.Name(new TextMatch { Contains = "x" }),
            new Condition.FileExtension(["pdf"]),
            new Condition.Kind(FileKind.Pdf),
            new Condition.Size(new NumberMatch { GreaterThan = 1_000 }),
            new Condition.Created(new DateMatch { Before = "2026-01-01" }),
            new Condition.Modified(new DateMatch { OlderThanDays = 3 }),
            new Condition.AgeDays(new NumberMatch { LessThan = 4 }),
            new Condition.Tag(new TagMatch { Lacks = "Red" }),
            new Condition.Color(ColorLabel.Green),
            new Condition.IsFolder(false),
            new Condition.Duplicate(true),
            new Condition.IsEmpty(false),
            new Condition.Not(new Condition.Any([new Condition.SourceUrl(new TextMatch { Glob = "*.example" })])),
        ]),
        [
            new RuleAction.Move("~/Documents", true, ConflictPolicy.Rename),
            new RuleAction.Copy("~/Documents", false, ConflictPolicy.Skip),
            new RuleAction.Rename("{name}", ConflictPolicy.RenameExisting),
            new RuleAction.AddTags(["A"]),
            new RuleAction.RemoveTags(["B"]),
            new RuleAction.SetColor(ColorLabel.Red),
            new RuleAction.Open(),
            new RuleAction.Archive("", ConflictPolicy.Rename),
            new RuleAction.Extract("", ConflictPolicy.Rename),
            new RuleAction.MakeAlias("~/Desktop"),
            new RuleAction.RunShortcut("Resize"),
            new RuleAction.Shell("Write-Output $env:TIDYUP_FILE"),
            new RuleAction.Trash(),
        ]);

    private static List<T> Descendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        List<T> found = [];
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                found.Add(match);
            }

            found.AddRange(Descendants<T>(child));
        }

        return found;
    }

    private static void OnStaThread(Action body)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception error)
            {
                failure = ExceptionDispatchInfo.Capture(error);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    private sealed class BindingErrorListener : TraceListener
    {
        public List<string> Errors { get; } = [];

        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message)
        {
            if (message is not null)
            {
                Errors.Add(message);
            }
        }
    }

    private sealed class NoOpener : IFileOpener
    {
        public void Open(string path)
        {
        }
    }
}
