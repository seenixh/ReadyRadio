using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using InternetRadio.Controls;
using InternetRadio.ViewModels;

namespace InternetRadio.Views;

/// <summary>What a favorite card looks like on a radio: that radio's screen, and the ink on it.</summary>
/// <param name="Screen">Behind the picture and the words.</param>
/// <param name="Frame">Around the screen, on the panel.</param>
/// <param name="Ink">The picture and the words.</param>
/// <param name="Lit">The screen is light, as the lit dial is: the card's is a shade darker, rather than lighter.</param>
/// <param name="Glass">The screen is behind glass, as the modern radio's is.</param>
/// <param name="Own">The radio's own panel when no finish is chosen; null for the VU meters' metal.</param>
public sealed record CardLook(Brush Screen, Brush Frame, double FrameWidth, Brush Ink, bool Lit, bool Glass, PanelFinish? Own);

/// <summary>
/// The card that says a station was saved, or a song went on the favorite songs (or that it was removed), when its button on the radio is pressed:
/// a window over the radio that rises and fades away, in 2 seconds. It's as big for the radio at every
/// size of it, also while it's being resized. It never takes the focus, and clicks go through it to the radio.
/// </summary>
public static class FavoriteCard
{
    // The red of a card that says something was removed: bright on a dark screen, deep on a lit dial
    private static readonly Brush RedOnDark = Solid(0xFFFF5A54), RedOnLit = Solid(0xFFA00C08);

    // Over the card's screen and its panel, so it stands out from the radio it's made like: lighter on dark ones, darker
    // on light ones
    private static readonly Brush LighterScreen = Solid(0x14C8D8F0), DarkerScreen = Solid(0x16301800), LighterPanel = Solid(0x1AFFFFFF), DarkerPanel = Solid(0x20000000);

