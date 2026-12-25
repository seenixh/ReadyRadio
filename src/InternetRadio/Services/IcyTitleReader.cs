using System.IO;
using System.Net.Http;
using System.Text;

namespace InternetRadio.Services;

/// <summary>
/// Reads the current song title straight from a Shoutcast/Icecast stream's ICY metadata. LibVLC 3 doesn't pass
/// these titles on for many streams (HTTPS ones in particular), so the player asks the server itself now and then:
/// it connects, skips one block of audio (usually under two seconds' worth), reads the title and hangs up. When the
/// lyrics are turned on for a station that plays already, it stays connected instead, to know a song's title as soon as
/// the station sends it (a station tuned to with them on is played with its titles, see <see cref="TitleRelay"/>).
/// </summary>
internal static class IcyTitleReader
{
    /// <returns>
    /// <c>Supported</c> is false when the server doesn't send ICY titles at all; <c>Title</c> is the title, or null
    /// when the server sent an empty one.
    /// </returns>
    public static async Task<(bool Supported, string? Title)> ReadAsync(HttpClient http, string url, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await StreamRequest.GetAsync(http, url, "1", timeout.Token).ConfigureAwait(false);
        if (TitlesEvery(response) is not { } metaInt) return (false, null);
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        var buffer = new byte[16 * 255];
        int length = await NextBlockAsync(stream, buffer, metaInt, timeout.Token).ConfigureAwait(false);
        return (true, length > 0 ? ParseTitle(buffer.AsSpan(0, length)) : null);
    }

    /// <summary>
    /// Stays connected and says each title as the station sends it, for as long as <paramref name="goOn"/> says so or
    /// the station keeps sending. The audio is thrown away.
    /// </summary>
    /// <returns>False when the server doesn't send ICY titles at all.</returns>
    public static async Task<bool> WatchAsync(HttpClient http, string url, Action<string?> onTitle, Func<bool> goOn, CancellationToken ct)
    {
        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct);
        quiet.CancelAfter(Quiet);
        using var response = await StreamRequest.GetAsync(http, url, "1", quiet.Token).ConfigureAwait(false);
        if (TitlesEvery(response) is not { } metaInt) return false;
        await using var stream = await response.Content.ReadAsStreamAsync(quiet.Token).ConfigureAwait(false);
        var buffer = new byte[16 * 255];
        while (goOn())
        {
            int length = await NextBlockAsync(stream, buffer, metaInt, quiet.Token).ConfigureAwait(false);
            if (length < 0) return true;
            if (length > 0) onTitle(ParseTitle(buffer.AsSpan(0, length)));
            quiet.CancelAfter(Quiet);
        }
        return true;
    }

    // A station that sends nothing for this long is gone
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(20);

    // The bytes of audio between two titles; null when the server doesn't send titles
    internal static int? TitlesEvery(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode) return null;
        if (!response.Headers.TryGetValues("icy-metaint", out var values) &&
            !response.Content.Headers.TryGetValues("icy-metaint", out values)) return null;
        return int.TryParse(values.FirstOrDefault(), out int bytes) && bytes is > 0 and <= 1_000_000 ? bytes : null;
    }

    // Skips the audio up to the next title and reads it: its length in the buffer, 0 when the server says "no change",
    // -1 when the stream ended
    private static async Task<int> NextBlockAsync(Stream stream, byte[] buffer, int metaInt, CancellationToken ct)
    {
        for (int left = metaInt; left > 0;)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(left, buffer.Length)), ct).ConfigureAwait(false);
            if (n == 0) return -1;
            left -= n;
        }
        if (await stream.ReadAsync(buffer.AsMemory(0, 1), ct).ConfigureAwait(false) != 1) return -1;
        int length = buffer[0] * 16, read = 0;
        while (read < length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read, length - read), ct).ConfigureAwait(false);
            if (n == 0) return -1;
            read += n;
        }
        return read;
    }

    /// <summary>Pulls StreamTitle out of a block like <c>StreamTitle='Artist - Song';StreamUrl='';</c>.</summary>
    public static string? ParseTitle(ReadOnlySpan<byte> block)
    {
        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(block);
        }
        catch (DecoderFallbackException)
        {
            text = Encoding.Latin1.GetString(block); // older servers send Latin-1
        }
        text = text.TrimEnd('\0');
        const string key = "StreamTitle='";
        int start = text.IndexOf(key, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return null;
        start += key.Length;
        int end = text.IndexOf("';", start, StringComparison.Ordinal);
        if (end < 0) end = text.LastIndexOf('\'');
        if (end < start) end = text.Length;
        var title = text[start..end].Trim();
        return title.Length == 0 ? null : title;
    }
}
