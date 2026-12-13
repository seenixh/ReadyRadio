using System.Net;
using System.Net.Http;

namespace InternetRadio.Services;

/// <summary>
/// Opens a station's stream, following its redirects the way the player does. .NET follows redirects by itself, except
/// one from a secure address (https) to a plain one (http), which many stations send (a secure link that hands
/// listeners on to their stream server): there it stops and answers with the redirect itself (a 302). This follows
/// those too, a few hops at most, so recording, song titles and the station check reach the stream the player plays.
/// </summary>
internal static class StreamRequest
{
    private const int MaxHops = 5;

    /// <summary>
    /// Asks for the stream (reading only its headers), with or without ICY song titles ("1" or "0"), following its
    /// redirects. The caller disposes the response.
    /// </summary>
    public static async Task<HttpResponseMessage> GetAsync(HttpClient http, Uri uri, string icyMetaData, CancellationToken ct)
    {
        for (int hop = 0; ; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.TryAddWithoutValidation("Icy-MetaData", icyMetaData);
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (hop >= MaxHops || !IsRedirect(response.StatusCode) || response.Headers.Location is not { } location) return response;
            var next = location.IsAbsoluteUri ? location : new Uri(uri, location);
            if (next.Scheme != Uri.UriSchemeHttp && next.Scheme != Uri.UriSchemeHttps) return response;
            response.Dispose();
            uri = next;
        }
    }

    /// <inheritdoc cref="GetAsync(HttpClient, Uri, string, CancellationToken)"/>
    public static Task<HttpResponseMessage> GetAsync(HttpClient http, string url, string icyMetaData, CancellationToken ct) =>
        GetAsync(http, new Uri(url), icyMetaData, ct);

    private static bool IsRedirect(HttpStatusCode code) =>
        code is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;
}
