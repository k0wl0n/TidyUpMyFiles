using System.Windows;
using System.Windows.Controls;
using TidyUpMyFiles.App.ViewModels;

namespace TidyUpMyFiles.App.Views;

public partial class AIView : UserControl
{
    public AIView(AIModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        InitializeComponent();
        Model = model;
        DataContext = model;
    }

    public AIModel Model { get; }

    // The key goes straight from the password box to Credential Manager and the box is cleared; it is never bound to a property.
    private void OnSaveKey(object sender, RoutedEventArgs e)
    {
        Model.SaveKey(KeyBox.Password);
        KeyBox.Clear();
    }
}
