using System.Net.Http;
using System.Security.Authentication;

namespace InternetRadio.Services;

/// <summary>
/// A second opinion on a station whose security certificate the player refused. The player only knows the root
/// certificates already on this PC, but Windows fetches many of them when it's first asked to check a certificate that
/// needs one. Asking Windows does the full check, and puts a root it trusts on the PC, where the player finds it on its
/// next try. A certificate Windows doesn't trust stays refused.
/// </summary>
internal static class CertificateCheck
{
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(8);

    /// <summary>True when Windows trusts the station's certificate, false when it doesn't, null when it couldn't be asked.</summary>
    public static async Task<bool?> AskWindowsAsync(HttpClient http, string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return null;
        using var limit = new CancellationTokenSource(Longest);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            return true;
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.SecureConnectionError)
        {
            // The certificate itself was turned down, rather than the connection cut off on the way
            return ex.InnerException is AuthenticationException ? false : null;
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.InvalidResponse)
        {
            // Older stations answer "ICY 200 OK", which isn't HTTP: the certificate was checked before that
            return true;
        }
        catch
        {
            return null;
        }
    }
}
