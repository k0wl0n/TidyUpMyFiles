using System.Windows.Controls;
using TidyUpMyFiles.App.ViewModels;

namespace TidyUpMyFiles.App.Views;

public partial class PreviewView : UserControl
{
    public PreviewView(PreviewModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        InitializeComponent();
        Model = model;
        DataContext = model;
    }

    public PreviewModel Model { get; }
}
