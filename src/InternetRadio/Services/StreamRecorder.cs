using System.IO;
using System.Net.Http;
using System.Windows.Threading;
using InternetRadio.Infrastructure;
using InternetRadio.Models;

namespace InternetRadio.Services;

/// <summary>
/// Records a station by saving its raw audio stream to disk (MP3/AAC/Ogg files play anywhere).
/// Uses its own connection, so playback is unaffected. When the station drops, or goes quiet for a while, it connects
/// again and carries on in the same file. The PC stays awake while it records. Recording in a loop, once the recording
/// has run its time a new one takes its place and it's erased, over and over until the recording is stopped.
/// </summary>
public sealed class StreamRecorder : ObservableObject
{
    private readonly HttpClient _http;
    private readonly SettingsService _settings;
    private readonly DispatcherTimer _clock;
    private CancellationTokenSource? _cts;
    private DateTime _startedAt;
    private long _bytes;
    private bool _isRecording;
    private string? _currentFile;
    private Station? _station;
    private TimeSpan? _loop;
    // The loop's next recording, while it connects
    private CancellationTokenSource? _connecting;
    // A loop's recordings that a new one replaced, to erase once they're closed
    private readonly HashSet<string> _erase = new(StringComparer.OrdinalIgnoreCase);
    private bool _rotating;
    private DateTime _rotateAgainAt;
    private bool _isReconnecting;
    private IDisposable? _awake;

    // No sound for this long: the connection is dead, though nobody said so
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(20);

    // How long a station that dropped is tried again before the recording ends
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(15);

    public StreamRecorder(HttpClient http, SettingsService settings)
    {
        _http = http;
        _settings = settings;
        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick += (_, _) =>
        {
            OnPropertyChanged(nameof(Elapsed));
            OnPropertyChanged(nameof(ElapsedText));
            OnPropertyChanged(nameof(BytesWritten));
            OnPropertyChanged(nameof(StatusText));
            if (IsRecording && Loop is { } loop && !_rotating && DateTime.Now - _startedAt >= loop && DateTime.Now >= _rotateAgainAt)
                _ = RotateAsync();
        };
    }

    public bool IsRecording
    {
        get => _isRecording;
        private set { if (Set(ref _isRecording, value)) OnPropertyChanged(nameof(StatusText)); }
    }

    /// <summary>The station dropped, and the recording is waiting for it to come back.</summary>
    public bool IsReconnecting
    {
        get => _isReconnecting;
        private set { if (Set(ref _isReconnecting, value)) OnPropertyChanged(nameof(StatusText)); }
    }

    /// <summary>How many times the station dropped during this recording (or the last one).</summary>
    public int Gaps { get; private set; }

    public Station? Station { get => _station; private set => Set(ref _station, value); }
    public string? CurrentFile { get => _currentFile; private set => Set(ref _currentFile, value); }
    public TimeSpan Elapsed => IsRecording ? DateTime.Now - _startedAt : TimeSpan.Zero;
    public string ElapsedText => TimeSpanConverter.Format(Elapsed);
    public long BytesWritten => Interlocked.Read(ref _bytes);

    /// <summary>
    /// Recording in a loop: how long each recording runs before a new one takes its place and it's erased; null for a
    /// recording that runs until it's stopped.
    /// </summary>
    public TimeSpan? Loop
    {
        get => _loop;
        private set { if (Set(ref _loop, value)) OnPropertyChanged(nameof(StatusText)); }
    }

    public string StatusText => IsRecording
        ? $"Recording {Station?.Name} · {ElapsedText} · {FileSizeConverter.Format(BytesWritten)}" + (IsReconnecting ? " · no sound arriving, reconnecting…" : "") + (Loop is { } loop ? $" · starts over every {LoopText(loop)}" : "")
        : "Not recording";

    /// <summary>"30 minutes", "hour", "2 hours": for "starts over every …".</summary>
    public static string LoopText(TimeSpan loop)
    {
        int minutes = (int)Math.Round(loop.TotalMinutes);
        if (minutes >= 60 && minutes % 60 == 0) return minutes == 60 ? "hour" : $"{minutes / 60} hours";
        return minutes == 1 ? "minute" : $"{minutes} minutes";
    }

    public string Folder
    {
        get
        {
            var f = _settings.Current.RecordingsFolder;
            return string.IsNullOrWhiteSpace(f) ? AppPaths.DefaultRecordingsDir : f;
        }
    }

    /// <summary>Raised on the UI thread with the finished file path (or null) and an error message (or null).</summary>
    public event EventHandler<(string? File, string? Error)>? Finished;

    /// <summary>Raised on the UI thread when a loop's recording that a new one replaced has been erased.</summary>
    public event EventHandler<string>? Erased;

    /// <summary>Starts recording a station (stopping a recording already going), in a loop of the given length or not.</summary>
    public Task StartAsync(Station station, TimeSpan? loop = null) => BeginAsync(station, loop, replacing: null);

