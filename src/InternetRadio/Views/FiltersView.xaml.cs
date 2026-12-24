using System.Windows.Controls;
using InternetRadio.ViewModels;

namespace InternetRadio.Views;

/// <summary>The library's Filters page: the filters of the world map and of the random button.</summary>
public partial class FiltersView : UserControl
{
    public FiltersView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not FiltersPageViewModel vm) return;
            var picker = new FilterPicker(vm.Use);
            picker.AsPage();
            picker.UseChanged += (_, _) => vm.Use = picker.Use;
            Host.Child = picker;
        };
    }
}
