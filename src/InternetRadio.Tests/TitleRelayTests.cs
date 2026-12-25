using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using InternetRadio.Services;
using Xunit;

namespace InternetRadio.Tests;

/// <summary>A station's stream handed on to the player with its titles, over a small station of its own.</summary>
public class TitleRelayTests
{
    // Audio of a hundred bytes, then a title, over and over; it hangs up after a while
    private sealed class Station : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly string _headers;
        public int Connections;
        public static readonly byte[] Sends = Enumerable.Range(0, 20).SelectMany(i =>
        {
            var title = Encoding.UTF8.GetBytes($"StreamTitle='Artist - Song {i}';".PadRight(32, '\0'));
            return Enumerable.Repeat((byte)(i + 1), 100).Append((byte)2).Concat(title);
        }).ToArray();

        public Station(string headers, byte[]? sends = null)
        {
            _headers = headers;
            _listener.Start();
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    Interlocked.Increment(ref Connections);
                    var stream = client.GetStream();
                    await stream.ReadAsync(new byte[4096]);
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.0 200 OK\r\n{_headers}\r\n\r\n"));
                    await stream.WriteAsync(sends ?? Sends);
                }
            });
        }

        public string Url => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/live";
        public void Dispose() => _listener.Stop();
    }

    private static async Task<byte[]> GetAsync(string address, string? path = null)
    {
        var uri = new Uri(address);
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, uri.Port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET {path ?? uri.AbsolutePath} HTTP/1.0\r\nIcy-MetaData: 1\r\n\r\n"));
        var all = new MemoryStream();
        await stream.CopyToAsync(all).WaitAsync(TimeSpan.FromSeconds(10));
        return all.ToArray();
    }

    [Fact]
    public async Task The_player_gets_the_stream_as_it_came_titles_and_all()
    {
        using var station = new Station("Content-Type: audio/mpeg\r\nicy-metaint: 100");
        using var http = new HttpClient();
        using var relay = await TitleRelay.OpenAsync(http, station.Url);
        var got = await GetAsync(relay!.Address);
        var headers = Encoding.ASCII.GetBytes("ICY 200 OK\r\nContent-Type: audio/mpeg\r\nicy-metaint: 100\r\n\r\n");
        Assert.Equal(headers.Concat(Station.Sends), got);
        Assert.Equal(1, station.Connections);
    }

    [Fact]
    public async Task Titles_from_older_servers_come_in_utf8()
    {
        static byte[] Title(Encoding e)
        {
            var text = e.GetBytes("StreamTitle='Beyoncé - Déjà Vu';");
            int units = (text.Length + 15) / 16;
            return text.Concat(new byte[units * 16 - text.Length]).Prepend((byte)units).ToArray();
        }
        var audio = Enumerable.Repeat((byte)7, 100).ToArray();
        using var station = new Station("Content-Type: audio/mpeg\r\nicy-metaint: 100", [.. audio, .. Title(Encoding.Latin1), .. audio, 0, .. audio]);
        using var http = new HttpClient();
        using var relay = await TitleRelay.OpenAsync(http, station.Url);
        var got = await GetAsync(relay!.Address);
        byte[] right = [.. audio, .. Title(Encoding.UTF8), .. audio, 0, .. audio];
        Assert.Equal(right, got[^right.Length..]);
    }

    [Fact]
    public async Task A_player_that_connects_again_gets_the_station_again()
    {
        using var station = new Station("Content-Type: audio/aacp\r\nicy-metaint: 100");
        using var http = new HttpClient();
        using var relay = await TitleRelay.OpenAsync(http, station.Url);
        var first = await GetAsync(relay!.Address);
        Assert.Equal(first, await GetAsync(relay.Address));
        Assert.Equal(2, station.Connections);
    }

    [Theory]
    [InlineData("Content-Type: audio/mpeg")]                        // no titles
    [InlineData("Content-Type: application/ogg\r\nicy-metaint: 100")] // titles, but they're not for this
    [InlineData("Content-Type: application/vnd.apple.mpegurl")]
    public async Task Other_streams_are_left_to_the_player(string headers)
    {
        using var station = new Station(headers);
        using var http = new HttpClient();
        Assert.Null(await TitleRelay.OpenAsync(http, station.Url));
    }

    [Fact]
    public async Task Only_who_knows_the_address_gets_it_and_only_while_it_plays()
    {
        using var station = new Station("Content-Type: audio/mpeg\r\nicy-metaint: 100");
        using var http = new HttpClient();
        var relay = await TitleRelay.OpenAsync(http, station.Url);
        Assert.Empty(await GetAsync(relay!.Address, "/"));
        relay.Dispose();
        await Assert.ThrowsAnyAsync<SocketException>(() => GetAsync(relay.Address));
    }
}
