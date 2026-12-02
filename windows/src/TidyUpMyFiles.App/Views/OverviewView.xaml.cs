using System.Windows;
using System.Windows.Controls;
using TidyUpMyFiles.App.ViewModels;

namespace TidyUpMyFiles.App.Views;

public partial class OverviewView : UserControl
{
    public OverviewView(OverviewModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        InitializeComponent();
        Model = model;
        DataContext = model;
    }

    public OverviewModel Model { get; }

    /// <summary>Going live moves files without asking, so it is confirmed first.</summary>
    private void TurnThemOn_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(Window.GetWindow(this), OverviewModel.GoLiveExplanation, Model.GoLiveQuestion,
            MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.OK)
        {
            Model.MakeRecommendedLive();
        }
    }
}
