using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using InternetRadio.Controls;
using InternetRadio.ViewModels;

namespace InternetRadio.Views;

/// <summary>
/// The easter egg on both radios: new batteries. Ten clicks on the bare panel on each side of the radio turn it around
/// to show its back (<see cref="RadioBack"/>), where its old batteries can be changed. The music stops when the first
/// one comes out; when all are new the radio turns back around, and plays again if it was playing.
/// </summary>
internal sealed class BatteryTrick
{
    /// <summary>Clicks on the bare panel on each side of the radio that it takes to turn it around.</summary>
    private const int KnocksToTurn = 10;

    /// <summary>A longer pause than this between clicks starts the count again.</summary>
    private static readonly TimeSpan KnockGap = TimeSpan.FromSeconds(3);

    /// <summary>Half a turn: from facing you to edge-on.</summary>
    private static readonly Duration HalfTurn = TimeSpan.FromMilliseconds(260);

    private readonly WidgetViewModel _vm;
    private readonly Backlight? _light;
    private readonly FrameworkElement _front;
    private readonly RadioBack _back;
    private readonly ScaleTransform _turn;
    private readonly UIElement _shade;
    private readonly Action _prepare;

    private int _leftKnocks, _rightKnocks;
    private DateTime _lastKnock;
    private bool _turned, _turning, _resume;
    private int _turnNumber;

    /// <param name="front">Everything on the front of the radio. Hidden while it's turned around, it keeps its place in
    /// the layout, so the back is exactly the same size.</param>
    /// <param name="turn">Scales the whole radio about its middle.</param>
    /// <param name="shade">Darkens the radio as it turns edge-on.</param>
    /// <param name="prepare">Sets up the back for the units on the radio now, just before it turns.</param>
    public BatteryTrick(Window radio, WidgetViewModel vm, Backlight? light, FrameworkElement front, RadioBack back,
        ScaleTransform turn, UIElement shade, Action prepare)
    {
        _vm = vm;
        _light = light;
        _front = front;
        _back = back;
        _turn = turn;
        _shade = shade;
        _prepare = prepare;

        back.Light = light;
        back.PowerCut += (_, _) => CutPower();
        back.Finished += (_, _) => TurnAround(toBack: false);
        back.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState != MouseButtonState.Pressed || e.Handled || _turning) return;
            try { radio.DragMove(); } catch (InvalidOperationException) { }
        };
        back.ContextMenu = new ContextMenu();
        back.ContextMenu.Items.Add(WidgetMenu.Command("Turn the radio back around", "\uE7AD", TurnFrontAgain, "Esc"));
        // Hidden while turned around, it comes back facing you
        radio.IsVisibleChanged += (_, _) =>
        {
            if (!radio.IsVisible && IsAway) FaceFrontNow();
        };
    }

    /// <summary>The radio is turned around, or turning.</summary>
    private bool IsAway => _turned || _turning;

    /// <summary>
    /// Counts a click on the empty panel to the left or right of the radio. Ten on each side, in any order and without a
    /// long pause, turn the radio around to show its back. True when this one did.
    /// </summary>
    public bool Knock(bool left, bool right)
    {
        if (IsAway || !(left || right)) return false;
        var now = DateTime.UtcNow;
        if (now - _lastKnock > KnockGap) _leftKnocks = _rightKnocks = 0;
        _lastKnock = now;
        if (left) _leftKnocks++;
        else _rightKnocks++;
        if (_leftKnocks < KnocksToTurn || _rightKnocks < KnocksToTurn) return false;
        _leftKnocks = _rightKnocks = 0;
        TurnAround(toBack: true);
        return true;
    }

    /// <summary>Turned around, the radio's controls are out of reach: Esc turns it back, and other keys do nothing.</summary>
    public bool TakesKey(KeyEventArgs e)
    {
        if (!IsAway) return false;
        if (e.Key == Key.Escape) TurnFrontAgain();
        e.Handled = true;
        return true;
    }

    /// <summary>
    /// Spins the radio about its upright axis: it narrows to its edge and darkens, the other side takes its place, and
    /// it widens again. Back at the front, it plays again if new batteries cut the music.
    /// </summary>
    private void TurnAround(bool toBack)
    {
        if (_turning || _turned == toBack) return;
        _turning = true;
        int turn = ++_turnNumber;
        _light?.Dim(true);
        if (toBack) _prepare();
        var away = new DoubleAnimation(1, 0, HalfTurn) { EasingFunction = new SineEase { EasingMode = EasingMode.EaseIn } };
        away.Completed += (_, _) =>
        {
            if (turn != _turnNumber) return;
            ShowSide(toBack);
            var toward = new DoubleAnimation(0, 1, HalfTurn) { EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut } };
            toward.Completed += (_, _) =>
            {
                if (turn != _turnNumber) return;
                StopTurning();
                _light?.Dim(false);
                _turned = toBack;
                if (!toBack) Resume();
            };
            _turn.BeginAnimation(ScaleTransform.ScaleXProperty, toward);
            _shade.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.6, 0, HalfTurn));
        };
        _turn.BeginAnimation(ScaleTransform.ScaleXProperty, away);
        // It lifts a little as it turns
        _turn.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(1, 0.95, HalfTurn) { AutoReverse = true, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
        _shade.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 0.6, HalfTurn));
    }

    private void StopTurning()
    {
        _turn.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _turn.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _shade.BeginAnimation(UIElement.OpacityProperty, null);
        _turn.ScaleX = _turn.ScaleY = 1;
        _shade.Opacity = 0;
        _turning = false;
    }

    private void ShowSide(bool back)
    {
        _front.Visibility = back ? Visibility.Hidden : Visibility.Visible;
        _back.Visibility = back ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The first old battery came out: the music stops until the radio is turned back around.</summary>
    private void CutPower()
    {
        _light?.Dim(true); // no batteries, no light
        _resume = _vm.Player.IsActive;
        if (_resume) _vm.Player.Stop();
    }

    private void Resume()
    {
        if (!_resume) return;
        _resume = false;
        if (!_vm.Player.IsActive) _vm.Power();
    }

    /// <summary>Esc, or the back's menu: the radio turns back around, whatever state its batteries are in.</summary>
    private void TurnFrontAgain()
    {
        if (_turned && !_turning) TurnAround(toBack: false);
    }

    /// <summary>Facing front again at once, with no turn: for when the radio is hidden while it's turned around.</summary>
    private void FaceFrontNow()
    {
        _turnNumber++;
        StopTurning();
        _light?.Dim(false);
        ShowSide(false);
        _back.Reset();
        _turned = false;
        Resume();
    }
}
