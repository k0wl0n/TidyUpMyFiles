using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TidyUpMyFiles.App.ViewModels;

namespace TidyUpMyFiles.App.Views;

public partial class RulesView : UserControl
{
    public RulesView(RulesListModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        InitializeComponent();
        Model = model;
        DataContext = model;
        model.ConfirmRemoveFolder = question =>
            MessageBox.Show(Window.GetWindow(this), question, "Remove folder?", MessageBoxButton.OKCancel, MessageBoxImage.Question)
                == MessageBoxResult.OK;
        model.ConfirmMakeAllLive = question =>
            MessageBox.Show(Window.GetWindow(this), question, "Make all live?", MessageBoxButton.OKCancel, MessageBoxImage.Question)
                == MessageBoxResult.OK;
    }

    public RulesListModel Model { get; }

    /// <summary>Delete removes the selection; Alt+Up and Alt+Down move the selected rule.</summary>
    private void Rows_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
        {
            Run(Model.RemoveCommand, e);
        }
        else if (key == Key.Up && Keyboard.Modifiers == ModifierKeys.Alt)
        {
            Run(Model.MoveUpCommand, e);
        }
        else if (key == Key.Down && Keyboard.Modifiers == ModifierKeys.Alt)
        {
            Run(Model.MoveDownCommand, e);
        }
    }

    private void Run(RelayCommand command, KeyEventArgs e)
    {
        if (!command.CanExecute(null))
        {
            return;
        }

        command.Execute(null);
        e.Handled = true;

        // The rows are rebuilt after a move or removal; keep the keyboard on the selected row.
        Dispatcher.BeginInvoke(() =>
        {
            if (RowList.SelectedItem is { } selected && RowList.ItemContainerGenerator.ContainerFromItem(selected) is ListBoxItem item)
            {
                item.Focus();
            }
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }
}
