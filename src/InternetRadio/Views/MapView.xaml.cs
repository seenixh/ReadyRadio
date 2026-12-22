using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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

    // The languages to show, under their button
    private LanguagePicker? _languages;
    private long _languagesClosed;

    private void Vm_AllChanged(object? sender, EventArgs e) => _languages?.Reload();

    private void Language_Click(object sender, RoutedEventArgs e)
    {
        // (the press that closed it was on the button itself: that's what it was for)
        if (_vm is not { } vm || _languages != null || Environment.TickCount64 - _languagesClosed < 500) return;
        (var popup, _languages) = LanguagePicker.Open(LanguageButton, () => vm.All, themed: true,
            (size, button, shadow) => [new Point(-shadow, button.Height + 4 - shadow), new Point(-shadow, -size.Height - 4 + shadow)]);
        popup.Closed += (_, _) =>
        {
            _languages = null;
            _languagesClosed = LanguageButton.IsMouseOver ? Environment.TickCount64 : 0;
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