    private static Brush Solid(uint argb)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        brush.Freeze();
        return brush;
    }

    // The card, how far it rises, the room around it for its shadow, and the panel around its screen, on a radio at its
    // full size
    private const double CardWidth = 236, Rise = 130, Around = 22, Rim = 9, Corner = 14;
    private static readonly TimeSpan RiseTime = TimeSpan.FromSeconds(1.5), FadeIn = TimeSpan.FromSeconds(0.2), FadeOut = TimeSpan.FromSeconds(0.5);

    // The mockups' lettering is Poppins; Century Gothic is the closest one Windows PCs often have
    private static readonly FontFamily Lettering = new("Poppins, Century Gothic, Segoe UI");
    private static Window? _showing;

    /// <param name="body">The radio itself, which the card rises over the middle of.</param>
    /// <param name="scale">What the radio is scaled by.</param>
    public static void Show(Window radio, FrameworkElement body, ScaleTransform scale, FavoriteNote note, CardLook look)
    {
        _showing?.Close();
        if (!radio.IsVisible || radio.WindowState == WindowState.Minimized) return;

        var card = Card(note, look);
        // Drawn once, as a picture: only that moves and fades
        var drawn = new BitmapCache();
        card.CacheMode = drawn;
        card.Measure(new Size(CardWidth, double.PositiveInfinity));
        double height = card.DesiredSize.Height;
        var move = new TranslateTransform();
        card.RenderTransform = move;
        card.VerticalAlignment = VerticalAlignment.Bottom;
        card.Margin = new Thickness(Around);
        var size = new ScaleTransform();
        var stage = new Grid { Width = CardWidth + 2 * Around, Height = height + Rise + 2 * Around, LayoutTransform = size };
        stage.Children.Add(card);
        var window = new Window
        {
            Title = $"{App.AppName}: favorite",
            Owner = radio,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowActivated = false,
            ShowInTaskbar = false,
            Focusable = false,
            IsHitTestVisible = false,
            Topmost = radio.Topmost,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Content = stage,
        };

        // As big as the radio is, over the middle of the radio itself, starting level with its bottom edge
        void Place()
        {
            if (PresentationSource.FromVisual(body)?.CompositionTarget is not { } target) return;
            double by = scale.ScaleX;
            if (size.ScaleX != by || drawn.RenderAtScale != by * target.TransformToDevice.M11)
            {
                size.ScaleX = size.ScaleY = by;
                drawn.RenderAtScale = by * target.TransformToDevice.M11;
                window.Width = stage.Width * by;
                window.Height = stage.Height * by;
            }
            var middle = target.TransformFromDevice.Transform(body.PointToScreen(new Point(body.ActualWidth / 2, body.ActualHeight)));
            window.Left = middle.X - window.Width / 2;
            // Its top stays on the screen when the radio is near the top edge
            window.Top = Math.Max(SystemParameters.VirtualScreenTop, middle.Y - window.Height);
        }
        void OnRadioSize(object sender, SizeChangedEventArgs e) => Place();
        window.Width = stage.Width;
        window.Height = stage.Height;
        Place();
        radio.SizeChanged += OnRadioSize;
        window.SourceInitialized += (_, _) => Native.LetClicksThrough(new WindowInteropHelper(window).Handle);
        window.Closed += (_, _) =>
        {
            radio.SizeChanged -= OnRadioSize;
            if (ReferenceEquals(_showing, window)) _showing = null;
        };
        _showing = window;

        // Windows' "Animation effects" setting off: the card stays put, then goes
        bool moves = SystemParameters.ClientAreaAnimation;
        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(FadeIn)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(RiseTime)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(RiseTime + FadeOut)));
        fade.Completed += (_, _) => window.Close();
        card.Opacity = 0;
        window.Show();
        card.BeginAnimation(UIElement.OpacityProperty, fade);
        if (moves) move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, -Rise, RiseTime + FadeOut));
    }

    /// <summary>
    /// The card, made like a unit of the radio it's over: the radio's panel around a screen like the radio's own, with
    /// the picture and the words in the radio's text color, or in red when something was removed.
    /// </summary>
    private static FrameworkElement Card(FavoriteNote note, CardLook look)
    {
        var ink = note.Added ? look.Ink : look.Lit ? RedOnLit : RedOnDark;
        string kind = note.IsStation ? "STATION" : "SONG";
        string what = (note.IsStation, note.Added) switch
        {
            (true, true) => "SAVED",
            (true, false) => "REMOVED",
            (false, true) => "FAVORITE ADDED",
            _ => "FAVORITE REMOVED",
        };
        // The picture is a silhouette, filled with the ink
        var picture = new BitmapImage(new Uri($"pack://application:,,,/Assets/{(note.IsStation ? "favorite-station" : "favorite-song")}.png"));
        double high = note.IsStation ? 60 : 62;
        var art = new Rectangle
        {
            Height = high, Width = high * picture.PixelWidth / picture.PixelHeight, Margin = new Thickness(0, 0, 0, 8),
            HorizontalAlignment = HorizontalAlignment.Center, Fill = ink, OpacityMask = new ImageBrush(picture),
        };
        RenderOptions.SetBitmapScalingMode(art, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(art.OpacityMask, BitmapScalingMode.HighQuality);

        var lines = new StackPanel { Margin = new Thickness(8, 14, 8, 13) };
        lines.Children.Add(art);
        lines.Children.Add(Line(kind, 29, ink));
        lines.Children.Add(Line(what, note.Added ? 21 : 18, ink));
        // The name: large when it's short, smaller and on up to three lines when it's long
        double size = note.Name.Length <= 12 ? 27 : note.Name.Length <= 20 ? 21 : 17;
        var name = Line(note.Name, size, ink);
        name.Margin = new Thickness(0, 5, 0, 0);
        name.TextWrapping = TextWrapping.Wrap;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.LineHeight = Math.Round(size * 1.25);
        name.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        name.MaxHeight = name.LineHeight * (size < 20 ? 3 : 2);
        lines.Children.Add(name);

        var screen = new Grid();
        screen.Children.Add(new Border { CornerRadius = new CornerRadius(7), Background = look.Screen });
        screen.Children.Add(new Border { CornerRadius = new CornerRadius(7), Background = look.Lit ? DarkerScreen : LighterScreen });
        if (look.Glass) screen.Children.Add(new ScreenGlass { Margin = new Thickness(2) });
        screen.Children.Add(lines);
        var card = new Grid { Width = CardWidth, Effect = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 3, Direction = 270, Opacity = 0.7 } };
        card.Children.Add(new Panel(look.Own));
        card.Children.Add(new Border
        {
            // The frame's color behind the screen too, so the panel doesn't show in the seam between them
            Margin = new Thickness(Rim), CornerRadius = new CornerRadius(8), Background = look.Frame,
            Padding = new Thickness(look.FrameWidth), Child = screen,
        });
        AutomationProperties.SetName(card, note.IsStation ? $"Station {(note.Added ? "saved" : "removed")}: {note.Name}" : $"Song favorite {(note.Added ? "added" : "removed")}: {note.Name}");
        AutomationProperties.SetLiveSetting(card, AutomationLiveSetting.Polite);
        return card;
    }

    private static TextBlock Line(string text, double size, Brush ink) => new()
    {
        Text = text, FontFamily = Lettering, FontSize = size, Foreground = ink,
        TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
    };

    /// <summary>The radio's panel, in its finish: still, even while the visualizer plays on the radio's.</summary>
    private sealed class Panel(PanelFinish? own) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc)
        {
            if (ActualWidth < 1 || ActualHeight < 1) return;
            var all = new Rect(0, 0, ActualWidth, ActualHeight);
            var theme = VuTheme.Find(App.Instance.Settings.Current.VuMeterTheme);
            BrushedPlate.Draw(dc, all, theme, Corner, screws: false, own: own);
            bool light = (PanelFinish.Current ?? own)?.Light ?? VuMeterDeck.PlateFor(theme.Plate).Light;
            dc.DrawRoundedRectangle(light ? DarkerPanel : LighterPanel, null, all, Corner, Corner);
            // A dark line around it, so it stands out from a panel of the same finish
            dc.DrawRoundedRectangle(null, Edge, new Rect(0.5, 0.5, all.Width - 1, all.Height - 1), Corner, Corner);
        }

        private static readonly Pen Edge = MakeEdge();

        private static Pen MakeEdge()
        {
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0, 0, 0)), 1);
            pen.Freeze();
            return pen;
        }
    }

    private static class Native
    {
        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

        public static void LetClicksThrough(IntPtr hwnd) => SetWindowLongPtr(hwnd, GWL_EXSTYLE,
            (IntPtr)((long)GetWindowLongPtr(hwnd, GWL_EXSTYLE) | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE));
    }
}
