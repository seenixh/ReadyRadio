using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using InternetRadio.Models;
using InternetRadio.Services;
using InternetRadio.ViewModels;

namespace InternetRadio.Views;

/// <summary>
/// What the radio's preset buttons do besides playing, on both radio styles: hold one down to put the station playing
/// on it, right-click it for a window of your saved stations to choose one from, and a brief note over it says what went on
/// it. A preset button's style sets <c>RadioPresets.IsKey</c>; its DataContext is its <see cref="PresetKey"/>. The
/// numbers on the modern radio's LCD are preset buttons too, which blink as a station goes on them (<c>Blinks</c>).
/// The random key's window and notes use the same cards.
/// </summary>
public static class RadioPresets
{
    /// <summary>How long a button is held down to put the station playing on it.</summary>
    private static readonly TimeSpan HoldTime = TimeSpan.FromSeconds(0.8);
    /// <summary>How long a note stays over the button.</summary>
    private static readonly TimeSpan NoteTime = TimeSpan.FromSeconds(3.2);
    private const double Shadow = 12; // the see-through margin a card's shadow is drawn in

    public static readonly DependencyProperty IsKeyProperty = DependencyProperty.RegisterAttached(
        "IsKey", typeof(bool), typeof(RadioPresets), new PropertyMetadata(false, OnIsKeyChanged));

    public static bool GetIsKey(DependencyObject d) => (bool)d.GetValue(IsKeyProperty);
    public static void SetIsKey(DependencyObject d, bool value) => d.SetValue(IsKeyProperty, value);

    /// <summary>A number on the LCD, which blinks as a station is stored on it.</summary>
    public static readonly DependencyProperty BlinksProperty = DependencyProperty.RegisterAttached(
        "Blinks", typeof(bool), typeof(RadioPresets), new PropertyMetadata(false));

    public static bool GetBlinks(DependencyObject d) => (bool)d.GetValue(BlinksProperty);
    public static void SetBlinks(DependencyObject d, bool value) => d.SetValue(BlinksProperty, value);

    private static readonly DoubleAnimationUsingKeyFrames Blink = MakeBlink();

