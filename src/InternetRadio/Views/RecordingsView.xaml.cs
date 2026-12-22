using System.Windows.Controls;
using System.Windows.Input;
using InternetRadio.ViewModels;

namespace InternetRadio.Views;

public partial class RecordingsView : UserControl
{
    public RecordingsView()
    {
        InitializeComponent();
    }

    private void Grid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (!GridRows.IsOnRow(sender, e)) return; // a heading, the scroll bar or the space under the rows
        if (DataContext is RecordingsPageViewModel vm && vm.Selected != null) vm.OpenCommand.Execute(vm.Selected);
    }
}
