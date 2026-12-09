using System.Diagnostics;
using System.IO;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Platform;
using TidyUpMyFiles.Core.Storage;
using TidyUpMyFiles.Core.Trash;
using TidyUpMyFiles.App.ViewModels;

namespace TidyUpMyFiles.App.Tests;

public sealed class AppModelTests : IDisposable
{
    private static readonly TimeSpan PollTimeout = TimeSpan.FromSeconds(8);

    private readonly object uiGate = new();
    private readonly List<AppModel> models = [];

    private string Root { get; } = Path.Combine(Path.GetTempPath(), $"TidyUpMyFilesAppTests-{Guid.NewGuid()}");

    private string Inbox => Path.Combine(Root, "Inbox");

    private string RulesFile => Path.Combine(Root, "rules.yaml");

    private string SettingsFile => Path.Combine(Root, "settings.yaml");

    public AppModelTests()
    {
        Directory.CreateDirectory(Inbox);
        new RulesStore(RulesFile).Save(new RulesConfig(Folders: [new WatchedFolder(Inbox)]));
    }

    /// <summary>Runs posted work under one lock, standing in for the UI thread.</summary>
    private AppModel NewModel()
    {
        var model = new AppModel(new AppModelOptions
        {
            RulesFile = RulesFile,
            SettingsFile = SettingsFile,
            DatabaseFile = Path.Combine(Root, "activity.sqlite"),
            Trash = new FolderTrash(Path.Combine(Root, "Trash")),
            TrashListing = new FolderTrashListing(Path.Combine(Root, "Trash")),
            Opener = new NoOpener(),

            // The sandbox is in the temp folder, inside the real AppData; protect a fake AppData instead.
            Guardrail = new SafetyGuard(Root, [Path.Combine(Root, "AppData")]),
            PostToUi = action =>
            {
                lock (uiGate)
                {
                    action();
                }
            },
        });
        models.Add(model);
        return model;
    }

    private T OnUi<T>(Func<T> read)
    {
        lock (uiGate)
        {
            return read();
        }
    }

    private void OnUi(Action action)
    {
        lock (uiGate)
        {
            action();
        }
    }

    private bool WaitUntil(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < PollTimeout)
        {
            if (OnUi(condition))
            {
                return true;
            }

            Thread.Sleep(25);
        }

