using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;

namespace InternetRadio.Services;

/// <summary>
/// Hands a station's stream on to the player with its song titles in it, so they come at their exact place in what's
/// heard. By itself the player asks for titles only on plain (http) addresses, and loses those that aren't in UTF-8, so
/// the app reads them on a connection of its own (see <see cref="IcyTitleReader"/>), which some stations keep seconds
/// apart from the player's. This opens the station once, titles and all, and passes it on as it comes, with the titles
/// in UTF-8, over an address only this PC can reach.
/// </summary>
internal sealed class TitleRelay : IDisposable
{
    private static readonly TimeSpan Connect = TimeSpan.FromSeconds(6);
    // A station that sends nothing for this long is gone
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(20);

    private readonly HttpClient _http;
    private readonly string _url;
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    // (nobody else on this PC gets the stream by trying ports)
    private readonly string _path = "/" + Guid.NewGuid().ToString("N");
    private readonly CancellationTokenSource _stop = new();
    private HttpResponseMessage? _first;

    /// <summary>
    /// Opens the station. Null when it sends no titles, or isn't MP3 or AAC: then it's played straight from its address.
    /// </summary>
    public static async Task<TitleRelay?> OpenAsync(HttpClient http, string url)
    {
        using var timeout = new CancellationTokenSource(Connect);
        var response = await StreamRequest.GetAsync(http, url, "1", timeout.Token).ConfigureAwait(false);
        if (IcyTitleReader.TitlesEvery(response) != null &&
            response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() is "audio/mpeg" or "audio/mp3" or "audio/aac" or "audio/aacp")
            return new TitleRelay(http, url, response);
        response.Dispose();
        return null;
    }

    private TitleRelay(HttpClient http, string url, HttpResponseMessage first)
    {
        _http = http;
        _url = url;
        _first = first;
        _listener.Start();
        // (icyx: the player's own scheme for a station that sends titles)
        Address = $"icyx://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}{_path}";
        _ = AcceptAsync();
    }

    /// <summary>Where the player gets the stream.</summary>
    public string Address { get; }

    // The player connects once, and again when the stream drops
    private async Task AcceptAsync()
    {
        try
        {
            while (true) _ = ServeAsync(await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false));
        }
        catch (Exception) { } // stopped
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        HttpResponseMessage? station = null;
        try
        {
            var player = client.GetStream();
            using var quiet = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            quiet.CancelAfter(Connect);
            if (!await AsksForThisAsync(player, quiet.Token).ConfigureAwait(false)) return;

            station = Interlocked.Exchange(ref _first, null) ?? await StreamRequest.GetAsync(_http, _url, "1", quiet.Token).ConfigureAwait(false);
            if (IcyTitleReader.TitlesEvery(station) is not { } every) return;
            await player.WriteAsync(Encoding.ASCII.GetBytes(
                $"ICY 200 OK\r\nContent-Type: {station.Content.Headers.ContentType?.MediaType}\r\nicy-metaint: {every}\r\n\r\n"), quiet.Token).ConfigureAwait(false);

            await using var stream = await station.Content.ReadAsStreamAsync(quiet.Token).ConfigureAwait(false);
            var buffer = new byte[16 * 1024];
            for (int left = every; ;)
            {
                quiet.CancelAfter(Quiet);
                int n;
                if (left > 0)
                {
                    n = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(left, buffer.Length)), quiet.Token).ConfigureAwait(false);
                    if (n == 0) return;
                    left -= n;
                }
                else
                {
                    await stream.ReadExactlyAsync(buffer.AsMemory(0, 1), quiet.Token).ConfigureAwait(false);
                    n = 1 + buffer[0] * 16;
                    await stream.ReadExactlyAsync(buffer.AsMemory(1, n - 1), quiet.Token).ConfigureAwait(false);
                    if (n > 1) n = Rewrite(buffer, n);
                    left = every;
                }
                // (the player takes no more while its own buffer is full: that isn't the station being quiet)
                quiet.CancelAfter(Timeout.InfiniteTimeSpan);
                await player.WriteAsync(buffer.AsMemory(0, n), quiet.Token).ConfigureAwait(false);
            }
        }
        catch (Exception) { } // either side hung up: the player sees the stream end, and does what it does then
        finally { station?.Dispose(); }
    }

    // A title as the station sends it (a length in 16 bytes, then the text), written again in UTF-8; its new length
    private static int Rewrite(byte[] block, int length)
    {
        var text = Encoding.UTF8.GetBytes($"StreamTitle='{IcyTitleReader.ParseTitle(block.AsSpan(1, length - 1))}';");
        int units = (text.Length + 15) / 16;
        if (units > 255) return length;
        Array.Clear(block, 0, 1 + units * 16);
        block[0] = (byte)units;
        text.CopyTo(block, 1);
        return 1 + units * 16;
    }

    private async Task<bool> AsksForThisAsync(NetworkStream player, CancellationToken ct)
    {
        var request = new StringBuilder();
        var buffer = new byte[2048];
        while (!request.ToString().Contains("\r\n\r\n"))
        {
            int n = await player.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (n == 0 || request.Length > 16 * 1024) return false;
            request.Append(Encoding.Latin1.GetString(buffer, 0, n));
        }
        return request.ToString().StartsWith($"GET {_path} ", StringComparison.Ordinal);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        Interlocked.Exchange(ref _first, null)?.Dispose();
    }
}
