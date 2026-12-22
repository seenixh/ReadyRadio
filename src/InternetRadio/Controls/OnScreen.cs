using System.Windows;

namespace InternetRadio.Controls;

/// <summary>
/// Whether a control can be seen: it's on a window that shows and isn't minimized. WPF calls a control on a minimized
/// window visible, so what moves (the meters, the analyzer, the visualizer) would go on being drawn for nobody.
/// </summary>
public static class OnScreen
{
    public static bool Is(FrameworkElement control) =>
        control.IsLoaded && control.IsVisible && Window.GetWindow(control) is not { WindowState: WindowState.Minimized };

    /// <summary>Calls back when that may have changed: the control shows or hides, or its window is minimized or comes back.</summary>
    public static void Watch(FrameworkElement control, Action changed)
    {
        Window? window = null;
        void OnState(object? sender, EventArgs e) => changed();
        void Leave()
        {
            if (window != null) window.StateChanged -= OnState;
            window = null;
        }
        control.Loaded += (_, _) =>
        {
            Leave();
            window = Window.GetWindow(control);
            if (window != null) window.StateChanged += OnState;
            changed();
        };
        control.Unloaded += (_, _) =>
        {
            Leave();
            changed();
        };
        control.IsVisibleChanged += (_, _) => changed();
    }
}
