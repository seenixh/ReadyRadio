using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace InternetRadio.Controls;

/// <summary>
/// The volume on the modern radio's LCD: a row of rising bars, lit up to the level. Press or drag anywhere on it to set
/// the volume there. The bars go dim while the radio is muted.
/// </summary>
public sealed class LcdVolume : FrameworkElement
{
    private const int Bars = 16;
    private const double Gap = 1.8, Lowest = 0.28, MutedStrength = 0.35;

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(LcdVolume),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty IsMutedProperty = DependencyProperty.Register(nameof(IsMuted), typeof(bool), typeof(LcdVolume),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LitProperty = DependencyProperty.Register(nameof(Lit), typeof(Brush), typeof(LcdVolume),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty UnlitProperty = DependencyProperty.Register(nameof(Unlit), typeof(Brush), typeof(LcdVolume),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The volume, 0 to 100.</summary>
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    public bool IsMuted { get => (bool)GetValue(IsMutedProperty); set => SetValue(IsMutedProperty, value); }

    /// <summary>The bars up to the level, and the ones past it.</summary>
    public Brush Lit { get => (Brush)GetValue(LitProperty); set => SetValue(LitProperty, value); }

    public Brush Unlit { get => (Brush)GetValue(UnlitProperty); set => SetValue(UnlitProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // the gaps can be pressed too
        double bar = (w - Gap * (Bars - 1)) / Bars, level = Math.Clamp(Value, 0, 100) / 100 * Bars;
        if (bar <= 0) return;
        for (int i = 0; i < Bars; i++)
        {
            double height = h * (Lowest + (1 - Lowest) * i / (Bars - 1));
            var at = new Rect(i * (bar + Gap), h - height, bar, height);
            dc.DrawRoundedRectangle(Unlit, null, at, 0.6, 0.6);
            // The last one lit is as bright as the part of it the level reaches
            double lit = Math.Clamp(level - i, 0, 1) * (IsMuted ? MutedStrength : 1);
            if (lit <= 0) continue;
            dc.PushOpacity(lit);
            dc.DrawRoundedRectangle(Lit, null, at, 0.6, 0.6);
            dc.Pop();
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        e.Handled = true; // not a drag of the radio
        if (CaptureMouse()) SetFrom(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsMouseCaptured) SetFrom(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsMouseCaptured) return;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    // Full a little before the right end and off a little after the left one, so both are easy to reach
    private void SetFrom(MouseEventArgs e)
    {
        const double end = 2;
        double w = ActualWidth - 2 * end;
        if (w > 0) SetCurrentValue(ValueProperty, Math.Round(Math.Clamp((e.GetPosition(this).X - end) / w, 0, 1) * 100));
    }
}
