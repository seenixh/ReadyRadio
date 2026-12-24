using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using InternetRadio.Services;
using InternetRadio.ViewModels;

namespace InternetRadio.Views;

public partial class MapView : UserControl
{
    private MapPageViewModel? _vm;

    public MapView()
    {
        InitializeComponent();
        MapActions.Attach(Map, () => _vm?.Stations);
        DataContextChanged += (_, _) => Attach(DataContext as MapPageViewModel);
        Unloaded += (_, _) => Attach(null);
        Loaded += (_, _) => Attach(DataContext as MapPageViewModel);
    }

    private void Attach(MapPageViewModel? vm)
    {
        if (ReferenceEquals(vm, _vm)) return;
        if (_vm != null)
        {
            _vm.FrameRequested -= Vm_FrameRequested;
            _vm.AllChanged -= Vm_AllChanged;
        }
        _vm = vm;
        if (_vm == null) return;
        _vm.FrameRequested += Vm_FrameRequested;
        _vm.AllChanged += Vm_AllChanged;
    }

    private void Vm_FrameRequested(object? sender, IReadOnlyList<MapStation> stations) => Map.Show(stations);

    // The filters, under their button
    private FilterPicker? _filters;
    private long _filtersClosed;

    private void Vm_AllChanged(object? sender, EventArgs e) => _filters?.Reload();

    private void Filters_Click(object sender, RoutedEventArgs e)
    {
        // (the press that closed it was on the button itself: that's what it was for)
        if (_vm is not { } vm || _filters != null || Environment.TickCount64 - _filtersClosed < 500) return;
        (var popup, _filters) = FilterPicker.Open(FiltersButton, () => vm.All, themed: true, WidgetPlacement.RoomBy(FiltersButton),
            (size, button, shadow) =>
            {
                Point under = new(-shadow, button.Height + 4 - shadow), over = new(-shadow, -size.Height - 4 + shadow);
                // Under the button, unless it would reach over the taskbar there and has more room over it
                var room = WidgetPlacement.RoomAround(FiltersButton);
                double height = (size.Height - 2 * shadow) / VisualTreeHelper.GetDpi(FiltersButton).DpiScaleY + 4;
                return height > room.Under && room.Over > room.Under ? [over, under] : [under, over];
            });
        popup.Closed += (_, _) =>
        {
            _filters = null;
            _filtersClosed = FiltersButton.IsMouseOver ? Environment.TickCount64 : 0;
        };
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Map.ZoomBy(1.8);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Map.ZoomBy(1 / 1.8);
    private void Fit_Click(object sender, RoutedEventArgs e) => Map.FitWorld();

    private void FilterBox_KeyDown(object sender, KeyEventArgs e)
    {
        // Enter frames what matches straight away; Escape clears the search
        if (e.Key == Key.Escape) _vm?.ClearFilterCommand.Execute(null);
        else if (e.Key == Key.Enter && _vm?.Stations is { Count: > 0 } found && !string.IsNullOrWhiteSpace(_vm.Filter)) Map.Show(found);
    }
}
