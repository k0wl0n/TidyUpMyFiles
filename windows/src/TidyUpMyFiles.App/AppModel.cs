using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows.Threading;
using Microsoft.Win32;
using TidyUpMyFiles.App.ViewModels;
using TidyUpMyFiles.Core.AI;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Execution;
using TidyUpMyFiles.Core.Model;
using TidyUpMyFiles.Core.Platform;
using TidyUpMyFiles.Core.Storage;
using TidyUpMyFiles.Core.Trash;
using TidyUpMyFiles.Core.Watch;

namespace TidyUpMyFiles.App;

/// <summary>Where the model keeps its files and how it reaches the UI thread.</summary>
public sealed record AppModelOptions
{
    public required string RulesFile { get; init; }

    public required string SettingsFile { get; init; }

    public required string DatabaseFile { get; init; }

    public string? LogsDirectory { get; init; }

    public required ITrashProvider Trash { get; init; }

    public required ITrashListing TrashListing { get; init; }

    public required IFileOpener Opener { get; init; }

    public SafetyGuard? Guardrail { get; init; }

    /// <summary>Runs an action on the UI thread later. It must never block the caller.</summary>
    public required Action<Action> PostToUi { get; init; }

    /// <summary>Screenshot checks: nothing is saved, rules.yaml is not watched and folders are never watched.</summary>
    public bool ReadOnly { get; init; }

    public static AppModelOptions ForThisUser(Dispatcher dispatcher, bool readOnly) => new()
    {
        RulesFile = AppPaths.RulesFile,
        SettingsFile = AppPaths.SettingsFile,
        DatabaseFile = AppPaths.DatabaseFile,
        LogsDirectory = AppPaths.LogsDirectory,
        Trash = AppPaths.DefaultTrash(),
        TrashListing = AppPaths.DefaultTrashListing(),
        Opener = new SystemOpener(),
        PostToUi = action => dispatcher.BeginInvoke(action),
        ReadOnly = readOnly,
    };
}

public sealed record RuleRef(string FolderPath, string RuleName);

public enum MessageActionKind
{
    OpenPreview, RunWaiting, TurnOnRules,
}

/// <summary>A button offered with a message, e.g. "Run These 5".</summary>
public sealed record MessageAction(string Title, MessageActionKind Kind, IReadOnlyList<RuleRef> Rules)
{
    public Guid Id { get; } = Guid.NewGuid();
}

/// <summary>
/// The app's state. Everything the windows show comes from here. Properties change on the UI thread only;
/// file work runs on background threads and posts its results back.
/// </summary>
public sealed class AppModel : INotifyPropertyChanged, IDisposable
{
    /// <summary>Shown when a folder picked or typed in is one TidyUpMyFiles never touches.</summary>
    public const string OffLimitsMessage =
        "TidyUpMyFiles never touches system folders, AppData, .git folders or program folders.";

    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(700);
    private static readonly TimeSpan RulesReloadDelay = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan SmartTrashInterval = TimeSpan.FromHours(1);

    private readonly AppModelOptions options;
    private readonly RulesStore rulesStore;
    private readonly SettingsStore settingsStore;
    private readonly ActivityStore? store;
    private readonly WatchService? watchService;

    /// <summary>Watcher restarts and stops run one after another, off the UI thread.</summary>
    private readonly Lock watchControlGate = new();
    private Task watchControl = Task.CompletedTask;
    private bool watchingStarted;

    private Timer? saveTimer;
    private int saveGeneration;
    private bool savePending;
    private FileSystemWatcher? rulesFileWatcher;
    private Timer? rulesReloadTimer;
    private Timer? smartTrashTimer;

    /// <summary>The text of rules.yaml as the app last read or wrote it; anything else was changed outside the app.</summary>
    private string? rulesFileText;

    /// <summary>An unreadable rules.yaml already copied aside, so a retried save doesn't copy it again.</summary>
    private string? keptUnreadableText;
    private bool reloadingFromDisk;
    private bool editsIncomplete;
    private bool operationCancelled;
    private Task runningOperation = Task.CompletedTask;
    private int inspectGeneration;
    private volatile bool disposed;
    private int disposeStarted;

    private RulesConfig config;
    private AppSettings settings;
    private AppSection section = AppSection.Overview;
    private IReadOnlyList<PreviewItem> previews = [];
    private IReadOnlyList<PreviewDetail> previewDetails = [];
    private bool inspectingPreviews;
    private IReadOnlyList<AISuggestionItem> aiSuggestions = [];
    private IReadOnlyList<ActivityRecord> recent = [];
    private int todayCount;
    private bool busy;
    private RunReport? lastRun;
    private int? scanFoundCount;
    private long? focusedRunId;
    private string? operationTitle;
    private WorkProgress? progress;
    private string? message;
    private IReadOnlyList<MessageAction> messageActions = [];
    private Guid? folderToSelect;

