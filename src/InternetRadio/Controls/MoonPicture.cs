using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace InternetRadio.Controls;

/// <summary>
/// A picture of the moon at any phase, as it looks from the northern hemisphere: NASA's photographic map of the moon on a
/// globe, lit by the sun from the side it's on, with the shadows of its mountains and craters from NASA's height map.
/// (CGI Moon Kit, NASA's Scientific Visualization Studio: https://svs.gsfc.nasa.gov/4720)
/// </summary>
public static class MoonPicture
{
    // Drawn a few times larger than it's shown, and each of its pixels from four, so its edge and craters are smooth
    private const int Size = 144, Fine = 2;

    // How much the mountains and craters stand out
    private const double Relief = 0.012;

    // The night side: nearly dark, and faint enough to let some of the sky behind it through
    private const double NightRed = 14, NightGreen = 17, NightBlue = 24, NightAlpha = 0.82;

    private static BitmapSource? _last;
    private static (double Lit, bool Waxing) _lastPhase;

    /// <summary>The moon with this much of it lit (0 to 1), growing (lit on the right) or shrinking.</summary>
    public static BitmapSource Draw(double lit, bool waxing)
    {
        // It takes over an hour for the picture to change
        lit = Math.Round(Math.Clamp(lit, 0, 1), 3);
        if (_last != null && _lastPhase == (lit, waxing)) return _last;
        _lastPhase = (lit, waxing);
        return _last = Render(lit, waxing, new Map("color.jpg"), new Map("height.jpg"));
    }

    private static BitmapSource Render(double lit, bool waxing, Map color, Map height)
    {
        // The sun's direction: behind the moon when it's new, behind us when it's full
        double angle = Math.Acos(1 - 2 * lit);
        double sunX = Math.Sin(angle) * (waxing ? 1 : -1), sunZ = -Math.Cos(angle);
        const int all = Size * Fine;
        const double radius = all / 2.0 - Fine, step = Math.PI / 256;
        var sums = new double[Size * Size * 4];
        for (int py = 0; py < all; py++)
            for (int px = 0; px < all; px++)
            {
                double x = (px + 0.5 - all / 2.0) / radius, y = -(py + 0.5 - all / 2.0) / radius, r = Math.Sqrt(x * x + y * y);
                double cover = Math.Clamp((1 - r) * radius + 0.5, 0, 1);
                if (cover <= 0) continue;
                if (r > 1) { x /= r; y /= r; }
                double z = Math.Sqrt(Math.Max(0, 1 - x * x - y * y));
                double lat = Math.Asin(Math.Clamp(y, -1, 1)), lon = Math.Atan2(x, Math.Max(z, 1e-3));

                // The ground's slope tilts it to the sun or away from it; not at the very edge, where it's seen side on
                double relief = Relief * Math.Min(1, z * 3);
                double east = relief * (height.At(lon + step, lat, 0) - height.At(lon - step, lat, 0));
                double north = relief * (height.At(lon, lat + step, 0) - height.At(lon, lat - step, 0));
                double nx = x - east * Math.Cos(lon), ny = y - north * Math.Cos(lat), nz = z + east * Math.Sin(lon);
                double sun = Math.Max(0, (nx * sunX + nz * sunZ) / Math.Sqrt(nx * nx + ny * ny + nz * nz));

                // The moon's dust throws light back the way it came, so a full moon is nearly as bright at its edge
                double light = sun <= 0 ? 0 : Math.Min(1, 1.1 * sun / (sun + Math.Max(0.05, z)) + 0.55 * sun);
                double shade = Math.Pow(light, 0.75), night = 1 - light, alpha = cover * (NightAlpha + (1 - NightAlpha) * Math.Min(1, light * 3));
                int at = (py / Fine * Size + px / Fine) * 4;
                sums[at] += alpha * Math.Min(255, Ground(color.At(lon, lat, 0)) * shade + NightBlue * night);
                sums[at + 1] += alpha * Math.Min(255, Ground(color.At(lon, lat, 1)) * shade + NightGreen * night);
                sums[at + 2] += alpha * Math.Min(255, Ground(color.At(lon, lat, 2)) * shade + NightRed * night);
                sums[at + 3] += alpha * 255;
            }
        var pixels = new byte[sums.Length];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)Math.Clamp(Math.Round(sums[i] / (Fine * Fine)), 0, 255);
        var picture = BitmapSource.Create(Size, Size, 96, 96, PixelFormats.Pbgra32, null, pixels, Size * 4);
        picture.Freeze();
        return picture;
    }

    // The map is as dark as the moon's ground really is: brightened, with more between its seas and its high ground
    private static double Ground(double value) => 255 * 1.62 * Math.Pow(value / 255, 1.22);

    /// <summary>One of the maps: the whole moon, unrolled, with the middle of the side facing us in its middle.</summary>
    private sealed class Map
    {
        private readonly byte[] _pixels;
        private readonly int _width, _height;

        public Map(string name)
        {
            var file = new BitmapImage(new Uri($"pack://application:,,,/ReadyRadio;component/Assets/Moon/{name}"));
            var image = new FormatConvertedBitmap(file, PixelFormats.Bgr32, null, 0);
            (_width, _height) = (image.PixelWidth, image.PixelHeight);
            _pixels = new byte[_width * _height * 4];
            image.CopyPixels(_pixels, _width * 4, 0);
        }

        /// <summary>The map at a place (in radians, east and north positive), between its nearest four points.</summary>
        public double At(double lon, double lat, int channel)
        {
            double u = (lon / (2 * Math.PI) + 0.5) * _width - 0.5, v = Math.Clamp((0.5 - lat / Math.PI) * _height - 0.5, 0, _height - 1.001);
            int x = (int)Math.Floor(u), y = (int)v;
            double fx = u - x, fy = v - y;
            int left = (x + _width) % _width, right = (x + 1 + _width) % _width;
            double top = _pixels[(y * _width + left) * 4 + channel] * (1 - fx) + _pixels[(y * _width + right) * 4 + channel] * fx;
            double bottom = _pixels[((y + 1) * _width + left) * 4 + channel] * (1 - fx) + _pixels[((y + 1) * _width + right) * 4 + channel] * fx;
            return top * (1 - fy) + bottom * fy;
        }
    }
}
