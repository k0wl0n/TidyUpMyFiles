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

            model.Section = AppSection.Overview;
            window.UpdateLayout();
            Assert.Contains(Descendants<TextBlock>(window), text => text.Text == "Ready when you are.");

            window.Close();
            PresentationTraceSources.DataBindingSource.Listeners.Remove(bindingErrors);
            Assert.Empty(bindingErrors.Errors);
        });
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