    public AppModel(AppModelOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        this.options = options;
        rulesStore = new RulesStore(options.RulesFile);
        settingsStore = new SettingsStore(options.SettingsFile);
        var (loaded, needsSave, loadProblem) = LoadRules();
        config = loaded;
        settings = settingsStore.Load();
        try
        {
            var logFile = options.LogsDirectory is { } logs ? new ActivityLogFile(logs) : null;
            store = new ActivityStore(options.DatabaseFile, logFile);
            Organizer = new Organizer(loaded, settings, store, options.Trash, options.Opener, options.Guardrail);
        }
        catch (Exception error) when (error is ActivityStoreException or IOException or UnauthorizedAccessException)
        {
            loadProblem = $"Activity log unavailable: {error.Message}";
        }

        message = loadProblem ?? RepeatedFoldersWarning;
        RunNowCommand = new RelayCommand(RunNowAll, () => !Busy);
        SimulateAllCommand = new RelayCommand(SimulateAll, () => !Busy);
        CancelWorkCommand = new RelayCommand(CancelWork, () => Busy);
        UndoLastCommand = new RelayCommand(UndoLast);
        TogglePauseCommand = new RelayCommand(TogglePause);
        DismissMessageCommand = new RelayCommand(() => Message = null);
        HandleMessageActionCommand = new RelayCommand(parameter =>
        {
            if (parameter is MessageAction action)
            {
                Handle(action);
            }
        });
        ShowSectionCommand = new RelayCommand(parameter =>
        {
            if (parameter is AppSection target)
            {
                Section = target;
            }
        });

        if (Organizer is { } organizer)
        {
            organizer.Progress += update => Post(() => Receive(update));
            watchService = new WatchService(organizer, result => Post(() => AbsorbBackground(result)));
        }

        RefreshActivity();
        if (needsSave && !options.ReadOnly)
        {
            SaveConfigNow();
        }

        rulesFileText = ReadRulesText();
        if (!options.ReadOnly)
        {
            WatchRulesFile();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>A background run tidied something and the person wants to hear about it.</summary>
    public event Action<RunReport>? NotificationRequested;

    public Organizer? Organizer { get; }

    public RelayCommand RunNowCommand { get; }

    public RelayCommand SimulateAllCommand { get; }

    public RelayCommand CancelWorkCommand { get; }

    public RelayCommand UndoLastCommand { get; }

    public RelayCommand TogglePauseCommand { get; }

    public RelayCommand DismissMessageCommand { get; }

    public RelayCommand HandleMessageActionCommand { get; }

    public RelayCommand ShowSectionCommand { get; }

    public RulesConfig Config
    {
        get => config;
        set
        {
            var changed = !config.Equals(value);
            config = value;
            OnChanged();
            OnChanged(nameof(WatchingSummary));
            OnChanged(nameof(FolderCount));
            OnChanged(nameof(RuleCount));
            OnChanged(nameof(RepeatedFoldersWarning));
            if (changed && !reloadingFromDisk)
            {
                ScheduleSave();
            }
        }
    }

    public AppSettings Settings
    {
        get => settings;
        set
        {
            settings = value;
            OnChanged();
            OnChanged(nameof(Paused));
            OnChanged(nameof(IsWatching));
            OnChanged(nameof(StatusText));
            OnChanged(nameof(WatchingSummary));
        }
    }

    public bool Paused => settings.Paused;

    public AppSection Section
    {
        get => section;
        set => Set(ref section, value);
    }

    public IReadOnlyList<PreviewItem> Previews
    {
        get => previews;
        set
        {
            if (previews.SequenceEqual(value))
            {
                return;
            }

            previews = value;
            OnChanged();
            OnChanged(nameof(PreviewBadge));
            RefreshPreviewDetails();
        }
    }

    /// <summary>Predicted outcome of every waiting item (final path, name conflicts, new folders).</summary>
    public IReadOnlyList<PreviewDetail> PreviewDetails
    {
        get => previewDetails;
        private set => Set(ref previewDetails, value);
    }

    public bool InspectingPreviews
    {
        get => inspectingPreviews;
        private set => Set(ref inspectingPreviews, value);
    }

    public IReadOnlyList<AISuggestionItem> AiSuggestions
    {
        get => aiSuggestions;
        set
        {
            Set(ref aiSuggestions, value);
            OnChanged(nameof(AiBadge));
        }
    }

    public IReadOnlyList<ActivityRecord> Recent
    {
        get => recent;
        private set => Set(ref recent, value);
    }

    public int TodayCount
    {
        get => todayCount;
        private set => Set(ref todayCount, value);
    }

    public bool Busy
    {
        get => busy;
        private set
        {
            Set(ref busy, value);
            OnWorkChanged();
            RunNowCommand.Refresh();
            SimulateAllCommand.Refresh();
            CancelWorkCommand.Refresh();
        }
    }

    /// <summary>Summary of the latest run that changed something, shown until dismissed.</summary>
    public RunReport? LastRun
    {
        get => lastRun;
        set => Set(ref lastRun, value);
    }

    /// <summary>Set when a scan finds files: Preview shows a short guide for what to do next.</summary>
    public int? ScanFoundCount
    {
        get => scanFoundCount;
        set => Set(ref scanFoundCount, value);
    }

    /// <summary>The run the Activity screen should open and highlight.</summary>
    public long? FocusedRunId
    {
        get => focusedRunId;
        set => Set(ref focusedRunId, value);
    }

    /// <summary>What the current long task is (e.g. "Simulating 3 folders"); null when idle.</summary>
    public string? OperationTitle
    {
        get => operationTitle;
        private set
        {
            Set(ref operationTitle, value);
            OnWorkChanged();
        }
    }

    /// <summary>Live progress from the organizer, including the watcher's background work.</summary>
    public WorkProgress? Progress
    {
        get => progress;
        private set
        {
            Set(ref progress, value);
            OnWorkChanged();
        }
    }

    public string? Message
    {
        get => message;
        set
        {
            Set(ref message, value);
            MessageActions = [];
        }
    }

    /// <summary>Buttons shown with the current message (set with <see cref="Say"/>).</summary>
    public IReadOnlyList<MessageAction> MessageActions
    {
        get => messageActions;
        private set => Set(ref messageActions, value);
    }

    public bool IsWatching => !settings.Paused && watchService is not null;

    /// <summary>The watcher is running right now (it starts and stops off the UI thread).</summary>
    internal bool WatcherIsRunning => watchService?.IsRunning ?? false;

    public int FolderCount => config.Folders.Count(folder => folder.Enabled);

    public int RuleCount => config.Folders.Sum(folder => folder.Rules.Count);

    public string WatchingSummary => settings.Paused ? "Paused" : $"Watching {FolderCount} folder(s)";

    public bool ShowsWork => busy || progress is not null;

    public string StatusText => ShowsWork ? "Scanning…" : settings.Paused ? "Paused" : "Watching";

    public string? PreviewBadge => previews.Count == 0 ? null : previews.Count.ToString(CultureInfo.CurrentCulture);

    public string? AiBadge => aiSuggestions.Count == 0 ? null : aiSuggestions.Count.ToString(CultureInfo.CurrentCulture);

    /// <summary>Words for what a long task is doing right now.</summary>
    public string WorkTitle => operationTitle ?? progress?.Kind switch
    {
        WorkKind.CheckingNewFiles => "Checking new files",
        WorkKind.Simulating => "Simulating — nothing will be moved",
        WorkKind.Tidying => "Tidying",
        WorkKind.Applying => "Running approved items",
        _ => "Working",
    };

    public string WorkDetail
    {
        get
        {
            if (progress is null)
            {
                return "Starting…";
            }

            List<string> parts = [PathTools.ForDisplay(PathTools.ExpandTilde(progress.Folder))];
            if (progress.Total > 0)
            {
                parts.Add($"{Math.Min(progress.Done + 1, progress.Total)} of {progress.Total}");
            }

            if (progress.Item is { } item)
            {
                parts.Add(item);
            }

            return string.Join(" · ", parts.Where(part => part.Length > 0));
        }
    }

    // Loading

    private (RulesConfig Config, bool NeedsSave, string? Problem) LoadRules()
    {
        var firstRun = !File.Exists(rulesStore.FilePath);
        try
        {
            var loaded = rulesStore.Load();
            if (firstRun)
            {
                // Start with the recommended rules, in preview, so there is something useful right away.
                var (withRecommended, added) = Templates.InstallRecommended(loaded);
                return (withRecommended, added > 0, "Recommended rules are set up in preview mode. Check Preview, then turn them on.");
            }

            List<string> notes = [];
            var needsSave = false;
            // A folder listed twice is kept as written; RepeatedFoldersWarning tells the person.
            var (deduplicated, removedRules) = loaded.RemoveDuplicateRules();
            loaded = deduplicated;
            if (removedRules > 0)
            {
                notes.Add($"Cleaned up {removedRules} duplicate rule(s).");
            }

            var (adopted, adoptedCount) = Templates.AdoptLegacyRules(loaded);
            loaded = adopted;
            needsSave = adoptedCount > 0;
            var (upgraded, upgradedTitles) = Templates.UpgradeUntouched(loaded);
            loaded = upgraded;
            if (upgradedTitles.Count > 0)
            {
                notes.Add($"Updated {string.Join(", ", upgradedTitles)}: leftovers are now archived by month.");
            }

            return notes.Count > 0 ? (loaded, true, string.Join(" ", notes)) : (loaded, needsSave, null);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Keep the unreadable file so a later save never loses it.
            var backupName = $"rules.unreadable-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}.yaml";
            if (!options.ReadOnly)
            {
                TryCopy(rulesStore.FilePath, Path.Combine(Path.GetDirectoryName(rulesStore.FilePath) ?? "", backupName));
            }

            return (new RulesConfig(), false, $"Could not read rules.yaml ({error.Message}). A copy was kept as {backupName}.");
        }
    }

    private static void TryCopy(string source, string destination)
    {
        try
        {
            File.Copy(source, destination, overwrite: false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The message still says what happened; the original file stays where it is.
        }
    }

    /// <summary>
    /// Before a save: when rules.yaml on disk was changed outside the app and can't be read, copies it aside
    /// (like at startup) so the person's text is never lost. Returns the copy's name, or null when nothing was kept.
    /// </summary>
    private string? KeepUnreadableRulesFile()
    {
        if (ReadRulesText() is not { } text || text == rulesFileText || text == keptUnreadableText)
        {
            return null;
        }

        try
        {
            RulesYaml.Decode(text);
            return null;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(rulesStore.FilePath)) ?? "";
            var name = $"rules.unreadable-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.yaml";
            File.WriteAllText(Path.Combine(folder, name), text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            keptUnreadableText = text;
            return name;
        }
    }

    private string? ReadRulesText()
    {
        try
        {
            using var stream = new FileStream(options.RulesFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // Rules changed outside the app

    private void WatchRulesFile()
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(options.RulesFile));
        if (folder is null || !Directory.Exists(folder))
        {
            return;
        }

        rulesReloadTimer = new Timer(_ => Post(ReloadRulesIfChangedOutside));
        var watcher = new FileSystemWatcher(folder, Path.GetFileName(options.RulesFile))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
        };
        watcher.Changed += (_, _) => ScheduleRulesReload();
        watcher.Created += (_, _) => ScheduleRulesReload();
        watcher.Renamed += (_, _) => ScheduleRulesReload();
        watcher.Error += (_, _) => ScheduleRulesReload();
        watcher.EnableRaisingEvents = true;
        rulesFileWatcher = watcher;
    }

    /// <summary>Waits for the writes to settle: one reload for a burst of file events.</summary>
    private void ScheduleRulesReload()
    {
        try
        {
            rulesReloadTimer?.Change(RulesReloadDelay, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
            // Shutting down.
        }
    }

    /// <summary>Picks up rules changed by the <c>tidyup</c> command or an AI agent, so the app never saves over them.</summary>
    private void ReloadRulesIfChangedOutside()
    {
        if (savePending || ReadRulesText() is not { } text || text == rulesFileText)
        {
            return;
        }

        RulesConfig loaded;
        try
        {
            loaded = RulesYaml.Decode(text);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Writes have settled (debounced), so the file really is broken. Keep the rules in use; a later fix reloads.
            Message = $"rules.yaml was changed outside the app but can't be read ({error.Message}). "
                + "The app keeps using the rules it had; fix the file, or change a rule here and the broken file is kept as a copy.";
            return;
        }

        rulesFileText = text;
        if (loaded.Equals(config))
        {
            return;
        }

        reloadingFromDisk = true;
        try
        {
            Config = loaded;
        }
        finally
        {
            reloadingFromDisk = false;
        }

        if (Organizer is { } organizer)
        {
            organizer.Config = loaded;
        }

        RestartWatching();
        Message = "Rules were changed outside the app (for example by the tidyup command or an AI agent) and have been reloaded.";
    }

    // Watching

    public void StartWatching()
    {
        if (options.ReadOnly)
        {
            return;
        }

        watchingStarted = true;
        RestartWatching();
    }

    /// <summary>Applies the current rules and settings to the watcher (it stops when paused), off the UI thread.</summary>
    private void RestartWatching()
    {
        if (watchingStarted && watchService is { } service)
        {
            QueueWatchChange(service.Restart);
        }
    }

    private void QueueWatchChange(Action change)
    {
        lock (watchControlGate)
        {
            watchControl = watchControl.ContinueWith(_ =>
            {
                if (disposed)
                {
                    return;
                }

                try
                {
                    change();
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    Post(() => Message = $"Could not watch your folders: {error.Message}");
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    // Saving

    /// <summary>
    /// True while an editor has an input that can't be used yet: the pending save, and with it the running rules,
    /// wait until it is fixed. Clearing it saves what is waiting.
    /// </summary>
    public bool EditsIncomplete
    {
        get => editsIncomplete;
        set
        {
            if (editsIncomplete == value)
            {
                return;
            }

            editsIncomplete = value;
            if (!value && savePending)
            {
                ScheduleSave();
            }
        }
    }

    /// <summary>
    /// The watcher and the organizer get the new rules only with the debounced save, never on each keystroke,
    /// so a half-typed rule never acts on files.
    /// </summary>
    private void ScheduleSave()
    {
        if (options.ReadOnly)
        {
            // Nothing is saved or watched here; simulations still see the rules as shown.
            if (Organizer is { } organizer)
            {
                organizer.Config = config;
            }

            return;
        }

        savePending = true;
        var generation = ++saveGeneration;
        saveTimer?.Dispose();
        saveTimer = new Timer(_ => Post(() =>
        {
            if (generation == saveGeneration && savePending && !editsIncomplete)
            {
                SaveConfigNow();
            }
        }), null, SaveDelay, Timeout.InfiniteTimeSpan);
    }

    public void SaveConfigNow()
    {
        savePending = false;
        saveTimer?.Dispose();
        saveTimer = null;
        if (options.ReadOnly)
        {
            return;
        }

        try
        {
            var keptAs = KeepUnreadableRulesFile();
            rulesStore.Save(config);
            rulesFileText = ReadRulesText();
            if (keptAs is not null)
            {
                Message = $"rules.yaml couldn't be read, so it was kept as {keptAs} before your changes were saved.";
            }

            if (Organizer is { } organizer)
            {
                organizer.Config = config;
            }

            RestartWatching();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Still unsaved: closing the app tries again, and keeps the edits in a file of their own if that fails too.
            savePending = true;
            Message = $"Could not save rules: {error.Message}";
        }
    }

    /// <summary>Last resort at exit: the in-app rules go to <c>rules.unsaved-&lt;time&gt;.yaml</c> next to rules.yaml.</summary>
    private void KeepUnsavedRules()
    {
        try
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(rulesStore.FilePath)) ?? "";
            var name = $"rules.unsaved-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.yaml";
            File.WriteAllText(Path.Combine(folder, name), RulesYaml.Encode(config), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Nowhere left to write; the app is closing.
        }
    }

    public void SaveSettings()
    {
        if (Organizer is { } organizer)
        {
            organizer.Settings = settings;
        }

        if (!options.ReadOnly)
        {
            try
            {
                settingsStore.Save(settings);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Message = $"Could not save settings: {error.Message}";
            }
        }

        RestartWatching();
    }

    public void ReplaceConfig(RulesConfig newConfig)
    {
        Config = newConfig;
        SaveConfigNow();
    }

    // Running

    public void TogglePause()
    {
        Settings = settings with { Paused = !settings.Paused };
        SaveSettings();
    }

    public void RunNowAll()
    {
        if (Organizer is not { } organizer)
        {
            return;
        }

        var folders = config.Folders.Where(folder => folder.Enabled).ToList();
        Perform($"Tidying {folders.Count} folder(s)", () => [.. folders.Select(folder => organizer.RunNow(folder))]);
    }

    public void RunNow(WatchedFolder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (Organizer is { } organizer)
        {
            Perform($"Tidying {folder.DisplayPath}", () => [organizer.RunNow(folder)]);
        }
    }

    // Long tasks and progress

    /// <summary>Starts a long task unless one is already running. Returns false (and says why) when busy.</summary>
    private bool BeginOperation(string title)
    {
        if (busy)
        {
            Message = $"Already busy: {operationTitle ?? "working"}. Wait for it to finish or press Cancel.";
            return false;
        }

        Organizer?.ResetCancel();
        operationCancelled = false;
        Busy = true;
        OperationTitle = title;
        Progress = null;
        return true;
    }

    private void EndOperation()
    {
        // The organizer's cancel flag is shared with the watcher: clear it, or new files would be skipped from now on.
        Organizer?.ResetCancel();
        Busy = false;
        OperationTitle = null;
        Progress = null;
    }

    public void CancelWork()
    {
        if (!busy)
        {
            return;
        }

        operationCancelled = true;
        Organizer?.Cancel();
        OperationTitle = "Stopping after the current item…";
    }

    private void Receive(WorkProgress update)
    {
        if (update.Kind == WorkKind.CheckingNewFiles && !busy)
        {
            // The watcher's own work: show it while it runs, clear it when done.
            Progress = update.Finished ? null : update;
            return;
        }

        if (busy && !update.Finished)
        {
            Progress = update;
        }
    }

    /// <summary>Shows what every folder's rules would do right now, without changing anything.</summary>
    public void SimulateAll()
    {
        if (Organizer is not { } organizer)
        {
            return;
        }

        var folders = config.Folders.Where(folder => folder.Enabled).ToList();
        if (folders.Count == 0)
        {
            Message = "No folders are being watched yet.";
            return;
        }

        if (!BeginOperation($"Simulating {folders.Count} folder(s) — nothing will be moved"))
        {
            return;
        }

        runningOperation = Task.Run(() =>
        {
            List<PreviewItem> items = [];
            string? failure = null;
            try
            {
                items = [.. folders.SelectMany(folder => organizer.Simulate(folder))];
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                failure = error.Message;
            }

            Post(() =>
            {
                Previews = items;
                var cancelled = operationCancelled;
                EndOperation();
                LastRun = null;
                ScanFoundCount = items.Count == 0 ? null : items.Count;
                if (failure is not null)
                {
                    Message = $"The simulation stopped: {failure}";
                }
                else if (cancelled)
                {
                    Message = $"Simulation stopped. {items.Count} item(s) found so far are in Preview.";
                }
                else
                {
                    Message = items.Count == 0 ? "Nothing to tidy right now — everything is already in place." : null;
                }
            });
        });
    }

    /// <summary>Small, quiet simulation for the rule editor (no progress banner).</summary>
    public Task<IReadOnlyList<PreviewItem>> SimulateAsync(WatchedFolder folder, Rule? rule = null)
    {
        if (Organizer is not { } organizer)
        {
            return Task.FromResult<IReadOnlyList<PreviewItem>>([]);
        }

        return Task.Run(() => organizer.Simulate(folder, rule, reportProgress: false));
    }

    public void Approve(IReadOnlyList<PreviewItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (Organizer is not { } organizer)
        {
            return;
        }

        if (busy)
        {
            Message = $"Already busy: {operationTitle ?? "working"}. Wait for it to finish or press Cancel.";
            return;
        }

        var approved = items.Select(item => item.Id).ToHashSet();
        Previews = [.. previews.Where(item => !approved.Contains(item.Id))];
        Perform($"Running {items.Count} approved item(s)", () => [organizer.Approve(items)]);
    }

    private void RefreshPreviewDetails()
    {
        var items = previews;
        var generation = ++inspectGeneration;
        InspectingPreviews = true;
        Task.Run(() =>
        {
            IReadOnlyList<PreviewDetail> details;
            try
            {
                details = PreviewInspector.Inspect(items);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                details = [];
            }

            Post(() =>
            {
                if (generation != inspectGeneration)
                {
                    return;
                }

                PreviewDetails = details;
                InspectingPreviews = false;
            });
        });
    }

    public void Discard(IReadOnlyList<PreviewItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var ids = items.Select(item => item.Id).ToHashSet();
        Previews = [.. previews.Where(item => !ids.Contains(item.Id))];
    }

    private void Perform(string title, Func<IReadOnlyList<ProcessResult>> work)
    {
        if (!BeginOperation(title))
        {
            return;
        }

        runningOperation = Task.Run(() =>
        {
            IReadOnlyList<ProcessResult> results = [];
            string? failure = null;
            try
            {
                results = work();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                failure = error.Message;
            }

            Post(() => FinishRun(title, results, failure));
        });
    }

    private void FinishRun(string title, IReadOnlyList<ProcessResult> results, string? failure)
    {
        foreach (var result in results)
        {
            Absorb(result);
        }

        var cancelled = operationCancelled;
        EndOperation();
        var waiting = results.SelectMany(result => result.Previews).ToList();
        if (failure is not null)
        {
            RefreshActivity();
            Message = $"Something went wrong: {failure}";
        }
        else if (RunReport.From(results, title, cancelled) is { } report)
        {
            LastRun = report;
            if (waiting.Count == 0)
            {
                Message = null;
            }
            else
            {
                ExplainWaiting(waiting, lead: "");
            }
        }
        else if (cancelled)
        {
            Message = "Stopped before anything was changed.";
        }
        else if (waiting.Count == 0)
        {
            Message = $"Already tidy — nothing new to sort. {todayCount} file(s) were tidied today.";
        }
        else
        {
            ExplainWaiting(waiting, lead: "Already tidy — nothing new to sort automatically. ");
        }
    }

    /// <summary>Says why items are waiting (which preview-mode rules) and offers to review, run or turn those rules on.</summary>
    public void ExplainWaiting(IReadOnlyList<PreviewItem> items, string lead)
    {
        ArgumentNullException.ThrowIfNull(items);
        var names = items.Select(item => item.RuleName).Distinct().ToList();
        var quoted = string.Join(", ", names.Take(3).Select(name => $"“{name}”")) + (names.Count > 3 ? $" and {names.Count - 3} more" : "");
        List<RuleRef> rules = [.. items.Select(item => new RuleRef(item.FolderPath, item.RuleName))];
        Say(lead + $"{items.Count} item(s) wait for your OK because {quoted} {(names.Count == 1 ? "is" : "are")} in preview mode.",
        [
            new MessageAction("Review", MessageActionKind.OpenPreview, []),
            new MessageAction($"Run These {items.Count}", MessageActionKind.RunWaiting, rules),
            new MessageAction(names.Count == 1 ? $"Always Run “{names[0]}”" : "Always Run These Rules", MessageActionKind.TurnOnRules, rules),
        ]);
    }

    public void Say(string text, IReadOnlyList<MessageAction> actions)
    {
        Message = text;
        MessageActions = actions;
    }

    public void Handle(MessageAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        bool Matches(PreviewItem item) => action.Rules.Any(rule => rule.RuleName == item.RuleName && rule.FolderPath == item.FolderPath);
        switch (action.Kind)
        {
            case MessageActionKind.OpenPreview:
                Section = AppSection.Preview;
                Message = null;
                break;
            case MessageActionKind.RunWaiting:
                Approve([.. previews.Where(Matches)]);
                break;
            case MessageActionKind.TurnOnRules:
                List<string> changed = [];
                var folders = config.Folders.Select(folder => folder with
                {
                    Rules = [.. folder.Rules.Select(rule =>
                    {
                        if (rule.Mode != RuleMode.Preview
                            || !action.Rules.Any(reference => reference.RuleName == rule.Name && reference.FolderPath == folder.Path))
                        {
                            return rule;
                        }

                        changed.Add(rule.Name);
                        return rule with { Mode = RuleMode.Live };
                    })],
                }).ToArray();
                Config = config with { Folders = folders };
                var waiting = previews.Where(Matches).ToList();
                Say($"{string.Join(", ", changed.Select(name => $"“{name}”"))} now run automatically. "
                    + (waiting.Count == 0 ? "" : $"The {waiting.Count} item(s) already waiting can run now."),
                    waiting.Count == 0 ? [] : [new MessageAction($"Run These {waiting.Count}", MessageActionKind.RunWaiting, action.Rules)]);
                break;
        }
    }

    public void Absorb(ProcessResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var known = previews.Select(item => item.Id).ToHashSet();
        var added = result.Previews.Where(item => !known.Contains(item.Id)).ToList();
        if (added.Count > 0)
        {
            Previews = [.. previews, .. added];
        }

        if (result.Records.Count > 0)
        {
            RefreshActivity();
        }
    }

    /// <summary>Results of the watcher and scheduled checks: same report as a manual run, plus a notification.</summary>
    public void AbsorbBackground(ProcessResult result)
    {
        Absorb(result);
        if (RunReport.From([result], "Tidied new files automatically", cancelled: false) is not { } report)
        {
            return;
        }

        LastRun = report;
        if (settings.NotifyAfterBackgroundRuns && report.Done.Count > 0)
        {
            NotificationRequested?.Invoke(report);
        }
    }

    public void ShowRun(long? batchId)
    {
        FocusedRunId = batchId;
        Section = AppSection.Activity;
    }

    /// <summary>Undoes every batch of a run in the background, then clears the report.</summary>
    public void UndoRun(RunReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var batches = report.BatchIds.ToList();
        RunInBackground("Undoing the run", () => UndoBatches(batches), () =>
        {
            if (lastRun == report)
            {
                LastRun = null;
            }
        });
    }

    // Activity and undo

    public void RefreshActivity()
    {
        if (store is null || disposed)
        {
            return;
        }

        try
        {
            Recent = store.Query(new ActivityQuery { Limit = 8 });
            TodayCount = store.TidiedCount(new DateTimeOffset(DateTime.Today));
        }
        catch (ActivityStoreException error)
        {
            Message = error.Message;
        }
    }

    public IReadOnlyList<ActivityRecord> Records(ActivityQuery query)
    {
        try
        {
            return store?.Query(query) ?? [];
        }
        catch (ActivityStoreException)
        {
            return [];
        }
    }

    public void UndoLast()
    {
        if (Organizer is not { } organizer)
        {
            return;
        }

        try
        {
            var record = organizer.Undo.UndoLast();
            Message = $"Undid: {record.Action} {Path.GetFileName(record.SourcePath)}";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Message = error.Message;
        }

        RefreshActivity();
    }

    public void Undo(ActivityRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (Organizer is not { } organizer)
        {
            return;
        }

        try
        {
            organizer.Undo.Undo(record);
            Message = $"Undid: {record.Action} {Path.GetFileName(record.SourcePath)}";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Message = error.Message;
        }

        RefreshActivity();
    }

    /// <summary>Undoes a whole run from Activity, off the UI thread.</summary>
    public void UndoBatch(long batchId) => RunInBackground("Undoing the run", () => UndoBatches([batchId]));

    private string? UndoBatches(IReadOnlyList<long> batchIds)
    {
        if (Organizer is not { } organizer)
        {
            return null;
        }

        var failures = batchIds.SelectMany(batch => organizer.Undo.UndoBatch(batch)).ToList();
        return failures.Count == 0
            ? "Undid the whole run."
            : $"Undid the run; {failures.Count} step(s) could not be undone: {string.Join("; ", failures.Select(failure => failure.Error.Message))}";
    }

    /// <summary>Saves the steps matching <paramref name="query"/> as a spreadsheet file (UTF-8 with a BOM, so Excel reads it right).</summary>
    public void ExportActivity(ActivityQuery query, string path)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (store is null)
        {
            return;
        }

        RunInBackground("Saving the activity list", () =>
        {
            try
            {
                var all = store.Query(query with { Limit = 100_000 });
                File.WriteAllText(path, ActivityLogFile.Csv(all), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                return $"Exported {all.Count} step(s) to {Path.GetFileName(path)}.";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ActivityStoreException)
            {
                return $"Export failed: {error.Message}";
            }
        });
    }

    /// <summary>Runs slow work behind the progress banner; its result text (if any) becomes the message.</summary>
    private void RunInBackground(string title, Func<string?> work, Action? finished = null)
    {
        if (!BeginOperation(title))
        {
            return;
        }

        runningOperation = Task.Run(() =>
        {
            string? result;
            try
            {
                result = work();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                result = error.Message;
            }

            Post(() =>
            {
                EndOperation();
                finished?.Invoke();
                if (result is not null)
                {
                    Message = result;
                }

                RefreshActivity();
            });
        });
    }

    // AI

    public void RequestAISuggestions(WatchedFolder folder)
    {
        if (!settings.Ai.Enabled || Organizer is not { } organizer)
        {
            return;
        }

        var ai = settings.Ai;
        var asking = ai.Provider.IsLocal() ? "Asking the local model…" : $"Sending names and metadata to {ai.Provider.DisplayName()}…";
        if (!BeginOperation(asking))
        {
            return;
        }

        var key = CredentialStore.Read(ai.Provider);
        Message = asking;
        runningOperation = Task.Run(async () =>
        {
            IReadOnlyList<AISuggestionItem> items = [];
            string? failure = null;
            try
            {
                var provider = new HttpAIProvider(ai.Provider, ai.Endpoint, ai.Model, key);
                var sorter = new AISorter(provider, ai, organizer.Guardrail);
                items = await sorter.SuggestAsync(folder, organizer.Candidates(folder)).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                failure = error.Message;
            }

            Post(() =>
            {
                EndOperation();
                if (failure is not null)
                {
                    Message = failure;
                    return;
                }

                AiSuggestions = items;
                Message = items.Count == 0 ? "The model had no suggestions." : $"{items.Count} suggestion(s) waiting for your OK.";
            });
        });
    }

    public void ApproveAI(IReadOnlyList<AISuggestionItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (Organizer is not { } organizer)
        {
            return;
        }

        var ids = items.Select(item => item.Id).ToHashSet();
        AiSuggestions = [.. aiSuggestions.Where(item => !ids.Contains(item.Id))];
        Perform($"Running {items.Count} AI suggestion(s)", () => [organizer.Approve(items)]);
    }

    public void MakePermanentRule(AISuggestionItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var index = IndexOfFolder(folder => folder.Path == item.FolderPath);
        if (index < 0)
        {
            return;
        }

        var folder = config.Folders[index];
        Config = WithFolder(index, folder with { Rules = [.. folder.Rules, AISorter.PermanentRule(item)] });
        Message = $"Added rule “{item.Suggestion.Category}” in preview mode.";
    }

    // Smart Trash

    public SmartTrashPlan? PlanSmartTrash()
    {
        try
        {
            return SmartTrash.Plan(new SmartTrash(options.TrashListing).Scan(), settings.SmartTrash, DateTimeOffset.Now);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Message = $"Can't read the Recycle Bin ({error.Message}).";
            return null;
        }
    }

    public void EmptySmartTrash(SmartTrashPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        RunInBackground($"Removing {plan.Items.Count} item(s) from the Recycle Bin", () => EmptyAndLog(plan), RefreshActivity);
    }

    /// <summary>Empties the plan and logs each item; safe on any thread. Returns the message to show.</summary>
    private string EmptyAndLog(SmartTrashPlan plan)
    {
        var (removed, failures) = new SmartTrash(options.TrashListing).Empty(plan);
        if (store is { } log)
        {
            try
            {
                var batch = log.BeginBatch("smart trash", "Recycle Bin");
                foreach (var item in removed)
                {
                    log.Insert(SmartTrashRecord(batch, item, ActivityStatus.Done, FormatBytes(item.Size)));
                }

                foreach (var (item, error) in failures)
                {
                    log.Insert(SmartTrashRecord(batch, item, ActivityStatus.Failed, error.Message));
                }
            }
            catch (ActivityStoreException)
            {
                // The items are already gone; the message below still says what happened.
            }
        }

        if (failures.Count == 0)
        {
            return $"Smart Trash removed {removed.Count} item(s).";
        }

        var reasons = string.Join("; ", failures.Take(3).Select(failure => $"{Path.GetFileName(failure.Item1.OriginalPath ?? failure.Item1.Path)} ({failure.Item2.Message})"));
        var more = failures.Count > 3 ? $" and {failures.Count - 3} more" : "";
        return $"Smart Trash removed {removed.Count} item(s); {failures.Count} could not be removed: {reasons}{more}.";
    }

    private static ActivityRecord SmartTrashRecord(long batch, TrashItem item, ActivityStatus status, string text) => new()
    {
        BatchId = batch,
        RuleName = "Smart Trash",
        Action = "empty_trash",
        Status = status,
        SourcePath = item.OriginalPath ?? item.Path,
        Message = text,
    };

    /// <summary>Sizes as Explorer writes them, with 1 KB = 1024 bytes.</summary>
    internal static string FormatBytes(long bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} bytes" : $"{size.ToString("0.#", CultureInfo.CurrentCulture)} {units[unit]}";
    }

    /// <summary>Hourly automatic run, only after the person confirmed the first summary.</summary>
    public void StartSmartTrashTimer()
    {
        if (options.ReadOnly)
        {
            return;
        }

        smartTrashTimer?.Dispose();
        smartTrashTimer = new Timer(_ => RunSmartTrashIfDue(), null, TimeSpan.Zero, SmartTrashInterval);
    }

    /// <summary>Runs on the timer's thread; reads settings through the organizer, which is safe there.</summary>
    private void RunSmartTrashIfDue()
    {
        if (disposed || Organizer?.Settings is not { } current)
        {
            return;
        }

        var trash = current.SmartTrash;
        if (!trash.Enabled || !trash.Confirmed || current.Paused)
        {
            return;
        }

        try
        {
            var plan = SmartTrash.Plan(new SmartTrash(options.TrashListing).Scan(), trash, DateTimeOffset.Now);
            if (plan.Items.Count == 0)
            {
                return;
            }

            var text = EmptyAndLog(plan);
            Post(() =>
            {
                Message = text;
                RefreshActivity();
            });
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // The next hourly check tries again.
        }
    }

    // Import and export

    public void ExportRules()
    {
        var dialog = new SaveFileDialog { FileName = "tidyup-rules.yaml", Filter = "YAML files (*.yaml;*.yml)|*.yaml;*.yml" };
        if (dialog.ShowDialog() == true)
        {
            ExportRules(dialog.FileName);
        }
    }

    public void ExportRules(string path)
    {
        try
        {
            File.WriteAllText(path, RulesYaml.Encode(config), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Message = $"Exported rules to {PathTools.ForDisplay(path)}.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Message = $"Export failed: {error.Message}";
        }
    }

    /// <summary>Copies of the rules from before each import, oldest first.</summary>
    public IReadOnlyList<string> RulesBackups =>
        Directory.Exists(Path.GetDirectoryName(options.RulesFile))
            ? [.. Directory.GetFiles(Path.GetDirectoryName(options.RulesFile)!, "rules-before-import-*.yaml").OrderBy(Path.GetFileNameWithoutExtension, StringComparer.Ordinal)]
            : [];

    /// <summary>A new file name every time, so no earlier backup is ever replaced.</summary>
    private string NewRulesBackupFile()
    {
        var folder = Path.GetDirectoryName(options.RulesFile) ?? "";
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var path = Path.Combine(folder, $"rules-before-import-{stamp}.yaml");
        for (var counter = 2; File.Exists(path); counter++)
        {
            path = Path.Combine(folder, $"rules-before-import-{stamp}-{counter}.yaml");
        }

        return path;
    }

    /// <summary>Adds the file's folders and rules, or replaces everything. Rules keep the mode written in the file.</summary>
    public void ImportRules(bool replace)
    {
        var dialog = new OpenFileDialog { Filter = "YAML files (*.yaml;*.yml)|*.yaml;*.yml|Text files (*.txt)|*.txt|All files (*.*)|*.*" };
        if (dialog.ShowDialog() == true)
        {
            ImportRules(dialog.FileName, replace);
        }
    }

    public void ImportRules(string path, bool replace)
    {
        try
        {
            // Decoding first means a broken file changes nothing, not even the backup.
            var imported = RulesYaml.Decode(File.ReadAllText(path));
            if (!options.ReadOnly)
            {
                File.WriteAllText(NewRulesBackupFile(), RulesYaml.Encode(config), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }

            if (replace)
            {
                Config = imported;
            }
            else
            {
                var folders = config.Folders.ToList();
                foreach (var folder in imported.Folders)
                {
                    var index = folders.FindIndex(existing => PathTools.SamePath(existing.FullPath, folder.FullPath));
                    if (index >= 0)
                    {
                        folders[index] = folders[index] with { Rules = [.. folders[index].Rules, .. folder.Rules] };
                    }
                    else
                    {
                        folders.Add(folder);
                    }
                }

                Config = config with { Folders = folders.ToArray() };
            }

            SaveConfigNow();
            Message = $"Imported {imported.Folders.Sum(folder => folder.Rules.Count)} rule(s).";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Message = $"Import failed, nothing changed: {error.Message}";
        }
    }

    // Folders and templates

    /// <summary>Set when rules.yaml lists a folder more than once (each entry runs its own rules); null otherwise.</summary>
    public string? RepeatedFoldersWarning => config.RepeatedFolders() is { Count: > 0 } repeated
        ? $"{string.Join(", ", repeated)} {(repeated.Count == 1 ? "is" : "are")} listed more than once in your rules. "
          + "Each entry runs its own rules; remove the extra one in Rules."
        : null;

    /// <summary>The watched folder the Rules screen should select (after "Watch a folder…" picked one already watched).</summary>
    public Guid? FolderToSelect
    {
        get => folderToSelect;
        private set => Set(ref folderToSelect, value);
    }

    public void AddFolder()
    {
        if (ChooseFolder("~", "Watch Folder") is { } path)
        {
            WatchFolder(path);
        }
    }

    /// <summary>Starts watching <paramref name="path"/> (stored text such as <c>~\Downloads</c>); a folder already watched, however it is written, is selected instead.</summary>
    public void WatchFolder(string path)
    {
        if (FolderRefusal(path) is { } refusal)
        {
            Message = refusal;
            return;
        }

        var existing = IndexOfFolder(folder => PathTools.SamePath(folder.FullPath, PathTools.ExpandTilde(path)));
        if (existing >= 0)
        {
            var folder = config.Folders[existing];
            FolderToSelect = null;
            FolderToSelect = folder.Id;
            Section = AppSection.Rules;
            Message = $"{folder.DisplayPath} is already watched, so it is selected instead of being added twice.";
            return;
        }

        Config = config with { Folders = [.. config.Folders, new WatchedFolder(path)] };
    }

    /// <summary>Null when the folder (stored text such as <c>~/Pictures</c>) may be used, otherwise the plain reason.</summary>
    public string? FolderRefusal(string path) =>
        (Organizer?.Guardrail ?? new SafetyGuard()).Refusal(PathTools.ExpandTilde(path)) switch
        {
            null => null,
            { Kind: SafetyRefusalKind.OutsideDemoHome } refusal => $"{refusal.Message}.",
            _ => OffLimitsMessage,
        };

    /// <summary>Adds a ready-made rule to <paramref name="folderPath"/> (or the template's own folder).</summary>
    public void Install(Template template, string? folderPath = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        var place = PathTools.ForDisplay(PathTools.ExpandTilde(folderPath ?? template.FolderPath));
        var (updated, added) = Templates.Install(template, config, folderPath);
        if (added)
        {
            Config = updated;
            Message = $"Added “{template.Title}” to {place} in preview mode. Turn on Live when the preview looks right.";
        }
        else
        {
            Message = $"{place} already has “{template.Title}”.";
        }
    }

    public bool IsInstalled(Template template, string folderPath) => Templates.IsInstalled(template, config, folderPath);

    public bool IsInstalled(Template template) => Templates.IsInstalled(template, config);

    /// <summary>Every watched folder that already has this ready-made rule.</summary>
    public IReadOnlyList<WatchedFolder> FoldersHaving(Template template) =>
        [.. config.Folders.Where(folder => Templates.IsInstalled(template, config, folder.Path))];

    /// <summary>Asks for a folder (not yet watched is fine) and returns it, or null when cancelled or not allowed.</summary>
    public string? PickFolderForRules() => PickAllowedFolder("~");

    /// <summary>The folder picker for editors: an off-limits folder is refused with a message, and null comes back.</summary>
    public string? PickAllowedFolder(string startingAt)
    {
        if (ChooseFolder(startingAt) is not { } path)
        {
            return null;
        }

        if (FolderRefusal(path) is { } refusal)
        {
            Message = refusal;
            return null;
        }

        return path;
    }

    public void InstallInPickedFolder(Template template)
    {
        if (PickFolderForRules() is { } path)
        {
            Install(template, path);
        }
    }

    /// <summary>"Also use in…": a copy of the rule in another watched folder (same on/off and preview/live choice).</summary>
    public void CopyRule(Rule rule, WatchedFolder folder)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(folder);
        var index = IndexOfFolder(existing => existing.Id == folder.Id);
        if (index < 0)
        {
            return;
        }

        var target = config.Folders[index];
        if (target.Rules.Any(existing => existing.IsSameRule(rule)))
        {
            Message = $"{folder.DisplayPath} already has “{rule.Name}”.";
            return;
        }

        Config = WithFolder(index, target with { Rules = [.. target.Rules, rule with { Id = Guid.NewGuid() }] });
        Message = $"“{rule.Name}” now also works in {folder.DisplayPath}.";
    }

    public int MissingRecommendedCount => Templates.All.Count(template => !Templates.IsInstalled(template, config));

    public int RecommendedInPreviewCount => Templates.RecommendedInPreview(config);

    public void InstallRecommended()
    {
        var (updated, added) = Templates.InstallRecommended(config);
        Config = updated;
        Message = added == 0 ? "All recommended rules are already set up." : $"Added {added} recommended rule(s) in preview mode.";
    }

    /// <summary>Turns the recommended rules from preview into live tidying.</summary>
    /// <summary>Adds the ready-made rules to <paramref name="folderPath"/>, each in preview mode, as one change.</summary>
    public void InstallMany(IReadOnlyList<Template> templates, string folderPath)
    {
        var place = PathTools.ForDisplay(PathTools.ExpandTilde(folderPath));
        var (updated, added) = Templates.InstallMany(templates, config, folderPath);
        if (added == 0)
        {
            Message = $"{place} already has these rules.";
            return;
        }

        Config = updated;
        Message = $"Added {RulesText(added)} to {place} in preview mode. Use Make All Live when the preview looks right.";
    }

    /// <summary>The question asked before a folder's preview rules turn live.</summary>
    public static string MakeAllLiveQuestion(int count, string place) =>
        $"{RulesText(count)} will start moving files in {place}. Make {(count == 1 ? "it" : "them")} live?";

    /// <summary>Turns the folder entry's enabled preview rules live, as one change.</summary>
    public void MakeFolderLive(Guid folderId)
    {
        var index = IndexOfFolder(folder => folder.Id == folderId);
        if (index < 0 || config.Folders[index] is not { PreviewRuleCount: > 0 } folder)
        {
            return;
        }

        var folders = config.Folders.ToArray();
        folders[index] = folder.WithPreviewRulesLive();
        Config = config with { Folders = folders };
        Message = $"Made {RulesText(folder.PreviewRuleCount)} live in {folder.DisplayPath}. Every step is logged and can be undone.";
    }

    private static string RulesText(int count) => count == 1 ? "1 rule" : $"{count.ToString(CultureInfo.CurrentCulture)} rules";

    public void MakeRecommendedLive()
    {
        var (updated, changed) = Templates.MakeRecommendedLive(config);
        Config = updated;
        Message = $"Turned on {changed} recommended rule(s). Every step is logged and can be undone.";
    }

    /// <summary>A folder picker; the result is stored as <c>~\Pictures</c> inside the home folder, else as <c>D:\Photos</c>.</summary>
    public static string? ChooseFolder(string startingAt, string? buttonText = null)
    {
        var start = PathTools.ExpandTilde(startingAt);
        var dialog = new OpenFolderDialog { InitialDirectory = Directory.Exists(start) ? start : PathTools.HomeDirectory };
        if (buttonText is not null)
        {
            dialog.Title = buttonText;
        }

        return dialog.ShowDialog() == true ? FolderPaths.Stored(dialog.FolderName) : null;
    }

    private int IndexOfFolder(Func<WatchedFolder, bool> match)
    {
        for (var index = 0; index < config.Folders.Count; index++)
        {
            if (match(config.Folders[index]))
            {
                return index;
            }
        }

        return -1;
    }

    private RulesConfig WithFolder(int index, WatchedFolder folder)
    {
        var folders = config.Folders.ToArray();
        folders[index] = folder;
        return config with { Folders = folders };
    }

    // Shutdown

    /// <summary>
    /// Saves pending rule changes, then stops in an order that never loses undo records:
    /// stop watching, let a running batch finish, then close the activity log.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposeStarted, 1) == 1)
        {
            return;
        }

        if (savePending)
        {
            SaveConfigNow();
            if (savePending)
            {
                KeepUnsavedRules();
            }
        }

        disposed = true;
        rulesFileWatcher?.Dispose();
        rulesReloadTimer?.Dispose();
        saveTimer?.Dispose();
        if (smartTrashTimer is { } timer)
        {
            using var stopped = new ManualResetEvent(false);
            if (timer.Dispose(stopped))
            {
                stopped.WaitOne(TimeSpan.FromSeconds(30));
            }
        }

        Organizer?.Cancel();
        Task pendingWatchChange;
        lock (watchControlGate)
        {
            pendingWatchChange = watchControl;
        }

        WaitQuietly(pendingWatchChange, TimeSpan.FromSeconds(10));
        WaitQuietly(runningOperation, TimeSpan.FromSeconds(30));
        watchService?.Stop();
        watchService?.Dispose();
        store?.Dispose();
    }

    private static void WaitQuietly(Task task, TimeSpan timeout)
    {
        try
        {
            task.Wait(timeout);
        }
        catch (AggregateException)
        {
            // Failures were already reported where they happened.
        }
    }

    // Plumbing

    /// <summary>Hands work to the UI thread; dropped once the model is shut down.</summary>
    private void Post(Action action) => options.PostToUi(() =>
    {
        if (!disposed)
        {
            action();
        }
    });

    private void OnWorkChanged()
    {
        OnChanged(nameof(ShowsWork));
        OnChanged(nameof(StatusText));
        OnChanged(nameof(WorkTitle));
        OnChanged(nameof(WorkDetail));
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        OnChanged(name);
    }

    private void OnChanged([CallerMemberName] string name = "") => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
