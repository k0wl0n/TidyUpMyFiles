using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using TidyUpMyFiles.App.ViewModels;

namespace TidyUpMyFiles.App.Views;

public partial class ActivityView : UserControl
{
    public ActivityView(ActivityModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        InitializeComponent();
        Model = model;
        DataContext = model;
        model.PickExportFile = PickExportFile;
        model.PropertyChanged += OnModelChanged;
        Loaded += (_, _) => ScrollToFocusedRun();
    }

    public ActivityModel Model { get; }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ActivityModel.FocusedRunId))
        {
            ScrollToFocusedRun();
        }
    }

    /// <summary>Brings the run asked for (from a notification or the report card) into view once its card exists.</summary>
    private void ScrollToFocusedRun() => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
    {
        if (Model.FocusedRunId is not { } id)
        {
            return;
        }

        var index = Model.Runs.ToList().FindIndex(run => run.Id == id);
        if (index >= 0 && RunsList.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement card)
        {
            card.BringIntoView();
        }
    });

    /// <summary>Asks where to save the spreadsheet; null when cancelled.</summary>
    private static string? PickExportFile()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export activity",
            FileName = "TidyUpMyFiles activity.csv",
            DefaultExt = ".csv",
            Filter = "Spreadsheet (*.csv)|*.csv",
            AddExtension = true,
            OverwritePrompt = true,
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