    /// <summary>Three blinks, like a car radio's display.</summary>
    private static DoubleAnimationUsingKeyFrames MakeBlink()
    {
        var blink = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        for (int i = 0; i < 6; i++)
            blink.KeyFrames.Add(new DiscreteDoubleKeyFrame(i % 2 == 0 ? 0.1 : 1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(170 * i))));
        blink.Duration = TimeSpan.FromMilliseconds(170 * 6);
        blink.Freeze();
        return blink;
    }

    private static readonly ConditionalWeakTable<Button, KeyHandler> Handlers = new();

    private static void OnIsKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Button button && e.NewValue is true && !Handlers.TryGetValue(button, out _))
            Handlers.Add(button, new KeyHandler(button));
    }

    // ------------------------------------------------------------------ the note

    private static Popup? _note;
    private static DispatcherTimer? _noteTimer;

    /// <summary>Shows a note over a preset button for a few seconds (a click on it closes it sooner).</summary>
    private static void ShowNote(FrameworkElement key, PresetNote note)
    {
        CloseNote();
        var text = new StackPanel { MaxWidth = 300 };
        text.Children.Add(new TextBlock { Text = note.Title, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        text.Children.Add(new TextBlock
        {
            Text = note.Text,
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0),
        });
        var card = Card(text, new Thickness(14, 9, 16, 11));
        card.Cursor = Cursors.Hand;
        card.MouseLeftButtonDown += (_, _) => CloseNote(); // a press that starts on it (not letting go of a held button)
        var popup = Over(key, card, staysOpen: true);
        _note = popup;
        popup.IsOpen = true;
        _noteTimer = new DispatcherTimer { Interval = NoteTime };
        _noteTimer.Tick += (_, _) => CloseNote();
        _noteTimer.Start();
    }

    private static void CloseNote()
    {
        _noteTimer?.Stop();
        _noteTimer = null;
        if (_note != null) _note.IsOpen = false;
        _note = null;
    }

    // ------------------------------------------------------------------ the random key, which uses the same cards

    /// <summary>A note over the random key: why it played nothing.</summary>
    public static void ShowRandomNote(FrameworkElement key, string text) => ShowNote(key, new PresetNote(0, "Random station", text));

    /// <summary>The random key's window, to choose what it picks from.</summary>
    public static void OpenRandomPicker(FrameworkElement key, WidgetViewModel vm)
    {
        CloseNote();
        var picker = new RandomPicker(vm);
        picker.Fit(WidgetPlacement.RoomBy(key));
        var popup = Over(key, Shadowed(picker), staysOpen: false);
        picker.CloseRequested += (_, _) => popup.IsOpen = false;
        picker.FiltersRequested += (_, _) =>
        {
            popup.IsOpen = false;
            OpenRandomFilters(key, vm);
        };
        picker.PlayRequested += async (_, _) =>
        {
            popup.IsOpen = false;
            if (await vm.PlayRandomAsync(note => ShowRandomNote(key, note)) is { } why) ShowRandomNote(key, why);
        };
        popup.Opened += (_, _) => picker.Focus();
        popup.IsOpen = true;
    }

    /// <summary>
    /// The random key's filters, in place of its window they were opened from. Their arrow and Esc go back to it; a click anywhere
    /// else closes them, as it closes any of these.
    /// </summary>
    private static void OpenRandomFilters(FrameworkElement key, WidgetViewModel vm)
    {
        var picker = new FilterPicker(FilterFor.Random);
        picker.GoesBack("Back to the random button's menu");
        picker.Fit(WidgetPlacement.RoomBy(key));
        var popup = Over(key, Shadowed(picker), staysOpen: false);
        picker.CloseRequested += (_, _) =>
        {
            popup.IsOpen = false;
            OpenRandomPicker(key, vm);
        };
        popup.Opened += (_, _) => picker.Focus();
        popup.Closed += (_, _) => picker.ApplyEntries();
        popup.IsOpen = true;
    }

    /// <summary>A window over a key, with room around it for its shadow.</summary>
    private static Border Shadowed(FrameworkElement window) => new()
    {
        Child = Plain(window),
        Margin = new Thickness(Shadow),
        Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Direction = 270, Opacity = 0.5, Color = Colors.Black },
    };

    // ------------------------------------------------------------------ cards over a button

    /// <summary>
    /// A dark card like the radio map's key, with room around it for its shadow. It sets its own font, as a popup
    /// otherwise takes the bold little numbers of the button it's over.
    /// </summary>
    private static Border Card(UIElement content, Thickness padding) => Plain(new Border
    {
        Background = new SolidColorBrush(Color.FromRgb(0x16, 0x1A, 0x1F)),
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = padding,
        Margin = new Thickness(Shadow),
        Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Direction = 270, Opacity = 0.5, Color = Colors.Black },
        Child = content,
        UseLayoutRounding = true,
    });

    /// <summary>In the app's ordinary type, whatever a popup would take from what it's over.</summary>
    internal static T Plain<T>(T element) where T : FrameworkElement
    {
        TextElement.SetFontFamily(element, new FontFamily("Segoe UI Variable Text, Segoe UI"));
        TextElement.SetFontWeight(element, FontWeights.Normal);
        TextElement.SetFontSize(element, 13);
        TextElement.SetForeground(element, Brushes.White);
        return element;
    }

    /// <summary>
    /// A popup centered over a button (or under it, when there's no room above). On the LCD, it's over all the numbers,
    /// so it doesn't cover the rows above the one it's for.
    /// </summary>
    /// <remarks>
    /// The placement works in screen pixels, whatever size the radio is. The popup's size it gets leaves out the margin
    /// around the card that its shadow is drawn in, though the point it returns is for that margin's corner: so the size
    /// is taken from the card.
    /// </remarks>
    private static Popup Over(FrameworkElement key, UIElement child, bool staysOpen) => new()
    {
        PlacementTarget = key,
        Placement = PlacementMode.Custom,
        CustomPopupPlacementCallback = (_, target, _) =>
        {
            double dpi = VisualTreeHelper.GetDpi(key).DpiScaleY, shadow = Shadow * dpi, gap = 6;
            double width = child.DesiredSize.Width * dpi, height = child.DesiredSize.Height * dpi;
            double x = (target.Width - width) / 2;
            // How far the LCD's numbers go over and under this one
            double over = 0, under = 0;
            if (GetBlinks(key) && NumbersOf(key) is { } numbers && key.ActualHeight > 0)
            {
                double pixels = target.Height / key.ActualHeight;
                over = key.TranslatePoint(new Point(), numbers).Y * pixels;
                under = numbers.ActualHeight * pixels - over - target.Height;
            }
            return
            [
                new CustomPopupPlacement(new Point(x, -height + shadow - gap - over), PopupPrimaryAxis.Horizontal),
                new CustomPopupPlacement(new Point(x, target.Height - shadow + gap + under), PopupPrimaryAxis.Horizontal),
            ];
        },
        AllowsTransparency = true,
        PopupAnimation = PopupAnimation.Fade,
        StaysOpen = staysOpen,
        Child = child,
    };

    /// <summary>The block of numbers on the LCD that one is in.</summary>
    private static ItemsControl? NumbersOf(DependencyObject key)
    {
        for (var d = VisualTreeHelper.GetParent(key); d != null; d = VisualTreeHelper.GetParent(d))
            if (d is ItemsControl numbers) return numbers;
        return null;
    }

    /// <summary>
    /// Holding a button down for a moment does something of its own. The button comes back up then, so letting go of it
    /// isn't a click.
    /// </summary>
    public static void OnHold(Button button, Action held)
    {
        var hold = new DispatcherTimer { Interval = HoldTime };
        hold.Tick += (_, _) =>
        {
            hold.Stop();
            if (!button.IsPressed) return;
            button.ReleaseMouseCapture();
            held();
        };
        button.PreviewMouseLeftButtonDown += (_, _) => { hold.Stop(); hold.Start(); };
        button.PreviewMouseLeftButtonUp += (_, _) => hold.Stop();
        button.LostMouseCapture += (_, _) => hold.Stop();
    }

    // ------------------------------------------------------------------ one button

    private sealed class KeyHandler
    {
        private readonly Button _button;
        private WidgetViewModel? _vm;

        public KeyHandler(Button button)
        {
            _button = button;
            // Held down long enough: the station playing goes on it
            OnHold(button, () => { if (_button.DataContext is PresetKey key) Model()?.HoldPreset(key.Number); });
            // Its own window, not the radio's menu
            button.ContextMenuOpening += (_, e) =>
            {
                e.Handled = true;
                OpenStations();
            };
            button.Loaded += (_, _) => Hook();
            button.Unloaded += (_, _) => Unhook();
            if (button.IsLoaded) Hook();
        }

        private WidgetViewModel? Model() => Window.GetWindow(_button)?.DataContext as WidgetViewModel;

        private void Hook()
        {
            if (_vm != null || Model() is not { } vm) return;
            _vm = vm;
            vm.PresetNoted += OnNoted;
        }

        private void Unhook()
        {
            if (_vm != null) _vm.PresetNoted -= OnNoted;
            _vm = null;
        }

        private void OnNoted(object? sender, PresetNote note)
        {
            if (_button.DataContext is not PresetKey key || key.Number != note.Number || !_button.IsVisible) return;
            // A radio can have two buttons for a preset: with the visualizer on the whole radio, its own preset buttons
            // stand in for the radio's, faded out under it. The note goes over the one in view.
            var window = Window.GetWindow(_button);
            double shown = Shown(_button);
            foreach (var (other, _) in Handlers)
            {
                if (other != _button && other.IsVisible && other.DataContext is PresetKey k && k.Number == note.Number
                    && Window.GetWindow(other) == window && Shown(other) > shown) return;
            }
            ShowNote(_button, note);
            if (note.Stored && GetBlinks(_button)) _button.BeginAnimation(UIElement.OpacityProperty, Blink);
        }

        /// <summary>How much of a button shows: its own opacity times its containers'.</summary>
        private static double Shown(DependencyObject element)
        {
            double opacity = 1;
            for (var d = element; d != null; d = VisualTreeHelper.GetParent(d))
                if (d is UIElement e) opacity *= e.Opacity;
            return opacity;
        }

        /// <summary>The window of saved stations to choose one from for this button, the ones with the most stars first.</summary>
        private void OpenStations()
        {
            if (_button.DataContext is not PresetKey key || Model() is not { } vm) return;
            CloseNote();
            var app = App.Instance;
            var onButtons = new Dictionary<string, List<int>>();
            for (int n = 1; n <= StationPresetsService.Count; n++)
                if (app.Presets.StationAt(n) is { } s)
                {
                    if (!onButtons.TryGetValue(s.Id, out var numbers)) onButtons[s.Id] = numbers = new List<int>();
                    numbers.Add(n);
                }
            PresetPickerRow Row(Station s, double stars) => new(s, s.Name, Detail(s, onButtons.GetValueOrDefault(s.Id)), stars, key.Station?.Id == s.Id,
                // On another button: it goes on one at a time
                app.Presets.ButtonOf(s.Id, key.Number) is var other and > 0 && key.Station?.Id != s.Id
                    ? $"It's on {app.Presets.Describe(other)}. To put it here, {app.Presets.HowToFree(other)}"
                    : null);
            var rows = app.Library.Stations.Select(s => (Station: s, Stars: s.Rating))
                .OrderByDescending(x => x.Stars).ThenBy(x => x.Station.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(x => Row(x.Station, x.Stars))
                .ToList();

            var picker = new PresetPicker(key.Number, key.Station, rows, vm.SecondPresetRow, vm.LcdKeys.Count);
            var shadowed = new Border { Child = Plain(picker), Margin = new Thickness(Shadow), Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Direction = 270, Opacity = 0.5, Color = Colors.Black } };
            var popup = Over(_button, shadowed, staysOpen: false);
            picker.CloseRequested += (_, _) => popup.IsOpen = false;
            picker.Picked += (_, station) =>
            {
                popup.IsOpen = false;
                vm.PutOnPreset(key.Number, station);
            };
            picker.EmptyRequested += (_, _) =>
            {
                popup.IsOpen = false;
                vm.EmptyPreset(key.Number);
            };
            picker.SavedStationsRequested += (_, _) =>
            {
                popup.IsOpen = false;
                app.ShowSavedStationsPage();
            };
            picker.SecondRowToggled += (_, _) =>
            {
                popup.IsOpen = false;
                vm.SecondPresetRow = !vm.SecondPresetRow;
            };
            picker.LcdCountPicked += (_, count) =>
            {
                popup.IsOpen = false;
                app.Presets.LcdCount = count;
            };
            popup.Opened += (_, _) => picker.Focus();
            popup.IsOpen = true;
        }

        /// <summary>"On preset 2 · Germany · pop, rock" (the presets first, so a long line doesn't hide them)</summary>
        private static string Detail(Station s, List<int>? buttons)
        {
            var parts = new List<string>();
            if (buttons is { Count: > 0 })
                parts.Add((buttons.Count == 1 ? "On preset " : "On presets ") +
                          (buttons.Count == 1 ? $"{buttons[0]}" : string.Join(", ", buttons.Take(buttons.Count - 1)) + $" and {buttons[^1]}"));
            if (!string.IsNullOrWhiteSpace(s.Country)) parts.Add(s.Country!);
            var genres = string.Join(", ", s.TagsDisplay.Split(", ", StringSplitOptions.RemoveEmptyEntries).Take(2));
            if (genres.Length > 0) parts.Add(genres);
            return parts.Count > 0 ? string.Join(" · ", parts) : " ";
        }
    }
}
