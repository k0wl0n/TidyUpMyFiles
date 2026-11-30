using System.ComponentModel;
using System.Globalization;
using System.IO;
using TidyUpMyFiles.App.Platform;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.App.ViewModels;

/// <summary>The General tab: watching, scripts, notifications, startup, import/export and where the files live.</summary>
public sealed class GeneralModel : ObservableObject, IDisposable
{
    public const int MinStableSeconds = 1;
    public const int MaxStableSeconds = 30;
    public const int MinRescanMinutes = 1;
    public const int MaxRescanMinutes = 1440;

    private readonly AppModel model;
    private readonly LaunchAtLogin launchAtLogin;
    private readonly Func<string?> processPath;
    private string stableSecondsText;
    private string rescanMinutesText;
    private string? stableSecondsError;
    private string? rescanMinutesError;
    private string? launchMessage;

    public GeneralModel(AppModel model, LaunchAtLogin launchAtLogin, Func<string?>? processPath = null)
    {
        this.processPath = processPath ?? (() => Environment.ProcessPath);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(launchAtLogin);
        this.model = model;
        this.launchAtLogin = launchAtLogin;
        stableSecondsText = Format(model.Settings.StableSeconds);
        rescanMinutesText = Format(model.Settings.RescanMinutes);
        ExportCommand = new RelayCommand(model.ExportRules);
        ImportAddCommand = new RelayCommand(() => model.ImportRules(replace: false));
        ImportReplaceCommand = new RelayCommand(() => model.ImportRules(replace: true));
        OpenDataFolderCommand = new RelayCommand(() => ExplorerLauncher.OpenFolder(AppPaths.SupportDirectory));
        model.PropertyChanged += OnModelChanged;
    }

    /// <summary>Asked before scripts are switched on; refuses until a view sets it.</summary>
    public Func<bool> ConfirmAllowScripts { get; set; } = () => false;

    public RelayCommand ExportCommand { get; }

    public RelayCommand ImportAddCommand { get; }

    public RelayCommand ImportReplaceCommand { get; }

    public RelayCommand OpenDataFolderCommand { get; }

    public string RulesPath { get; } = RuleEngine.Abbreviate(AppPaths.RulesFile);

    public string DatabasePath { get; } = RuleEngine.Abbreviate(AppPaths.DatabaseFile);

    public string LogsPath { get; } = RuleEngine.Abbreviate(AppPaths.LogsDirectory);

    public bool Paused
    {
        get => model.Settings.Paused;
        set
        {
            if (value != model.Settings.Paused)
            {
                model.TogglePause();
            }
        }
    }

    public bool AllowScripts
    {
        get => model.Settings.AllowShellScripts;
        set
        {
            if (value == model.Settings.AllowShellScripts)
            {
                return;
            }

            if (value && !ConfirmAllowScripts())
            {
                OnChanged();
                return;
            }

            Update(settings => settings with { AllowShellScripts = value });
        }
    }

    /// <summary>Shortcuts are a Mac feature; the switch is shown so settings files from the Mac read the same.</summary>
    public bool AllowShortcuts { get; }

    public bool NotifyAfterBackgroundRuns
    {
        get => model.Settings.NotifyAfterBackgroundRuns;
        set => Update(settings => settings with { NotifyAfterBackgroundRuns = value });
    }

    public string StableSecondsText
    {
        get => stableSecondsText;
        set
        {
            Set(ref stableSecondsText, value);
            if (TryParseWithin(value, MinStableSeconds, MaxStableSeconds, out var seconds, out var error))
            {
                StableSecondsError = null;
                Update(settings => settings with { StableSeconds = seconds });
            }
            else
            {
                StableSecondsError = error;
            }
        }
    }

    public string? StableSecondsError
    {
        get => stableSecondsError;
        private set => Set(ref stableSecondsError, value);
    }

    public string RescanMinutesText
    {
        get => rescanMinutesText;
        set
        {
            Set(ref rescanMinutesText, value);
            if (TryParseWithin(value, MinRescanMinutes, MaxRescanMinutes, out var minutes, out var error))
            {
                RescanMinutesError = null;
                Update(settings => settings with { RescanMinutes = minutes });
            }
            else
            {
                RescanMinutesError = error;
            }
        }
    }

    public string? RescanMinutesError
    {
        get => rescanMinutesError;
        private set => Set(ref rescanMinutesError, value);
    }

    public bool LaunchAtLoginEnabled
    {
        get => launchAtLogin.IsEnabled;
        set
        {
            try
            {
                if (value)
                {
                    if (processPath() is not { Length: > 0 } executable)
                    {
                        LaunchMessage = "Windows did not tell the app where it is installed, so it can't be set to start at sign-in.";
                        OnChanged();
                        return;
                    }

                    launchAtLogin.Enable(executable);
                }
                else
                {
                    launchAtLogin.Disable();
                }

                LaunchMessage = null;
            }
            catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                LaunchMessage = $"Windows would not change the startup setting: {error.Message}";
            }

            OnChanged();
        }
    }

    public string? LaunchMessage
    {
        get => launchMessage;
        private set => Set(ref launchMessage, value);
    }

    public void Dispose() => model.PropertyChanged -= OnModelChanged;

    private static string Format(double value) => value.ToString("0.##", CultureInfo.CurrentCulture);

    private static bool TryParseWithin(string text, int minimum, int maximum, out int value, out string? error)
    {
        if (int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out value) && value >= minimum && value <= maximum)
        {
            error = null;
            return true;
        }

        error = $"Enter a whole number from {minimum} to {maximum}.";
        return false;
    }

    private void Update(Func<AppSettings, AppSettings> change)
    {
        model.Settings = change(model.Settings);
        model.SaveSettings();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppModel.Settings))
        {
            OnChanged(nameof(Paused));
            OnChanged(nameof(AllowScripts));
            OnChanged(nameof(NotifyAfterBackgroundRuns));
        }
    }
}
