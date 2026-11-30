using System.Windows;
using System.Windows.Controls;
using TidyUpMyFiles.App.ViewModels;

namespace TidyUpMyFiles.App.Views;

public partial class SmartTrashView : UserControl
{
    public SmartTrashView(SmartTrashModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        InitializeComponent();
        Model = model;
        DataContext = model;
        model.Confirm = (title, text) =>
            MessageBox.Show(Window.GetWindow(this), text, title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    public SmartTrashModel Model { get; }
}
