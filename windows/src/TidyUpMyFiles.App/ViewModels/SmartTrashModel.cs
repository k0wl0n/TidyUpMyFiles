using System.ComponentModel;
using System.Globalization;
using System.IO;
using TidyUpMyFiles.Core.Storage;
using TidyUpMyFiles.Core.Trash;

namespace TidyUpMyFiles.App.ViewModels;

public sealed record TrashRow(string Name, string Detail);

/// <summary>The Smart Trash tab: what the Recycle Bin would lose, with a confirmation before anything goes for good.</summary>
public sealed class SmartTrashModel : ObservableObject, IDisposable
{
    private const int ShownItems = 30;
    private const int DefaultLimitGB = 10;

    private readonly AppModel model;
    private SmartTrashPlan? plan;
    private string olderThanText;
    private string limitText;
    private string? olderThanError;
    private string? limitError;

    public SmartTrashModel(AppModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        this.model = model;
        olderThanText = Format(Settings.OlderThanDays);
        limitText = Format(Settings.MaxSizeGB ?? DefaultLimitGB);
        CheckCommand = new RelayCommand(Check);
        ConfirmAutomaticCommand = new RelayCommand(ConfirmAutomatic, () => Settings.Enabled && !Settings.Confirmed && plan is not null);
        EmptyNowCommand = new RelayCommand(EmptyNow, () => plan is { Items.Count: > 0 } && !model.Busy);
        model.PropertyChanged += OnModelChanged;
    }

    /// <summary>Asks (title, text); true means go ahead. Refuses until a view sets it, so nothing is removed unasked.</summary>
    public Func<string, string, bool> Confirm { get; set; } = (_, _) => false;

    public RelayCommand CheckCommand { get; }

    public RelayCommand ConfirmAutomaticCommand { get; }

    public RelayCommand EmptyNowCommand { get; }

    private SmartTrashSettings Settings => model.Settings.SmartTrash;

    public bool Enabled
    {
        get => Settings.Enabled;
        set
        {
            Update(settings => settings with { Enabled = value });
            if (value && !Settings.Confirmed)
            {
                Check();
            }

            OnChanged(nameof(NeedsConfirmation));
        }
    }

    public bool NeedsConfirmation => Settings.Enabled && !Settings.Confirmed;

    public string OlderThanDaysText
    {
        get => olderThanText;
        set
        {
            Set(ref olderThanText, value);
            if (TryParseWithin(value, 1, 365, out var days, out var error))
            {
                OlderThanError = null;
                Update(settings => settings with { OlderThanDays = days });
            }
            else
            {
                OlderThanError = error;
            }
        }
    }

    public string? OlderThanError
    {
        get => olderThanError;
        private set => Set(ref olderThanError, value);
    }

    public bool UsesSizeLimit
    {
        get => Settings.MaxSizeGB is not null;
        set
        {
            Update(settings => settings with { MaxSizeGB = value ? ParsedLimit() : null });
            OnChanged();
        }
    }

    public string SizeLimitText
    {
        get => limitText;
        set
        {
            Set(ref limitText, value);
            if (TryParseWithin(value, 1, 500, out var gigabytes, out var error))
            {
                SizeLimitError = null;
                Update(settings => settings with { MaxSizeGB = gigabytes });
            }
            else
            {
                SizeLimitError = error;
            }
        }
    }

    public string? SizeLimitError
    {
        get => limitError;
        private set => Set(ref limitError, value);
    }

    public bool HasPlan => plan is not null;

    public string PlanSummary => plan is null ? "" : $"{plan.Items.Count} item(s), {AppModel.FormatBytes(plan.TotalBytes)}";

    public IReadOnlyList<TrashRow> Rows => plan is null ? [] : [.. plan.Items.Take(ShownItems).Select(Row)];

    public string? MoreText => plan is { } current && current.Items.Count > ShownItems ? $"…and {current.Items.Count - ShownItems} more" : null;

    /// <summary>The wording of the last-chance question; it names the count and size and says the items are removed for good.</summary>
    public string? EmptyQuestion => plan is { Items.Count: > 0 } current
        ? $"Remove {current.Items.Count} item(s), {AppModel.FormatBytes(current.TotalBytes)}, from the Recycle Bin for good? They will not be recoverable."
        : null;

    public void Check()
    {
        plan = model.PlanSmartTrash();
        RaisePlanChanged();
    }

    public void StageScene() => Check();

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

    private static TrashRow Row(TrashItem item) => new(
        Path.GetFileName(item.OriginalPath ?? item.Path),
        $"{item.TrashedAt.LocalDateTime.ToString("d", CultureInfo.CurrentCulture)} · {AppModel.FormatBytes(item.Size)}");

    private double ParsedLimit() => TryParseWithin(limitText, 1, 500, out var gigabytes, out _) ? gigabytes : DefaultLimitGB;

    private void ConfirmAutomatic()
    {
        Update(settings => settings with { Confirmed = true });
        OnChanged(nameof(NeedsConfirmation));
        ConfirmAutomaticCommand.Refresh();
    }

    private void EmptyNow()
    {
        if (EmptyQuestion is not { } question || plan is not { } current)
        {
            return;
        }

        if (Confirm("Remove from the Recycle Bin for good?", question))
        {
            model.EmptySmartTrash(current);
        }
    }

    private void Update(Func<SmartTrashSettings, SmartTrashSettings> change)
    {
        model.Settings = model.Settings with { SmartTrash = change(model.Settings.SmartTrash) };
        model.SaveSettings();
    }

    private void RaisePlanChanged()
    {
        OnChanged(nameof(HasPlan));
        OnChanged(nameof(PlanSummary));
        OnChanged(nameof(Rows));
        OnChanged(nameof(MoreText));
        OnChanged(nameof(EmptyQuestion));
        EmptyNowCommand.Refresh();
        ConfirmAutomaticCommand.Refresh();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AppModel.Busy))
        {
            return;
        }

        // Once the removal is done, show what is left.
        if (!model.Busy && plan is not null)
        {
            Check();
        }
        else
        {
            EmptyNowCommand.Refresh();
        }
    }
}
