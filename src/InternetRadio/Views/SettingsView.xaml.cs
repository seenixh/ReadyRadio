using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace InternetRadio.Views;

public partial class SettingsView : UserControl
{
    /// <summary>The page on screen, if it is; and a card to scroll to once the page shows.</summary>
    private static SettingsView? _shown;
    private static string? _pending;

    public SettingsView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _shown = this;
            if (_pending != null) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, ShowPending);
        };
        Unloaded += (_, _) => { if (_shown == this) _shown = null; };
    }

    /// <summary>Scrolls the page to one of its cards (by name, such as "LyricsCard"): now if it's showing, or when it does.</summary>
    public static void ShowCard(string name)
    {
        _pending = name;
        if (_shown is { IsLoaded: true } view) view.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, view.ShowPending);
    }

    private void ShowPending()
    {
        if (_pending == null) return;
        var name = _pending;
        _pending = null;
        if (FindName(name) is not FrameworkElement card || Scroller.Content is not UIElement content) return;
        Scroller.UpdateLayout();
        var top = card.TranslatePoint(new Point(0, 0), content).Y;
        Scroller.ScrollToVerticalOffset(Math.Max(0, top - 12));
    }
}
