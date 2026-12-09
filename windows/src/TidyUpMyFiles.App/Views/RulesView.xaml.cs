using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Forms = System.Windows.Forms;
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
        {
            var dialog = MakeAllLiveDialog(question);
            var owner = new WindowInteropHelper(Window.GetWindow(this)).Handle;
            return Forms.TaskDialog.ShowDialog(owner, dialog) == dialog.Buttons[0];
        };
    }

    public RulesListModel Model { get; }

    /// <summary>The "Make all live?" question, with the same buttons as the Mac: Make Live and Cancel.</summary>
    public static Forms.TaskDialogPage MakeAllLiveDialog(string question)
    {
        var cancel = Forms.TaskDialogButton.Cancel;
        return new Forms.TaskDialogPage
        {
            Caption = "TidyUpMyFiles",
            Heading = "Make all live?",
            Text = question,
            Icon = Forms.TaskDialogIcon.Information,
            Buttons = { new Forms.TaskDialogButton("Make Live"), cancel },
            DefaultButton = cancel,
        };
    }

    /// <summary>Opens a sidebar row's right-click menu from the keyboard; null when the row has none.</summary>
    public static ContextMenu? OpenRowMenu(ListBoxItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (WithMenu(item) is not { ContextMenu: { } menu } owner)
        {
            return null;
        }

        menu.PlacementTarget = owner;
        menu.DataContext = owner.DataContext;
        menu.IsOpen = true;
        return menu;
    }

    private static FrameworkElement? WithMenu(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is FrameworkElement { ContextMenu: not null } found)
            {
                return found;
            }

            if (WithMenu(child) is { } deeper)
            {
                return deeper;
            }
        }

        return null;
    }

    /// <summary>Delete removes the selection; Alt+Up and Alt+Down move the selected rule; Shift+F10 or the Menu key opens its menu.</summary>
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
        else if ((key == Key.Apps || (key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift))
                 && RowList.ItemContainerGenerator.ContainerFromItem(RowList.SelectedItem) is ListBoxItem selected)
        {
            // The menus sit on the row's content, which the keyboard never focuses; open them for the selected row.
            e.Handled = OpenRowMenu(selected) is not null;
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
