using System.Globalization;

namespace InternetRadio.Services;

public static class WebAddress
{
    /// <summary>The web address in a text (http or https), or null when it's anything else.</summary>
    public static string? In(string? text) =>
        Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0 ? uri.AbsoluteUri : null;

    /// <summary>The US National Weather Service's web page for a place, or its front page when there are no coordinates.</summary>
    public static string Weather(double? latitude, double? longitude) => latitude is { } lat && longitude is { } lon
        ? string.Create(CultureInfo.InvariantCulture, $"https://forecast.weather.gov/MapClick.php?lat={lat:0.0###}&lon={lon:0.0###}")
        : "https://www.weather.gov/";
}
