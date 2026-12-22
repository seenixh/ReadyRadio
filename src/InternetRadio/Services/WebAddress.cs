namespace InternetRadio.Services;

public static class WebAddress
{
    /// <summary>The web address in a text (http or https), or null when it's anything else.</summary>
    public static string? In(string? text) =>
        Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0 ? uri.AbsoluteUri : null;
}