    /// <summary>Records in a loop of this length from now on, or (null) until stopped: for the recording going on.</summary>
    public void SetLoop(TimeSpan? loop)
    {
        if (!IsRecording) return;
        Loop = loop;
        _rotateAgainAt = default;
    }

    public void Stop()
    {
        _cts?.Cancel();
        _connecting?.Cancel();
    }

    /// <summary>Recording in a loop, its time is up: a new recording takes this one's place, and this one is erased.</summary>
    private async Task RotateAsync()
    {
        if (Station is not { } station || CurrentFile is not { } old) return;
        _rotating = true;
        try
        {
            await BeginAsync(station, Loop, replacing: old);
        }
        catch (OperationCanceledException) when (!IsRecording) { } // stopped while the next one connected
        catch (Exception ex)
        {
            // The station didn't answer: this recording goes on, and the loop tries again in a while
            Log.Error("Couldn't start the loop's next recording", ex);
            _rotateAgainAt = DateTime.Now.AddSeconds(30);
        }
        finally
        {
            _rotating = false;
        }
    }

    private async Task BeginAsync(Station station, TimeSpan? loop, string? replacing)
    {
        var cts = new CancellationTokenSource();
        if (replacing == null)
        {
            if (IsRecording) Stop();
            _cts = cts;
        }
        else _connecting = cts;

        HttpResponseMessage response;
        string ext;
        try
        {
            (response, ext) = await ConnectAsync(station, cts.Token);
        }
        catch
        {
            if (replacing != null)
            {
                if (ReferenceEquals(_connecting, cts)) _connecting = null;
            }
            else if (ReferenceEquals(_cts, cts)) Ended();
            throw;
        }
        // Stopped while it connected, or another recording started meanwhile
        bool current = replacing != null ? ReferenceEquals(_connecting, cts) && IsRecording : ReferenceEquals(_cts, cts);
        if (cts.IsCancellationRequested || !current)
        {
            response.Dispose();
            if (replacing != null && ReferenceEquals(_connecting, cts)) _connecting = null;
            else if (replacing == null && ReferenceEquals(_cts, cts)) Ended();
            return;
        }

        FileStream file;
        try { file = CreateFile(station.Name, ext); }
        catch
        {
            // (a loop's recording goes on: the next one couldn't take its place)
            response.Dispose();
            if (replacing != null) _connecting = null;
            else Ended();
            throw;
        }
        var path = file.Name;
        if (replacing != null)
        {
            // The loop's last recording ends, and goes once it's closed
            _connecting = null;
            var old = _cts;
            _cts = cts;
            _erase.Add(replacing);
            old?.Cancel();
        }

        Station = station;
        CurrentFile = path;
        _startedAt = DateTime.Now;
        Interlocked.Exchange(ref _bytes, 0);
        Loop = loop;
        Gaps = 0;
        IsReconnecting = false;
        IsRecording = true;
        _awake ??= KeepAwake.While("recording");
        _clock.Start();

        var ui = Dispatcher.CurrentDispatcher;
        _ = Task.Run(async () =>
        {
            string? error = null;
            try
            {
                await using (file)
                {
                    // Since when the station has been in trouble, and how many times it was tried again
                    DateTime? since = null;
                    int tries = 0;
                    while (true)
                    {
                        var connected = DateTime.UtcNow;
                        // Something with an end (a show to download, rather than a station) is done when it's all here
                        bool endless = response.Content.Headers.ContentLength == null;
                        string? why = await CopyAsync(response, file, cts.Token);
                        if (cts.IsCancellationRequested || (why == null && !endless)) break;
                        // Raw FLAC can't be carried on in the same file: its description is only at the start
                        if (ext == ".flac")
                        {
                            error = $"{station.Name} dropped. What was recorded until then is saved.";
                            break;
                        }
                        Log.Info($"Recording of {station.Name} interrupted ({why ?? "the station closed the connection"}); reconnecting");
                        response.Dispose();
                        _ = ui.InvokeAsync(() =>
                        {
                            if (!ReferenceEquals(_cts, cts)) return;
                            Gaps++;
                            IsReconnecting = true;
                        });
                        // One that keeps closing the connection right away is still in the same trouble
                        if (since == null || DateTime.UtcNow - connected > TimeSpan.FromMinutes(1))
                        {
                            since = DateTime.UtcNow;
                            tries = 0;
                        }
                        HttpResponseMessage? again = null;
                        while (again == null && DateTime.UtcNow - since < Patience)
                        {
                            await Task.Delay(TimeSpan.FromSeconds(Math.Min(10, 1 + 2 * tries++)), cts.Token);
                            (again, bool changed) = await ReconnectAsync(station, ext, first: tries == 1, cts.Token);
                            if (changed) break;
                        }
                        if (again == null)
                        {
                            error = $"{station.Name} dropped and couldn't be reached again. What was recorded until then is saved.";
                            break;
                        }
                        response = again;
                        Log.Info($"Recording of {station.Name} carries on");
                        _ = ui.InvokeAsync(() => { if (ReferenceEquals(_cts, cts)) IsReconnecting = false; });
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                error = "Recording stopped: " + ex.Message;
                Log.Error("Recording failed", ex);
            }
            finally
            {
                response.Dispose();
            }

            await ui.InvokeAsync(() =>
            {
                // A loop's recording that the next one replaced: erased, now that it's closed
                if (_erase.Remove(path))
                {
                    try
                    {
                        File.Delete(path);
                        Erased?.Invoke(this, path);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Couldn't erase the loop's last recording", ex);
                    }
                }
                if (!ReferenceEquals(_cts, cts)) return;
                Ended();
                Finished?.Invoke(this, (path, error));
            });
        });
    }

    /// <summary>
    /// Writes what the station sends to the file, until it ends (null) or drops (why), or nothing has come for a while.
    /// Trouble writing the file isn't the station's: that goes on to the caller.
    /// </summary>
    private async Task<string?> CopyAsync(HttpResponseMessage response, FileStream file, CancellationToken token)
    {
        var buffer = new byte[32 * 1024];
        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(token);
        Stream? source = null;
        try
        {
            while (true)
            {
                int n;
                try
                {
                    quiet.CancelAfter(Silence);
                    source ??= await response.Content.ReadAsStreamAsync(quiet.Token);
                    n = await source.ReadAsync(buffer, quiet.Token);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    return ex is OperationCanceledException ? $"nothing came for {Silence.TotalSeconds:0} seconds" : ex.Message;
                }
                if (n == 0) return null;
                await file.WriteAsync(buffer.AsMemory(0, n), token);
                Interlocked.Add(ref _bytes, n);
            }
        }
        finally
        {
            if (source != null) await source.DisposeAsync();
        }
    }

    /// <summary>
    /// Connects again to a station that dropped: no response when it isn't back yet, or when it came back as another
    /// kind of sound, which can't go on in the same file (changed).
    /// </summary>
    private async Task<(HttpResponseMessage? Response, bool Changed)> ReconnectAsync(Station station, string extension, bool first, CancellationToken token)
    {
        try
        {
            var (response, ext) = await ConnectAsync(station, token);
            if (ext == extension) return (response, false);
            response.Dispose();
            Log.Info($"{station.Name} came back as {ext} instead of {extension}: the recording ends");
            return (null, true);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            if (first) Log.Info($"{station.Name} isn't back yet: {ex.Message}");
            return (null, false);
        }
    }

    /// <summary>A new file named after the station and the time; never one that's there already.</summary>
    private FileStream CreateFile(string station, string extension)
    {
        Directory.CreateDirectory(Folder);
        string time = $"{DateTime.Now:yyyy-MM-dd HH-mm-ss}", name = Sanitize(station);
        for (int number = 1; ; number++)
        {
            var path = Path.Combine(Folder, $"{name} {time}{(number > 1 ? $" ({number})" : "")}{extension}");
            try { return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 64 * 1024, useAsync: true); }
            catch (IOException) when (File.Exists(path) && number < 100) { }
        }
    }

    // Nothing's recording now
    private void Ended()
    {
        _clock.Stop();
        _cts = null;
        _awake?.Dispose();
        _awake = null;
        IsReconnecting = false;
        IsRecording = false;
        Loop = null;
        OnPropertyChanged(nameof(Elapsed));
        OnPropertyChanged(nameof(ElapsedText));
    }

    private async Task<(HttpResponseMessage Response, string Extension)> ConnectAsync(Station station, CancellationToken token)
    {
        var url = await StreamResolver.ResolveAsync(_http, station.StreamUrl, token);
        if (url.Contains(".m3u8", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("This station uses HLS streaming, which can't be recorded.");

        HttpResponseMessage response;
        using (var connect = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            connect.CancelAfter(TimeSpan.FromSeconds(15));
            response = await StreamRequest.GetAsync(_http, url, "0", connect.Token);
        }
        if (!response.IsSuccessStatusCode)
        {
            response.Dispose();
            throw new HttpRequestException($"The station refused the connection ({(int)response.StatusCode}).");
        }

        var mediaType = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
        if (mediaType.Contains("mpegurl") || mediaType.StartsWith("text/html") || mediaType.Contains("dash"))
        {
            response.Dispose();
            throw new NotSupportedException("This station's stream format can't be recorded.");
        }
        return (response, ExtensionFor(mediaType, station.Codec));
    }

    private static string ExtensionFor(string mediaType, string? codec)
    {
        switch (mediaType)
        {
            case "audio/mpeg":
            case "audio/mp3":
                return ".mp3";
            case "audio/aac":
            case "audio/aacp":
            case "audio/x-aac":
                return ".aac";
            case "audio/ogg":
            case "application/ogg":
            case "audio/opus":
                return ".ogg";
            case "audio/flac":
                return ".flac";
        }
        return (codec ?? "").ToUpperInvariant() switch
        {
            "AAC" or "AAC+" or "AACP" => ".aac",
            "OGG" or "OPUS" or "VORBIS" => ".ogg",
            "FLAC" => ".flac",
            _ => ".mp3",
        };
    }

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        // Short enough to leave room for the date and time
        return clean.Length > 100 ? clean[..100].TrimEnd() : clean;
    }
}
