using System.Windows;
using System.Windows.Controls;
using TidyUpMyFiles.App.ViewModels;

namespace TidyUpMyFiles.App.Views;

public partial class GeneralView : UserControl
{
    public GeneralView(GeneralModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        InitializeComponent();
        Model = model;
        DataContext = model;
        model.ConfirmAllowScripts = () => MessageBox.Show(
            Window.GetWindow(this),
            "Scripts run with your permissions and can't be undone. Only turn this on if you wrote the script yourself.",
            "Allow scripts?",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    public GeneralModel Model { get; }
}
