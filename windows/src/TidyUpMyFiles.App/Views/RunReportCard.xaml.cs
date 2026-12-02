using System.Windows.Controls;
using TidyUpMyFiles.App.ViewModels;

namespace TidyUpMyFiles.App.Views;

public partial class RunReportCard : UserControl
{
    public RunReportCard(RunReportModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        InitializeComponent();
        Model = model;
        DataContext = model;
    }

    public RunReportModel Model { get; }
}
