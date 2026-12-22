using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace InternetRadio.Controls;

/// <summary>
/// The picture on the radio's favorite buttons: a table radio for the station, a microphone for the song. Greyed until
/// it's on the list, then the same as the other symbols beside it; its lines keep the same weight. Drawn in the text
/// color it's in, like the icon font's symbols.
/// </summary>
public sealed class FavoriteIcon : FrameworkElement
{
    // On a 24 x 24 grid
    private static readonly Geometry
        Radio = Parse("M4.7,8.5 H19.3 A2.2,2.2 0 0 1 21.5,10.7 V18.3 A2.2,2.2 0 0 1 19.3,20.5 H4.7 A2.2,2.2 0 0 1 2.5,18.3 V10.7 A2.2,2.2 0 0 1 4.7,8.5 Z "
                      + "M6,8.5 L17.5,3 M10.9,14.5 A2.7,2.7 0 1 1 5.5,14.5 A2.7,2.7 0 1 1 10.9,14.5 Z M14,12.7 H18.3 M14,16.3 H18.3"),
        Mic = Parse("M20.6,8.8 A5.4,5.4 0 1 1 9.8,8.8 A5.4,5.4 0 1 1 20.6,8.8 Z M9.4,10.36 L13.64,14.6 L4.24,22.16 L1.84,19.76 Z");

    // The lines, as heavy as the icon font's: about a pixel at the size of a key's symbol
    private const double Weight = 1.45;

    // How strong it is until it's added; a key that's off is dimmed by its own style too, so it's a little stronger there
    private const double Greyed = 0.45, GreyedOff = 0.6;

    public FavoriteIcon() => IsEnabledChanged += (_, _) => InvalidateVisual();

    public static readonly DependencyProperty IsSongProperty = DependencyProperty.Register(nameof(IsSong), typeof(bool), typeof(FavoriteIcon),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsAddedProperty = DependencyProperty.Register(nameof(IsAdded), typeof(bool), typeof(FavoriteIcon),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(FavoriteIcon),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The song's microphone, rather than the station's radio.</summary>
    public bool IsSong { get => (bool)GetValue(IsSongProperty); set => SetValue(IsSongProperty, value); }

    /// <summary>It's on the list: the picture is at full strength.</summary>
    public bool IsAdded { get => (bool)GetValue(IsAddedProperty); set => SetValue(IsAddedProperty, value); }

    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        var pen = new Pen(Foreground, Weight) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.PushTransform(new MatrixTransform(size / 24, 0, 0, size / 24, (ActualWidth - size) / 2, (ActualHeight - size) / 2));
        dc.PushOpacity(IsAdded ? 1 : IsEnabled ? Greyed : GreyedOff);
        dc.DrawGeometry(null, pen, IsSong ? Mic : Radio);
        dc.Pop();
        dc.Pop();
    }

    private static Geometry Parse(string path)
    {
        var geometry = Geometry.Parse(path);
        geometry.Freeze();
        return geometry;
    }
}