        return OnUi(condition);
    }

    private static Rule MoveEverythingTo(string destination) =>
        new("All", new Condition.All([]), [new RuleAction.Move(destination, true, ConflictPolicy.Rename)], Mode: RuleMode.Live);

    private string MakeFile(string name)
    {
        var path = Path.Combine(Inbox, name);
        File.WriteAllText(path, "hello");
        return path;
    }

    private const string BrokenYaml = "folders:\n  - path: [unclosed\n";

    private static Rule NamedRule(string name) => new(name, new Condition.All([]), [new RuleAction.Trash()]);

    [Fact]
    public void AppModel_ReloadsRulesWhenFileChanges()
    {
        var model = NewModel();

        new RulesStore(RulesFile).Save(new RulesConfig(Folders: [new WatchedFolder(Inbox, Rules: [NamedRule("From the command line")])]));

        Assert.True(WaitUntil(() => model.Config.Folders.Single().Rules.Count == 1), "the outside change is loaded");
        Assert.Equal("From the command line", OnUi(() => model.Config.Folders[0].Rules[0].Name));
        Assert.Contains("changed outside the app", OnUi(() => model.Message), StringComparison.Ordinal);
    }

    [Fact]
    public void AppModel_DoesNotTreatItsOwnSaveAsAnOutsideChange()
    {
        var model = NewModel();

        OnUi(() => model.ReplaceConfig(new RulesConfig(Folders: [new WatchedFolder(Inbox, Rules: [NamedRule("Mine")])])));
        Thread.Sleep(1000);

        Assert.Null(OnUi(() => model.Message));
        Assert.Equal("Mine", new RulesStore(RulesFile).Load().Folders[0].Rules[0].Name);
    }

    private sealed class FakeKeyStore : IApiKeyStore
    {
        public Dictionary<AIProviderKind, string> Keys { get; } = [];

        public string? Read(AIProviderKind kind) => Keys.GetValueOrDefault(kind);

        public bool Save(AIProviderKind kind, string key)
        {
            if (key.Length > CredentialStore.MaxKeyLength)
            {
                return false;
            }

            Keys[kind] = key;
            return true;
        }

        public void Delete(AIProviderKind kind) => Keys.Remove(kind);
    }

    [Fact]
    public void AIKey_SavedOnlyInCredentialManager()
    {
        var keys = new FakeKeyStore();
        var model = NewModel();
        var ai = OnUi(() => new AIModel(model, keys));

        OnUi(() =>
        {
            ai.Provider = AIProviderKind.OpenAI;
            ai.SaveKey("sk-secret-123");
        });

        Assert.Equal("sk-secret-123", keys.Keys[AIProviderKind.OpenAI]);
        Assert.True(OnUi(() => ai.KeySaved));
        Assert.True(File.Exists(SettingsFile));
        Assert.DoesNotContain("sk-secret-123", File.ReadAllText(SettingsFile), StringComparison.Ordinal);

        OnUi(() => ai.SaveKey(new string('k', CredentialStore.MaxKeyLength + 1)));

        Assert.Equal("sk-secret-123", keys.Keys[AIProviderKind.OpenAI]);
        Assert.True(OnUi(() => ai.KeySaved));
        Assert.Contains("too long", OnUi(() => ai.KeyMessage), StringComparison.Ordinal);

        OnUi(ai.RemoveKey);
        Assert.False(OnUi(() => ai.KeySaved));
        Assert.Empty(keys.Keys);
    }

    [Fact]
    public void AllowScripts_DefaultsOff()
    {
        var model = NewModel();
        var declined = false;
        var general = OnUi(() => new GeneralModel(model, new TidyUpMyFiles.App.Platform.LaunchAtLogin($@"Software\TidyUpMyFilesTests\{Guid.NewGuid()}"))
        {
            ConfirmAllowScripts = () => !declined,
        });

        Assert.False(OnUi(() => general.AllowScripts));
        Assert.False(OnUi(() => model.Settings.AllowShellScripts));
        Assert.False(OnUi(() => general.AllowShortcuts));

        declined = true;
        OnUi(() => general.AllowScripts = true);
        Assert.False(OnUi(() => model.Settings.AllowShellScripts));

        declined = false;
        OnUi(() => general.AllowScripts = true);
        Assert.True(OnUi(() => model.Settings.AllowShellScripts));
    }

    [Fact]
    public void RescanMinutes_AcceptsOnlyTheSupportedRange()
    {
        var model = NewModel();
        var general = OnUi(() => new GeneralModel(model, new TidyUpMyFiles.App.Platform.LaunchAtLogin($@"Software\TidyUpMyFilesTests\{Guid.NewGuid()}")));

        OnUi(() => general.RescanMinutesText = "0");
        Assert.NotNull(OnUi(() => general.RescanMinutesError));
        Assert.Equal(15, OnUi(() => model.Settings.RescanMinutes));

        OnUi(() => general.RescanMinutesText = "5000");
        Assert.NotNull(OnUi(() => general.RescanMinutesError));

        OnUi(() => general.RescanMinutesText = "30");
        Assert.Null(OnUi(() => general.RescanMinutesError));
        Assert.Equal(30, OnUi(() => model.Settings.RescanMinutes));
    }

    [Fact]
    public void ImportExportRules_RoundTrip()
    {
        var model = NewModel();
        var exported = Path.Combine(Root, "shared.yaml");
        var original = new RulesConfig(Folders: [new WatchedFolder(Inbox, Rules: [NamedRule("Shared")])]);
        OnUi(() => model.ReplaceConfig(original));
        OnUi(() => model.ExportRules(exported));

        OnUi(() => model.ReplaceConfig(new RulesConfig(Folders: [])));
        OnUi(() => model.ImportRules(exported, replace: true));

        Assert.Equal("Shared", OnUi(() => model.Config.Folders.Single().Rules.Single().Name));
        Assert.Single(model.RulesBackups);
        Assert.Equal("Shared", new RulesStore(RulesFile).Load().Folders.Single().Rules.Single().Name);

        var broken = Path.Combine(Root, "broken.yaml");
        File.WriteAllText(broken, BrokenYaml);
        OnUi(() => model.ImportRules(broken, replace: true));
        Assert.Equal("Shared", OnUi(() => model.Config.Folders.Single().Rules.Single().Name));
        Assert.Contains("nothing changed", OnUi(() => model.Message), StringComparison.Ordinal);
    }

    [Fact]
    public void ImportRules_KeepsEveryBackup()
    {
        var model = NewModel();
        var first = Path.Combine(Root, "first.yaml");
        var second = Path.Combine(Root, "second.yaml");
        File.WriteAllText(first, RulesYaml.Encode(new RulesConfig(Folders: [new WatchedFolder(Inbox, Rules: [NamedRule("First")])])));
        File.WriteAllText(second, RulesYaml.Encode(new RulesConfig(Folders: [new WatchedFolder(Inbox, Rules: [NamedRule("Second")])])));
        OnUi(() => model.ReplaceConfig(new RulesConfig(Folders: [new WatchedFolder(Inbox, Rules: [NamedRule("Original")])])));

        OnUi(() => model.ImportRules(first, replace: true));
        OnUi(() => model.ImportRules(second, replace: true));

        var backups = OnUi(() => model.RulesBackups);
        Assert.Equal(2, backups.Count);
        Assert.Contains("Original", File.ReadAllText(backups[0]), StringComparison.Ordinal);
        Assert.Contains("First", File.ReadAllText(backups[1]), StringComparison.Ordinal);
    }

    [Fact]
    public void Confirmations_RefuseUntilAViewSetsThem()
    {
        var model = NewModel();
        var general = OnUi(() => new GeneralModel(model, new TidyUpMyFiles.App.Platform.LaunchAtLogin($@"Software\TidyUpMyFilesTests\{Guid.NewGuid()}")));
        OnUi(() => general.AllowScripts = true);
        Assert.False(OnUi(() => model.Settings.AllowShellScripts));

        var trash = OnUi(() => new SmartTrashModel(model));
        Assert.False(trash.Confirm("title", "text"));
    }

    [Theory]
    [InlineData("http://localhost:11434", true)]
    [InlineData("http://127.0.0.1:11434", true)]
    [InlineData("http://127.5.5.5", true)]
    [InlineData("http://[::1]:11434", true)]
    [InlineData("https://localhost.evil.com", false)]
    [InlineData("https://evil.com/localhost", false)]
    [InlineData("not an address", false)]
    public void IsLocalAddress_ComparesTheHostExactly(string endpoint, bool expected) =>
        Assert.Equal(expected, AIModel.IsLocalAddress(endpoint));

    [Fact]
    public void LaunchAtLogin_RefusesWhenTheAppPathIsUnknown()
    {
        var model = NewModel();
        var launch = new TidyUpMyFiles.App.Platform.LaunchAtLogin($@"Software\TidyUpMyFilesTests\{Guid.NewGuid()}");
        var general = OnUi(() => new GeneralModel(model, launch, () => ""));

        OnUi(() => general.LaunchAtLoginEnabled = true);

        Assert.False(launch.IsEnabled);
        Assert.NotNull(OnUi(() => general.LaunchMessage));
    }

    [Fact]
    public void AppModel_PauseStopsWatcher()
    {
        var model = NewModel();
        OnUi(model.StartWatching);
        Assert.True(WaitUntil(() => model.WatcherIsRunning), "watching starts");

        OnUi(model.TogglePause);

        Assert.True(OnUi(() => model.Paused));
        Assert.True(WaitUntil(() => !model.WatcherIsRunning), "pause stops the watcher");
        Assert.True(new SettingsStore(SettingsFile).Load().Paused, "pause is saved");

        OnUi(model.TogglePause);

        Assert.True(WaitUntil(() => model.WatcherIsRunning), "resume starts it again");
        Assert.False(new SettingsStore(SettingsFile).Load().Paused);
    }

    [Fact]
    public void AppModel_DisposeStopsWatchingAndClosesTheLog()
    {
        var model = NewModel();
        OnUi(model.StartWatching);
        Assert.True(WaitUntil(() => model.WatcherIsRunning));

        model.Dispose();

        Assert.False(model.WatcherIsRunning);
        File.Delete(Path.Combine(Root, "activity.sqlite"));
    }

    [Fact]
    public void AppModel_SaysWhenAnOutsideEditCannotBeRead()
    {
        var model = NewModel();

        File.WriteAllText(RulesFile, BrokenYaml);

        Assert.True(WaitUntil(() => model.Message?.Contains("can't be read", StringComparison.Ordinal) == true), "the problem is shown");
        Assert.Equal(Inbox, OnUi(() => model.Config.Folders.Single().Path));
    }

    [Fact]
    public void AppModel_KeepsAnUnreadableRulesFileBeforeSavingOverIt()
    {
        var model = NewModel();
        const string Broken = BrokenYaml;
        File.WriteAllText(RulesFile, Broken);

        OnUi(() => model.ReplaceConfig(new RulesConfig(Folders: [new WatchedFolder(Inbox, Rules: [NamedRule("Mine")])])));

        var kept = Directory.GetFiles(Root, "rules.unreadable-*.yaml");
        Assert.Single(kept);
        Assert.Equal(Broken, File.ReadAllText(kept[0]));
        Assert.Equal("Mine", new RulesStore(RulesFile).Load().Folders[0].Rules[0].Name);
        Assert.Contains(Path.GetFileName(kept[0]), OnUi(() => model.Message), StringComparison.Ordinal);
    }

    [Fact]
    public void AppModel_WatcherStillTidiesAfterACancelledRun()
    {
        var output = Path.Combine(Root, "Out");
        new RulesStore(RulesFile).Save(new RulesConfig(Folders: [new WatchedFolder(Inbox, Rules: [MoveEverythingTo(output)])]));
        new SettingsStore(SettingsFile).Save(new AppSettings { StableSeconds = 0.2 });
        var model = NewModel();
        OnUi(model.StartWatching);
        Assert.True(WaitUntil(() => model.WatcherIsRunning));

        OnUi(() =>
        {
            model.RunNowAll();
            model.CancelWork();
        });
        Assert.True(WaitUntil(() => !model.Busy), "the cancelled run ends");
        Thread.Sleep(300);
        MakeFile("arrived later.txt");

        Assert.True(WaitUntil(() => File.Exists(Path.Combine(output, "arrived later.txt"))), "the watcher still moves new files");
    }

    [Fact]
    public void AppModel_AISuggestionsWaitWhileBusy()
    {
        var model = NewModel();
        OnUi(() => model.Settings = model.Settings with { Ai = model.Settings.Ai with { Enabled = true } });

        OnUi(() =>
        {
            model.RunNowAll();
            model.RequestAISuggestions(model.Config.Folders[0]);
            Assert.StartsWith("Already busy", model.Message, StringComparison.Ordinal);
        });

        Assert.True(WaitUntil(() => !model.Busy));
    }

    [Fact]
    public void AppModel_RetriesAFailedSaveWhenClosing()
    {
        var model = NewModel();
        using (new FileStream(RulesFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            OnUi(() => model.ReplaceConfig(new RulesConfig(Folders: [new WatchedFolder(Inbox, Rules: [NamedRule("Mine")])])));
            Assert.StartsWith("Could not save rules", OnUi(() => model.Message), StringComparison.Ordinal);
        }

        model.Dispose();

        Assert.Equal("Mine", new RulesStore(RulesFile).Load().Folders[0].Rules[0].Name);
    }

    [Fact]
    public void AppModel_KeepsUnsavedEditsInAFileWhenTheLastSaveFails()
    {
        var model = NewModel();
        using (new FileStream(RulesFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            OnUi(() => model.ReplaceConfig(new RulesConfig(Folders: [new WatchedFolder(Inbox, Rules: [NamedRule("Mine")])])));
            model.Dispose();
        }

        var unsaved = Assert.Single(Directory.GetFiles(Root, "rules.unsaved-*.yaml"));
        Assert.Equal("Mine", new RulesStore(unsaved).Load().Folders[0].Rules[0].Name);
        Assert.Empty(new RulesStore(RulesFile).Load().Folders[0].Rules);
    }

    [Fact]
    public void AppModel_DisposeIsSafeToCallTwiceAndFromTwoThreads()
    {
        var model = NewModel();
        OnUi(model.StartWatching);

        var other = new Thread(model.Dispose);
        other.Start();
        model.Dispose();
        other.Join();
        model.Dispose();

        Assert.False(model.WatcherIsRunning);
    }

    [Fact]
    public void AddTemplate_AddsInPreviewMode()
    {
        var model = NewModel();
        var template = Templates.All.First(candidate => candidate.Id == "pdf");
        var card = OnUi(() => new TemplateCardModel(model, template, target: Inbox));

        OnUi(card.Add);

        var added = OnUi(() => model.Config.Folders.Single().Rules.Single());
        Assert.Equal(RuleMode.Preview, added.Mode);
        Assert.Equal("pdf", added.TemplateId);
        Assert.True(OnUi(() => card.AddedHere));
        Assert.True(WaitUntil(() => File.Exists(RulesFile) && new RulesStore(RulesFile).Load().Folders[0].Rules.Count == 1));
        Assert.Equal(RuleMode.Preview, new RulesStore(RulesFile).Load().Folders[0].Rules[0].Mode);
    }

    private (AppModel Model, RulesListModel Rules) OpenInbox(Func<string, bool>? confirm = null)
    {
        var model = NewModel();
        var rules = OnUi(() => new RulesListModel(model) { ConfirmMakeAllLive = confirm });
        OnUi(() => rules.SelectFolder(model.Config.Folders[0].Id));
        return (model, rules);
    }

    private static SelectableTemplateModel Card(RulesListModel rules, string id) =>
        rules.FolderDetail!.Gallery.Single(card => card.Template.Id == id);

    private static Rule PreviewRule(string name, bool enabled = true) =>
        new(name, new Condition.FileExtension(["pdf"]), [new RuleAction.Trash()], Enabled: enabled);

    [Fact]
    public void AddSelected_AddsTickedRulesInPreviewAndClearsTicks()
    {
        var (model, rules) = OpenInbox();

        OnUi(() =>
        {
            Card(rules, "pdf").IsSelected = true;
            Card(rules, "images").IsSelected = true;
        });
        Assert.Equal("Add 2 Rules", OnUi(() => rules.FolderDetail!.AddSelectedTitle));
        OnUi(() => rules.FolderDetail!.AddSelectedCommand.Execute(null));

        var added = OnUi(() => model.Config.Folders.Single().Rules);
        Assert.Equal(Templates.All.Select(template => template.Id).Where(id => id is "pdf" or "images"), added.Select(rule => rule.TemplateId));
        Assert.All(added, rule => Assert.Equal(RuleMode.Preview, rule.Mode));
        Assert.Equal(0, OnUi(() => rules.FolderDetail!.SelectedCount));
        Assert.Equal($"Added 2 rules to {PathTools.ForDisplay(Inbox)} in preview mode. Use Make All Live when the preview looks right.",
            OnUi(() => model.Message));
    }

    [Fact]
    public void SelectAll_SkipsRulesAlreadyHere()
    {
        var (model, rules) = OpenInbox();
        OnUi(() => model.Install(Templates.All.First(template => template.Id == "pdf"), Inbox));

        OnUi(() => rules.FolderDetail!.SelectAllCommand.Execute(null));

        Assert.Equal(Templates.All.Count - 1, OnUi(() => rules.FolderDetail!.SelectedCount));
        Assert.False(OnUi(() => Card(rules, "pdf").IsSelected));
        OnUi(() => Card(rules, "pdf").IsSelected = true);
        Assert.False(OnUi(() => Card(rules, "pdf").IsSelected));
        OnUi(() => rules.FolderDetail!.DeselectAllCommand.Execute(null));
        Assert.Equal(0, OnUi(() => rules.FolderDetail!.SelectedCount));
        Assert.False(OnUi(() => rules.FolderDetail!.AddSelectedCommand.CanExecute(null)));
    }

    [Fact]
    public void Ticks_SurviveARulesReload()
    {
        var (_, rules) = OpenInbox();
        OnUi(() => Card(rules, "images").IsSelected = true);

        new RulesStore(RulesFile).Save(new RulesConfig(Folders: [new WatchedFolder(Inbox, Rules: [NamedRule("From the command line")])]));

        Assert.True(WaitUntil(() => rules.FolderDetail?.Saved.Rules.Count == 1), "the outside change is loaded");
        Assert.True(OnUi(() => Card(rules, "images").IsSelected));
        Assert.Equal(1, OnUi(() => rules.FolderDetail!.SelectedCount));
    }

    [Fact]
    public void FolderPage_KeepsSavingAfterAReloadThatChangedAnotherFolder()
    {
        var other = Path.Combine(Root, "Other");
        Directory.CreateDirectory(other);
        var (model, rules) = OpenInbox();
        OnUi(() => Card(rules, "images").IsSelected = true);

        new RulesStore(RulesFile).Save(new RulesConfig(Folders: [new WatchedFolder(Inbox), new WatchedFolder(other)]));
        Assert.True(WaitUntil(() => model.Config.Folders.Count == 2), "the outside change is loaded");
        OnUi(() => rules.FolderDetail!.Enabled = false);

        Assert.False(OnUi(() => model.Config.Folders[0].Enabled));
        Assert.True(OnUi(() => Card(rules, "images").IsSelected));
    }

    [Fact]
    public void AddSelected_TurnsOffWhenAReloadAddsTheTickedRule()
    {
        var (model, rules) = OpenInbox();
        OnUi(() => Card(rules, "pdf").IsSelected = true);
        var buttonAsked = 0;
        OnUi(() => rules.FolderDetail!.AddSelectedCommand.CanExecuteChanged += (_, _) => buttonAsked++);
        var withPdf = Templates.Install(Templates.All.First(template => template.Id == "pdf"), new RulesConfig(Folders: [new WatchedFolder(Inbox)]), Inbox).Config;

        new RulesStore(RulesFile).Save(withPdf);

        Assert.True(WaitUntil(() => model.Config.Folders[0].Rules.Count == 1), "the outside change is loaded");
        Assert.Equal(0, OnUi(() => rules.FolderDetail!.SelectedCount));
        Assert.False(OnUi(() => rules.FolderDetail!.AddSelectedCommand.CanExecute(null)));
        Assert.True(OnUi(() => buttonAsked) > 0, "the Add button is told to check again");
    }

    [Fact]
    public void AddedCard_ShowsAsTickedButNotSelected()
    {
        var (model, rules) = OpenInbox();
        OnUi(() => model.Install(Templates.All.First(template => template.Id == "pdf"), Inbox));

        Assert.True(OnUi(() => Card(rules, "pdf").IsChecked));
        Assert.False(OnUi(() => Card(rules, "pdf").IsSelected));
        OnUi(() => Card(rules, "pdf").IsChecked = false);
        Assert.True(OnUi(() => Card(rules, "pdf").IsChecked));
        OnUi(() => Card(rules, "images").IsChecked = true);
        Assert.True(OnUi(() => Card(rules, "images").IsSelected));
    }

    [Fact]
    public void FolderPage_ShowsShortTextsWithTheFullOnesOnHover()
    {
        var (model, rules) = OpenInbox();
        OnUi(() => model.Install(Templates.All.First(template => template.Id == "pdf"), Inbox));

        Assert.Equal("Ready-made rules for Inbox", OnUi(() => rules.FolderDetail!.ReadyMadeTitle));
        Assert.Equal(PathTools.ForDisplay(Inbox), OnUi(() => rules.FolderDetail!.ReadyMadeToolTip));
        Assert.Equal(Templates.FolderPageDetail(Templates.All.First(template => template.Id == "images")), OnUi(() => Card(rules, "images").Detail));
        Assert.StartsWith($"Images in {PathTools.ForDisplay(Inbox)} → ", OnUi(() => Card(rules, "images").FullDetail), StringComparison.Ordinal);
        Assert.Equal("In Inbox", OnUi(() => Card(rules, "pdf").Card.UsedInText));
    }

    [Fact]
    public void StartPageCard_NamesTheFolderShortlyOnItsButton()
    {
        var model = NewModel();
        var card = OnUi(() => new TemplateCardModel(model, Templates.All.First(template => template.Id == "images"), target: null));

        Assert.Equal("Add to Downloads", card.AddTitle);
        Assert.Equal($"Add Images to {PathTools.ForDisplay(@"~\Downloads")}", card.AddName);
    }

    [Fact]
    public void RuleEditor_OffersMakeAllLiveForItsFolder()
    {
        string? asked = null;
        var (model, rules) = OpenInbox(question =>
        {
            asked = question;
            return true;
        });
        OnUi(() => model.ReplaceConfig(new RulesConfig(Folders: [model.Config.Folders[0] with { Rules = [PreviewRule("A"), PreviewRule("B")] }])));
        OnUi(() => rules.SelectRule(model.Config.Folders[0].Id, model.Config.Folders[0].Rules[0].Id));

        Assert.True(OnUi(() => rules.Editor!.HasFolderPreviewRules));
        Assert.Equal("2 rules in Inbox are in preview", OnUi(() => rules.Editor!.FolderPreviewText));
        OnUi(() => rules.Editor!.MakeAllLiveCommand.Execute(null));

        Assert.Equal($"2 rules will start moving files in {PathTools.ForDisplay(Inbox)}. Make them live?", asked);
        Assert.All(OnUi(() => model.Config.Folders[0].Rules), rule => Assert.Equal(RuleMode.Live, rule.Mode));
        Assert.False(OnUi(() => rules.Editor!.HasFolderPreviewRules));
    }

    [Fact]
    public void RuleEditor_PreviewCountFollowsChangesToOtherRules()
    {
        var (model, rules) = OpenInbox(_ => true);
        OnUi(() => model.ReplaceConfig(new RulesConfig(Folders: [model.Config.Folders[0] with { Rules = [PreviewRule("A"), PreviewRule("B")] }])));
        var folderId = OnUi(() => model.Config.Folders[0].Id);
        OnUi(() => rules.SelectRule(folderId, model.Config.Folders[0].Rules[0].Id));
        var editor = OnUi(() => rules.Editor!);
        var told = 0;
        editor.PropertyChanged += (_, e) => told += e.PropertyName == nameof(RuleEditorModel.FolderPreviewText) ? 1 : 0;

        OnUi(() => rules.UpdateRule(folderId, model.Config.Folders[0].Rules[1] with { Mode = RuleMode.Live }));

        Assert.Same(editor, OnUi(() => rules.Editor));
        Assert.Equal("1 rule in Inbox is in preview", OnUi(() => editor.FolderPreviewText));
        Assert.True(told > 0, "the editor tells its view the count changed");
    }

    [Fact]
    public void RuleRowMenu_OffersMakeAllLiveForItsFolder()
    {
        var (model, rules) = OpenInbox(_ => true);
        OnUi(() => model.ReplaceConfig(new RulesConfig(Folders: [model.Config.Folders[0] with { Rules = [PreviewRule("A"), PreviewRule("B")] }])));
        var row = OnUi(() => rules.Rows.OfType<RuleRowModel>().Last());

        Assert.Equal("Make All Live in Inbox", row.MakeAllLiveTitle);
        OnUi(() => row.MakeAllLiveCommand.Execute(null));

        Assert.All(OnUi(() => model.Config.Folders[0].Rules), rule => Assert.Equal(RuleMode.Live, rule.Mode));
        Assert.False(OnUi(() => rules.Rows.OfType<RuleRowModel>().Last().MakeAllLiveCommand.CanExecute(null)));
    }

    [Fact]
    public void MakeAllLive_AsksFirst_DecliningChangesNothing()
    {
        string? asked = null;
        var (model, rules) = OpenInbox(question =>
        {
            asked = question;
            return false;
        });
        OnUi(() => model.ReplaceConfig(new RulesConfig(Folders:
            [model.Config.Folders[0] with { Rules = [PreviewRule("A"), PreviewRule("B"), PreviewRule("Off", enabled: false)] }])));
        var before = OnUi(() => model.Config);

        Assert.Equal("Make All Live (2 in preview)", OnUi(() => rules.FolderDetail!.MakeAllLiveTitle));
        OnUi(() => rules.FolderDetail!.MakeAllLiveCommand.Execute(null));

        Assert.Equal($"2 rules will start moving files in {PathTools.ForDisplay(Inbox)}. Make them live?", asked);
        Assert.Equal(before, OnUi(() => model.Config));
    }

    [Fact]
    public void MakeAllLive_TouchesOnlyThisFolder()
    {
        var other = Path.Combine(Root, "Other");
        Directory.CreateDirectory(other);
        var (model, rules) = OpenInbox(_ => true);
        OnUi(() => model.ReplaceConfig(new RulesConfig(Folders:
        [
            model.Config.Folders[0] with { Rules = [PreviewRule("A"), PreviewRule("B"), PreviewRule("Off", enabled: false)] },
            new WatchedFolder(other, Rules: [PreviewRule("Elsewhere")]),
        ])));

        OnUi(() => rules.FolderDetail!.MakeAllLiveCommand.Execute(null));

        var folders = OnUi(() => model.Config.Folders);
        Assert.Equal([RuleMode.Live, RuleMode.Live, RuleMode.Preview], folders[0].Rules.Select(rule => rule.Mode));
        Assert.False(folders[0].Rules[2].Enabled);
        Assert.Equal(RuleMode.Preview, folders[1].Rules.Single().Mode);
        Assert.False(OnUi(() => rules.FolderDetail!.HasPreviewRules));
        Assert.Equal($"Made 2 rules live in {PathTools.ForDisplay(Inbox)}. Every step is logged and can be undone.", OnUi(() => model.Message));
    }

    [Fact]
    public void FolderRowMakeAllLive_AsksTheSameQuestionForThatFolder()
    {
        string? asked = null;
        var (model, rules) = OpenInbox(question =>
        {
            asked = question;
            return true;
        });
        OnUi(() => model.ReplaceConfig(new RulesConfig(Folders: [model.Config.Folders[0] with { Rules = [PreviewRule("A")] }])));
        var row = OnUi(() => rules.Rows.OfType<FolderRowModel>().Single());

        Assert.True(OnUi(() => row.MakeAllLiveCommand.CanExecute(null)));
        OnUi(() => row.MakeAllLiveCommand.Execute(null));

        Assert.Equal($"1 rule will start moving files in {PathTools.ForDisplay(Inbox)}. Make it live?", asked);
        Assert.Equal(RuleMode.Live, OnUi(() => model.Config.Folders[0].Rules[0].Mode));
        Assert.False(OnUi(() => rules.Rows.OfType<FolderRowModel>().Single().MakeAllLiveCommand.CanExecute(null)));
    }

    [Fact]
    public void EditRule_SavesToRulesYaml()
    {
        var model = NewModel();
        var rules = OnUi(() => new RulesListModel(model));
        var folderId = OnUi(() => model.Config.Folders[0].Id);

        OnUi(() =>
        {
            rules.SelectFolder(folderId);
            rules.AddRule();
            var editor = rules.Editor!;
            editor.Name = "Invoices";
            editor.IsLive = true;
            var group = (GroupConditionModel)editor.Condition.Node;
            var leaf = (LeafConditionModel)group.Children.Single();
            leaf.Type = LeafType.Name;
            var text = (TextFieldsModel)leaf.Fields;
            text.Operator = TextOperator.StartsWith;
            text.Value = "Invoice";
            var move = (DestinationFieldsModel)editor.Actions.Items.Single().Fields;
            move.Destination = System.IO.Path.Combine(PathTools.HomeDirectory, "Documents", "Invoices");
        });

        Assert.True(WaitUntil(() => new RulesStore(RulesFile).Load().Folders[0].Rules is [{ Name: "Invoices" } rule]
            && rule.Actions[0] is RuleAction.Move { Destination: @"~\Documents\Invoices" }), "the edit reaches rules.yaml");
        var saved = new RulesStore(RulesFile).Load().Folders[0].Rules[0];
        Assert.Equal(RuleMode.Live, saved.Mode);
        Assert.Equal(new Condition.All([new Condition.Name(new TextMatch { StartsWith = "Invoice" })]), saved.Condition);
    }

    [Fact]
    public void ReorderRules_KeepsOrderInFile()
    {
        new RulesStore(RulesFile).Save(new RulesConfig(Folders:
            [new WatchedFolder(Inbox, Rules: [NamedRule("A"), NamedRule("B"), NamedRule("C")])]));
        var model = NewModel();
        var rules = OnUi(() => new RulesListModel(model));
        var folder = OnUi(() => model.Config.Folders[0]);

        OnUi(() =>
        {
            rules.SelectRule(folder.Id, folder.Rules[2].Id);
            rules.MoveSelected(-1);
            rules.MoveSelected(-1);
            rules.MoveSelected(-1);
        });

        Assert.True(WaitUntil(() => string.Concat(new RulesStore(RulesFile).Load().Folders[0].Rules.Select(rule => rule.Name)) == "CAB"),
            "the new order reaches rules.yaml");
        Assert.Equal(folder.Rules[2].Id, OnUi(() => rules.Editor?.RuleId));
    }

    [Fact]
    public void EditRule_RefusedDestinationIsNotSaved()
    {
        var model = NewModel();
        var rules = OnUi(() => new RulesListModel(model));
        var folderId = OnUi(() => model.Config.Folders[0].Id);
        var offLimits = Path.Combine(Root, "AppData", "Roaming");

        var error = OnUi(() =>
        {
            rules.SelectFolder(folderId);
            rules.AddRule();
            var move = (DestinationFieldsModel)rules.Editor!.Actions.Items.Single().Fields;
            move.Destination = offLimits;
            return move.Error;
        });

        Assert.Equal(AppModel.OffLimitsMessage, error);
        OnUi(model.SaveConfigNow);
        var saved = new RulesStore(RulesFile).Load().Folders[0].Rules.Single();
        Assert.Equal(@"~\Pictures", ((RuleAction.Move)saved.Actions[0]).Destination);
    }

    [Fact]
    public void RemoveSelected_RemovesTheRuleAndSelectsItsFolder()
    {
        new RulesStore(RulesFile).Save(new RulesConfig(Folders: [new WatchedFolder(Inbox, Rules: [NamedRule("A"), NamedRule("B")])]));
        var model = NewModel();
        var rules = OnUi(() => new RulesListModel(model));
        var folder = OnUi(() => model.Config.Folders[0]);

        OnUi(() =>
        {
            rules.SelectRule(folder.Id, folder.Rules[0].Id);
            rules.RemoveSelected();
        });

        Assert.Equal(["B"], OnUi(() => model.Config.Folders[0].Rules.Select(rule => rule.Name).ToArray()));
        Assert.NotNull(OnUi(() => rules.FolderDetail));
        Assert.Null(OnUi(() => rules.Editor));
    }

    [Fact]
    public void Overview_OneButtonFollowsTheStage()
    {
        var model = NewModel();
        using var overview = OnUi(() => new OverviewModel(model));

        Assert.Equal(OverviewStage.Scan, OnUi(() => overview.Stage));
        Assert.Equal("Scan", OnUi(() => overview.OrbTitle));

        OnUi(() => model.Config = model.Config with { Folders = [] });
        Assert.Equal(OverviewStage.Setup, OnUi(() => overview.Stage));
        Assert.Equal("Let's set up your first folder.", OnUi(() => overview.Headline));

        OnUi(() => overview.OrbCommand.Execute(null));
        Assert.Equal(0, OnUi(() => model.MissingRecommendedCount));
    }

    [Fact]
    public void Overview_OrbBreathesOnlyWhileWaitingWithAnimationsOn()
    {
        var output = Path.Combine(Root, "Out");
        new RulesStore(RulesFile).Save(new RulesConfig(Folders: [new WatchedFolder(Inbox, Rules: [MoveByExtension("txt", output, RuleMode.Preview)])]));
        MakeFile("a.txt");
        var model = NewModel();
        var preview = OnUi(() => new PreviewModel(model));
        using var overview = OnUi(() => new OverviewModel(model, animationsEnabled: () => true));
        using var still = OnUi(() => new OverviewModel(model, animationsEnabled: () => false));

        Assert.True(OnUi(() => overview.OrbBreathes), "the Scan button breathes while it waits");
        Assert.False(OnUi(() => still.OrbBreathes), "no breathing when Windows animation effects are off");

        OnUi(() =>
        {
            model.SimulateAll();
            Assert.True(overview.IsWorking);
            Assert.False(overview.OrbBreathes, "no breathing while busy");
            Assert.Null(overview.OrbGlyph);
            Assert.True(overview.OrbShowsRing || overview.OrbShowsSpinner, "busy shows a progress ring or a spinner");
        });
        Assert.True(WaitUntil(() => !model.Busy && preview.Groups.Count == 1));
        Assert.True(OnUi(() => overview.OrbBreathes), "See results breathes too");

        OnUi(preview.RunAll);
        Assert.True(WaitUntil(() => !model.Busy && model.LastRun is not null && model.Previews.Count == 0));
        Assert.Equal(OverviewStage.Done, OnUi(() => overview.Stage));
        Assert.False(OnUi(() => overview.OrbBreathes), "no breathing once everything is tidy");
    }

    [Fact]
    public void EditRule_RenameLeavesConditionUntouchedInFile()
    {
        Condition unusual = new Condition.All(
        [
            new Condition.Size(new NumberMatch { GreaterThan = 1e6, LessThan = 9e6 }),
            new Condition.AgeDays(new NumberMatch { AtMost = 3 }),
            new Condition.Name(new TextMatch { StartsWith = "Inv", EndsWith = ".pdf" }),
            new Condition.Tag(new TagMatch { Has = "A", Lacks = "B" }),
            new Condition.Modified(new DateMatch { OlderThanDays = 7, NewerThanDays = 30 }),
        ]);
        var original = new RulesConfig(Folders: [new WatchedFolder(Inbox, Rules: [new Rule("Old name", unusual, [new RuleAction.Trash()])])]);
        new RulesStore(RulesFile).Save(original);
        var expected = File.ReadAllText(RulesFile).Replace("Old name", "New name", StringComparison.Ordinal);
        var model = NewModel();
        var rules = OnUi(() => new RulesListModel(model));
        var folder = OnUi(() => model.Config.Folders[0]);

        OnUi(() =>
        {
            rules.SelectRule(folder.Id, folder.Rules[0].Id);
            rules.Editor!.Name = "New name";
            rules.Editor.IsLive = true;
            rules.Editor.IsLive = false;
            model.SaveConfigNow();
        });

        Assert.Equal(expected, File.ReadAllText(RulesFile));
    }

    [Fact]
    public void EditRule_HalfTypedDestinationNeverReachesTheWatcher()
    {
        var output = Path.Combine(Root, "Out");
        var half = Path.Combine(Root, "Half");
        new RulesStore(RulesFile).Save(new RulesConfig(Folders: [new WatchedFolder(Inbox, Rules: [MoveEverythingTo(output)])]));
        new SettingsStore(SettingsFile).Save(new AppSettings { StableSeconds = 0.2 });
        var model = NewModel();
        var rules = OnUi(() => new RulesListModel(model));
        OnUi(model.StartWatching);
        Assert.True(WaitUntil(() => model.WatcherIsRunning));

        OnUi(() =>
        {
            var folder = model.Config.Folders[0];
            rules.SelectRule(folder.Id, folder.Rules[0].Id);
            var move = (DestinationFieldsModel)rules.Editor!.Actions.Items[0].Fields;
            move.Destination = half;
            move.Destination = Path.Combine(Root, "AppData", "Roaming");
        });
        MakeFile("arrived.txt");

        Assert.True(WaitUntil(() => File.Exists(Path.Combine(output, "arrived.txt"))), "the saved rule still applies");
        Assert.False(Directory.Exists(half));
        Thread.Sleep(1000);
        Assert.Equal(output, ((RuleAction.Move)new RulesStore(RulesFile).Load().Folders[0].Rules[0].Actions[0]).Destination);
    }

    private static Rule MoveByExtension(string extension, string destination, RuleMode mode) =>
        new($"{extension} files", new Condition.FileExtension([extension]),
            [new RuleAction.Move(destination, true, ConflictPolicy.Rename)], Mode: mode);

    [Fact]
    public void ApprovePreview_RunsAndRecords()
    {
        var output = Path.Combine(Root, "Out");
        new RulesStore(RulesFile).Save(new RulesConfig(Folders: [new WatchedFolder(Inbox, Rules: [MoveByExtension("txt", output, RuleMode.Preview)])]));
        MakeFile("a.txt");
        MakeFile("b.txt");
        var model = NewModel();
        var preview = OnUi(() => new PreviewModel(model));
        OnUi(model.SimulateAll);
        Assert.True(WaitUntil(() => preview.Groups.Sum(group => group.Rows.Count) == 2), "both waiting items are listed");
        Assert.Equal(PreviewText.Abbreviated(output), OnUi(() => preview.Groups.Single().Title));

        OnUi(() =>
        {
            preview.RunAll();
            Assert.True(model.Busy, "the run happens off the UI thread");
        });

        Assert.True(WaitUntil(() => !model.Busy && model.LastRun is not null), "the run finishes and is reported");
        Assert.True(File.Exists(Path.Combine(output, "a.txt")));
        Assert.True(File.Exists(Path.Combine(output, "b.txt")));
        Assert.Equal(2, OnUi(() => model.Records(new ActivityQuery { Status = ActivityStatus.Done }).Count));
        Assert.True(WaitUntil(() => preview.Groups.Count == 0), "approved items leave the list");
        Assert.Equal("approved", model.Organizer!.Store.Runs()[0].Trigger);
    }

    [Fact]
    public void PreviewFolding_SurvivesRescan()
    {
        var textOut = Path.Combine(Root, "TextOut");
        var pdfOut = Path.Combine(Root, "PdfOut");
        new RulesStore(RulesFile).Save(new RulesConfig(Folders:
            [new WatchedFolder(Inbox, Rules: [MoveByExtension("txt", textOut, RuleMode.Preview), MoveByExtension("pdf", pdfOut, RuleMode.Preview)])]));
        for (var index = 0; index < 18; index++)
        {
            MakeFile($"note {index}.txt");
            MakeFile($"paper {index}.pdf");
        }

        var model = NewModel();
        var preview = OnUi(() => new PreviewModel(model));
        OnUi(model.SimulateAll);
        Assert.True(WaitUntil(() => preview.Groups.Count == 2 && !model.Busy && !model.InspectingPreviews));
        Assert.True(OnUi(() => preview.Groups.All(group => group.IsCollapsed)), "a big list opens folded");

        OnUi(() => preview.Groups.Single(group => group.Title == PreviewText.Abbreviated(textOut)).ToggleCollapse());
        MakeFile("new arrival.txt");
        OnUi(model.SimulateAll);
        Assert.True(WaitUntil(() => !model.Busy && !model.InspectingPreviews && preview.Groups.Any(group => group.Title == PreviewText.Abbreviated(textOut) && group.Count == 19)));

        OnUi(() =>
        {
            Assert.False(preview.Groups.Single(group => group.Title == PreviewText.Abbreviated(textOut)).IsCollapsed, "what was unfolded stays unfolded");
            Assert.True(preview.Groups.Single(group => group.Title == PreviewText.Abbreviated(pdfOut)).IsCollapsed, "what was folded stays folded");
        });
    }

    [Fact]
    public void UndoRun_FromActivity()
    {
        var output = Path.Combine(Root, "Out");
        new RulesStore(RulesFile).Save(new RulesConfig(Folders: [new WatchedFolder(Inbox, Rules: [MoveByExtension("txt", output, RuleMode.Live)])]));
        MakeFile("a.txt");
        MakeFile("b.txt");
        var model = NewModel();
        var activity = OnUi(() => new ActivityModel(model));
        OnUi(model.RunNowAll);
        Assert.True(WaitUntil(() => !model.Busy && model.LastRun is not null));
        var card = OnUi(() => Assert.Single(activity.Runs));
        Assert.True(card.CanUndo);

        OnUi(() =>
        {
            card.Undo();
            Assert.True(model.Busy, "undoing a run happens off the UI thread");
        });

        Assert.True(WaitUntil(() => !model.Busy));
        Assert.True(File.Exists(Path.Combine(Inbox, "a.txt")));
        Assert.True(File.Exists(Path.Combine(Inbox, "b.txt")));
        Assert.Equal(2, OnUi(() => model.Records(new ActivityQuery { Status = ActivityStatus.Undone }).Count));
        Assert.False(OnUi(() => activity.Runs[0].CanUndo));
    }

    [Fact]
    public void ExportCsv_WritesAllRows()
    {
        var model = NewModel();
        var store = model.Organizer!.Store;
        var batch = store.BeginBatch("run now", Inbox);
        for (var index = 0; index < 650; index++)
        {
            store.Insert(new ActivityRecord
            {
                BatchId = batch, RuleName = "R", Action = "move", SourcePath = Path.Combine(Inbox, $"f{index}.txt"),
                Status = index % 10 == 0 ? ActivityStatus.Failed : ActivityStatus.Done, Message = index == 0 ? "a, \"quoted\" note" : "",
            });
        }

        var activity = OnUi(() => new ActivityModel(model));
        var file = Path.Combine(Root, "export.csv");
        OnUi(() =>
        {
            activity.ExportCsv(file);
            Assert.True(model.Busy, "exporting happens off the UI thread");
        });

        Assert.True(WaitUntil(() => !model.Busy));
        var bytes = File.ReadAllBytes(file);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Equal(651, File.ReadAllLines(file).Length);
        Assert.Contains("\"a, \"\"quoted\"\" note\"", File.ReadAllText(file), StringComparison.Ordinal);
        Assert.Contains("Exported 650 step(s)", OnUi(() => model.Message), StringComparison.Ordinal);

        OnUi(() => activity.Status = ActivityStatus.Failed);
        var failedOnly = Path.Combine(Root, "failed.csv");
        OnUi(() => activity.ExportCsv(failedOnly));
        Assert.True(WaitUntil(() => !model.Busy));
        Assert.Equal(66, File.ReadAllLines(failedOnly).Length);
    }

    [Fact]
    public void WatchFolder_AlreadyWatchedFolderIsSelectedNotAddedTwice()
    {
        var model = NewModel();
        var rules = OnUi(() => new RulesListModel(model));
        var existing = OnUi(() => model.Config.Folders[0]);

        OnUi(() => model.WatchFolder(Inbox.Replace('\\', '/').ToUpperInvariant()));

        Assert.Single(OnUi(() => model.Config.Folders));
        Assert.Contains("already watched", OnUi(() => model.Message), StringComparison.Ordinal);
        Assert.Equal(AppSection.Rules, OnUi(() => model.Section));
        Assert.Equal(existing.Id, OnUi(() => rules.FolderDetail?.FolderId));
    }

    [Fact]
    public void WatchFolder_NewFolderIsAdded()
    {
        var model = NewModel();
        var other = Path.Combine(Root, "Other");
        Directory.CreateDirectory(other);

        OnUi(() => model.WatchFolder(other));

        Assert.Equal(other, OnUi(() => model.Config.Folders[^1].Path));
    }

    [Fact]
    public void Load_KeepsRepeatedFoldersAndWarns()
    {
        new RulesStore(RulesFile).Save(new RulesConfig(Folders:
            [new WatchedFolder(Inbox, Rules: [NamedRule("A")]), new WatchedFolder(Inbox.Replace('\\', '/'), Rules: [NamedRule("B")])]));

        var model = NewModel();
        var rules = OnUi(() => new RulesListModel(model));

        Assert.Equal(2, OnUi(() => model.Config.Folders.Count));
        var warning = OnUi(() => model.RepeatedFoldersWarning);
        Assert.NotNull(warning);
        Assert.Contains(Inbox, warning, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(warning, OnUi(() => model.Message));
        Assert.Equal(warning, OnUi(() => rules.RepeatedFoldersWarning));
    }

    [Fact]
    public void DisplayedFolderPathsUseBackslashes()
    {
        new RulesStore(RulesFile).Save(new RulesConfig(Folders: [new WatchedFolder(Inbox.Replace('\\', '/'))]));
        var model = NewModel();
        var rules = OnUi(() => new RulesListModel(model));

        var row = OnUi(() => rules.Rows.OfType<FolderRowModel>().Single());

        Assert.Equal(Inbox, row.Path);
        Assert.Equal(Inbox.Replace('\\', '/'), OnUi(() => model.Config.Folders[0].Path));
    }

    public void Dispose()
    {
        models.ForEach(model => model.Dispose());
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }

    private sealed class NoOpener : IFileOpener
    {
        public void Open(string path)
        {
        }
    }
}
