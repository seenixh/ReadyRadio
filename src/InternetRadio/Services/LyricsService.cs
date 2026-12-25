using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using InternetRadio.Infrastructure;

namespace InternetRadio.Services;

/// <summary>A line of a song's words, and when it's sung (seconds into the song) for synced lyrics.</summary>
public sealed record LyricLine(string Text, double? Time);

/// <summary>Where the lyrics of the song that's playing stand.</summary>
public enum LyricsState
{
    /// <summary>Lyrics are turned off, or nothing is playing.</summary>
    Off,
    /// <summary>The artist and the song aren't known (the station doesn't say, or it's an ad, the news, a jingle).</summary>
    NoSong,
    /// <summary>Online lookups are turned off in Settings.</summary>
    LookupOff,
    Looking,
    Found,
    Instrumental,
    NotFound,
    /// <summary>The lyrics service couldn't be reached; it tries again in a minute, or with the next song.</summary>
    Failed,
}

/// <summary>
/// Finds the words of the song that's playing, for showing over the album art, over the visualizer or in a panel of
/// their own on the radio. The song is the one the album cover is found by (<see cref="AlbumArtService.Artist"/> and
/// <see cref="AlbumArtService.Title"/>), and the words come from LRCLIB (lrclib.net), a free and open lyrics service
/// that needs no account. It looks only while the lyrics are shown somewhere, and only when online lookups are allowed
/// (the album art setting): it sends the artist and the title, as the cover lookup does. Lyrics are kept in the cache
/// folder, so each song is looked up once; "none found" is kept for a week. For a music file with synced lyrics,
/// <see cref="CurrentLine"/> follows the line being sung. A radio station doesn't say how far into the song it is, so
/// its lyrics show and scroll from when it's heard to begin (<see cref="SongStarted"/>; its title comes before that,
/// see <see cref="PlayerService.TitleHeardAt"/>), paced by the song's length or a speed.
/// </summary>
public sealed class LyricsService : ObservableObject
{
    private const string SearchUrl = "https://lrclib.net/api/search";
    private static readonly TimeSpan KeepMisses = TimeSpan.FromDays(7);
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(350);
    // How songs are searched for, kept with "none found", so a song is looked for again once this finds more: 1 since 1.9.40
    // (numbers in digits or in words, apostrophes left out, titles cut short)
    private const int SearchVersion = 1;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    // "[01:23.45]" (one or more) at the start of a synced line
    private static readonly Regex TimeTag = new(@"\[(\d{1,3}):(\d{1,2}(?:[.:]\d{1,3})?)\]", RegexOptions.CultureInvariant);
    // "<01:23.45>" word times inside a line, which aren't shown
    private static readonly Regex WordTimes = new(@"<\d{1,3}:\d{1,2}(?:[.:]\d{1,3})?>", RegexOptions.CultureInvariant);
    private static readonly string UserAgent =
        $"ReadyRadio/{typeof(LyricsService).Assembly.GetName().Version?.ToString(3) ?? "1"} (https://github.com/seenixh/ReadyRadio)";

    private readonly PlayerService _player;
    private readonly AlbumArtService _art;
    private readonly SettingsService _settings;
    private readonly HttpClient _http;
    private readonly DispatcherTimer _debounce;
    private readonly DispatcherTimer _retry;
    private readonly Dictionary<string, Entry> _memory = new();
    private readonly Queue<string> _memoryOrder = new();
    private CancellationTokenSource? _cts;
    private string? _aheadKey;                // the song being looked up before it is heard
    private Task? _ahead;
    private string? _key;
    private LyricsState _state;
    private IReadOnlyList<LyricLine> _lines = [];
    private string? _song;
    private bool _follows;
    private int _currentLine = -1;
    private double? _duration;
    private DateTime _songChangedAt = DateTime.UtcNow, _songStarted = DateTime.UtcNow;

    public LyricsService(PlayerService player, AlbumArtService art, SettingsService settings, HttpClient http)
    {
        _player = player;
        _art = art;
        _settings = settings;
        _http = http;
        // The artist and the title change one after the other: look once both have
        _debounce = new DispatcherTimer { Interval = Settle };
        _debounce.Tick += (_, _) => OnSettled();
        _retry = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _retry.Tick += (_, _) =>
        {
            _retry.Stop();
            if (_state == LyricsState.Failed) Refresh();
        };
        _art.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AlbumArtService.Artist) or nameof(AlbumArtService.Title))
            {
                _songChangedAt = _player.IsLocal ? DateTime.UtcNow : _player.TitleHeardAt;
                Soon();
            }
            // The words or their background can take the cover's color
            else if (e.PropertyName == nameof(AlbumArtService.Accent) && (IsAlbum(_settings.Current.LyricsColor) || IsAlbum(_settings.Current.LyricsBackground)))
                Restyle();
        };
        _player.PropertyChanged += OnPlayerChanged;
        _player.TitlesMatterNow = () => IsOn;
    }

    /// <summary>Raised once the lyrics shown have changed: <see cref="State"/>, <see cref="Lines"/>, <see cref="Song"/>.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Raised when how the lyrics look or scroll has changed (their color, size, font, background, auto-scroll or its
    /// speed), or the cover's color they take: every place that shows them redraws them.
    /// </summary>
    public event EventHandler? StyleChanged;

    private static string CacheDir => Path.Combine(AppPaths.CacheDir, "lyrics");

    /// <summary>The value of a color setting that takes the album cover's color.</summary>
    public const string AlbumColor = "Album";

    public static bool IsAlbum(string? spec) => spec == AlbumColor;

    /// <summary>
    /// Show lyrics (a setting, kept): off hides them everywhere and stops looking them up; where they show is kept for
    /// when it's back on. The places below read as off while it's off, and choosing one turns it back on.
    /// </summary>
    public bool Shown
    {
        get => _settings.Current.LyricsShown;
        set
        {
            if (Shown == value) return;
            _settings.Current.LyricsShown = value;
            _settings.Save();
            RaisePlaces();
            Update();
        }
    }

    /// <summary>
    /// Turns Show lyrics on or off, from the Lyrics menu or Settings. On, they show again where they showed; with no
    /// place chosen yet, where Y puts them (over what the modern radio's screen shows, or the vintage radio's panel).
    /// </summary>
    public void Show(bool on)
    {
        if (!on)
        {
            Shown = false;
            return;
        }
        var s = _settings.Current;
        bool anywhere = s.LyricsOnArt || s.LyricsOnVisualizer || s.LyricsOnMap || s.LyricsUnit || s.LyricsSide is Left or Right;
        Shown = true;
        if (anywhere) return;
        if (s.WidgetStyle != "Modern") InPanel = true;
        else if (s.WidgetScreen == "Art") OnArt = true;
        else OnVisualizer = true;
    }

    // Show lyrics changed: every place reads differently, and the panel comes or goes
    private void RaisePlaces()
    {
        OnPropertyChanged(nameof(Shown));
        OnPropertyChanged(nameof(OnArt));
        OnPropertyChanged(nameof(Side));
        OnPropertyChanged(nameof(OnVisualizer));
        OnPropertyChanged(nameof(OnMap));
        OnPropertyChanged(nameof(InPanel));
        OnPropertyChanged(nameof(IsOn));
        if (_settings.Current.LyricsUnit) App.Instance.RefreshWidgetLayout();
    }

    /// <summary>The lyrics show over the album art on the modern radio's picture (a setting, kept).</summary>
    public bool OnArt
    {
        get => Shown && _settings.Current.LyricsOnArt;
        set
        {
            // Over the album art and a side of the screen are the same place shown two ways: one or the other
            if (value) Side = null;
            SetPlace(value, s => s.LyricsOnArt, (s, v) => s.LyricsOnArt = v);
        }
    }

    public const string Left = "Left", Right = "Right";

    /// <summary>
    /// The side of the modern radio's screen the lyrics take (a setting, kept): <see cref="Left"/> in place of the
    /// album art, <see cref="Right"/> in place of the controls, or null.
    /// </summary>
    public string? Side
    {
        get => Shown && _settings.Current.LyricsSide is Left or Right ? _settings.Current.LyricsSide : null;
        set
        {
            if (value is not (Left or Right)) value = null;
            if (Side == value) return;
            if (value != null) OnArt = false;
            // A side chosen while the lyrics are hidden shows them again
            bool showing = value != null && !Shown;
            _settings.Current.LyricsSide = value;
            if (showing) _settings.Current.LyricsShown = true;
            _settings.Save();
            if (showing) RaisePlaces();
            else
            {
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsOn));
            }
            Update();
        }
    }

    /// <summary>The lyrics show over the visualizer, wherever it plays (a setting, kept).</summary>
    public bool OnVisualizer
    {
        get => Shown && _settings.Current.LyricsOnVisualizer;
        set => SetPlace(value, s => s.LyricsOnVisualizer, (s, v) => s.LyricsOnVisualizer = v);
    }

    /// <summary>The lyrics show over the visualizer on the radio's world map, while it plays there (a setting, kept).</summary>
    public bool OnMap
    {
        get => Shown && _settings.Current.LyricsOnMap;
        set => SetPlace(value, s => s.LyricsOnMap, (s, v) => s.LyricsOnMap = v);
    }

    /// <summary>The lyrics panel is on the radio (a setting, kept): a piece of the stack, so the radio lays itself out again.</summary>
    public bool InPanel
    {
        get => Shown && _settings.Current.LyricsUnit;
        set
        {
            if (SetPlace(value, s => s.LyricsUnit, (s, v) => s.LyricsUnit = v)) App.Instance.RefreshWidgetLayout();
        }
    }

    /// <summary>The lyrics show somewhere, so they're looked up.</summary>
    public bool IsOn => OnArt || OnVisualizer || OnMap || InPanel || Side != null;

    private bool SetPlace(bool value, Func<Models.AppSettings, bool> get, Action<Models.AppSettings, bool> set, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        // A place chosen while the lyrics are hidden shows them again (with the other places chosen before)
        bool showing = value && !Shown;
        if (get(_settings.Current) == value && !showing) return false;
        set(_settings.Current, value);
        if (showing) _settings.Current.LyricsShown = true;
        _settings.Save();
        if (showing) RaisePlaces();
        else
        {
            OnPropertyChanged(name);
            OnPropertyChanged(nameof(IsOn));
        }
        Update();
        return true;
    }

    /// <summary>Changes how the lyrics look or scroll, keeps it, and has every place that shows them redraw them.</summary>
    public void ChangeStyle(Action<Models.AppSettings> change)
    {
        change(_settings.Current);
        _settings.Save();
        Restyle();
    }

    /// <summary>Shows the lyrics looking another way for now (a color being picked), without keeping it.</summary>
    public void PreviewStyle(Action<Models.AppSettings> change)
    {
        change(_settings.Current);
        Restyle();
    }

    private void Restyle() => StyleChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>When the song began, as near as is known: for a station, when the song in its title is first heard.</summary>
    public DateTime SongStarted => _songStarted;

    /// <summary>How far into the song it is, in seconds: a music file's own position, or the time since a station's song began.</summary>
    public double SongSeconds => _player.IsLocal ? _player.Position : (DateTime.UtcNow - _songStarted).TotalSeconds;

    /// <summary>How long the song is, in seconds, when it's known (from the lyrics service, or the music file).</summary>
    public double? Duration => _duration;

    public LyricsState State => _state;

    public IReadOnlyList<LyricLine> Lines => _lines;

    /// <summary>"Artist – Title" of the song the lyrics are for.</summary>
    public string? Song => _song;

    /// <summary>The lines have times and the song is a music file, so the line being sung can be followed.</summary>
    public bool Follows => _follows;

    /// <summary>The line being sung, while <see cref="Follows"/>; -1 before the first.</summary>
    public int CurrentLine
    {
        get => _currentLine;
        private set => Set(ref _currentLine, value);
    }

    /// <summary>What to say instead of lyrics, or null when there are lyrics (or nothing to say).</summary>
    public string? Message => _state switch
    {
        LyricsState.NoSong => "Lyrics show once the artist and the song are known.",
        LyricsState.LookupOff => "Lyrics are looked up online, like album covers. Turn on “Look up album art for the song that's playing” in Settings to find them.",
        LyricsState.Looking => "Looking for the lyrics…",
        LyricsState.Instrumental => "This song is an instrumental.",
        LyricsState.NotFound => "No lyrics found for this song.",
        LyricsState.Failed => "Couldn't reach the lyrics service. It will try again in a minute.",
        _ => null,
    };

    /// <summary>Looks again (the online lookup setting changed).</summary>
    public void Refresh()
    {
        _key = null;
        Update();
    }

    private void Soon()
    {
        _debounce.Stop();
        _debounce.Interval = Settle;
        _debounce.Start();
    }

    // The words change once the song does: until the new one is heard, the last one's stay (and the new one's are
    // looked up, to be there from its first line)
    private void OnSettled()
    {
        _debounce.Stop();
        var wait = _player.IsActive ? _songChangedAt - DateTime.UtcNow : TimeSpan.Zero;
        if (wait <= TimeSpan.FromMilliseconds(50))
        {
            Update();
            return;
        }
        LookAhead();
        _debounce.Interval = wait;
        _debounce.Start();
    }

    private void LookAhead()
    {
        string? artist = _art.Artist?.Trim(), title = _art.Title?.Trim();
        if (!IsOn || !_settings.Current.AlbumArtLookup || string.IsNullOrEmpty(artist) || string.IsNullOrEmpty(title)) return;
        string key = AlbumArtService.Normalize(artist) + "|" + AlbumArtService.Normalize(title);
        if (_aheadKey == key || _memory.ContainsKey(key)) return;
        _aheadKey = key;
        _ahead = LookAheadAsync(key, artist, title, _art.Album);
    }

    // (when it fails, the song is looked up again once it's heard)
    private async Task LookAheadAsync(string key, string artist, string title, string? album)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            Remember(key, await FindEntryAsync(key, artist, title, album, 0, timeout.Token));
        }
        catch (Exception ex) { Log.Info($"Lyrics lookup failed: {ex.Message}"); }
        finally { if (_aheadKey == key) _aheadKey = null; }
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerService.CurrentStation):
                _songChangedAt = DateTime.UtcNow;
                Soon();
                break;
            case nameof(PlayerService.State):
                Soon();
                break;
            case nameof(PlayerService.Position) when _follows:
                UpdateCurrentLine();
                break;
        }
    }

    private void Update()
    {
        _debounce.Stop();
        string? artist = _art.Artist?.Trim(), title = _art.Title?.Trim();
        if (!IsOn || !_player.IsActive || _player.CurrentStation == null)
        {
            Show(LyricsState.Off, null);
            return;
        }
        if (string.IsNullOrEmpty(artist) || string.IsNullOrEmpty(title))
        {
            Show(LyricsState.NoSong, null);
            return;
        }
        string song = $"{artist} – {title}";
        if (!_settings.Current.AlbumArtLookup)
        {
            Show(LyricsState.LookupOff, song);
            return;
        }

        // Songs are kept by artist and title. The same song as a music file is shown again, since its synced lines
        // can be followed there.
        string key = AlbumArtService.Normalize(artist) + "|" + AlbumArtService.Normalize(title);
        string shown = key + (_player.IsLocal ? "|file" : "");
        if (shown == _key) return;
        Cancel();
        _key = shown;
        if (_memory.TryGetValue(key, out var known))
        {
            Apply(known, song);
            return;
        }
        Show(LyricsState.Looking, song, keepKey: true);
        var cts = new CancellationTokenSource();
        _cts = cts;
        _ = FindAsync(key, shown, artist, title, _art.Album, _player.IsLocal ? _player.Duration : 0, song, cts.Token);
    }

    private void Cancel()
    {
        _cts?.Cancel();
        _cts = null;
        _retry.Stop();
    }

    private async Task FindAsync(string key, string shown, string artist, string title, string? album, double duration, string song,
        CancellationToken ct)
    {
        Entry? entry = null;
        try
        {
            // It may be on its way already
            if (_aheadKey == key && _ahead is { } ahead) await ahead.WaitAsync(ct);
            entry = _memory.TryGetValue(key, out var known) ? known : await FindEntryAsync(key, artist, title, album, duration, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception ex) { Log.Info($"Lyrics lookup failed: {ex.Message}"); }
        if (ct.IsCancellationRequested || _key != shown) return;
        if (entry == null)
        {
            Show(LyricsState.Failed, song, keepKey: true);
            _retry.Start();
            return;
        }
        Remember(key, entry);
        Apply(entry, song);
    }

    private async Task<Entry> FindEntryAsync(string key, string artist, string title, string? album, double duration, CancellationToken ct)
    {
        if (await ReadCacheAsync(key, ct) is { } kept) return kept;
        var entry = await SearchAsync(artist, title, album, duration, ct);
        await WriteCacheAsync(key, entry);
        return entry;
    }

    /// <summary>Shows what was found: the words (synced ones for a music file), or why there are none.</summary>
    private void Apply(Entry entry, string song)
    {
        ShowEntry(entry, song);
        // For a report that lyrics are missing, or don't keep up with the song
        if (_player.IsLocal) return;
        string what = _state != LyricsState.Found ? _state == LyricsState.Instrumental ? "an instrumental" : "none found"
            : $"{_lines.Count} lines, {(_lines[0].Time != null ? "synced" : "not synced")}, {(_duration is { } d ? $"{d:0} s long" : "length not known")}";
        Log.Info($"Lyrics of {song}: {what}; " + (_player.TitleLead > 0 ? $"its title came about {_player.TitleLead:0.0} s before the song" : "it was on already when its title came"));
    }

    private void ShowEntry(Entry entry, string song)
    {
        if (!entry.Found)
        {
            Show(LyricsState.NotFound, song, keepKey: true);
            return;
        }
        // Synced lines, when there are some: a music file's are followed, and a station's pace its scrolling
        var synced = SyncedLines(entry.Synced);
        bool follows = _player.IsLocal && synced.Count > 0;
        var lines = synced.Count > 0 ? synced : PlainLines(entry.Plain ?? "");
        if (lines.All(l => l.Text.Length == 0))
        {
            Show(entry.Instrumental ? LyricsState.Instrumental : LyricsState.NotFound, song, keepKey: true);
            return;
        }
        _duration = _player.IsLocal && _player.Duration > 0 ? _player.Duration : entry.Duration is > 0 ? entry.Duration : null;
        Show(LyricsState.Found, song, lines, follows, keepKey: true);
    }

    private void Show(LyricsState state, string? song, IReadOnlyList<LyricLine>? lines = null, bool follows = false, bool keepKey = false)
    {
        if (!keepKey)
        {
            Cancel();
            _key = null;
        }
        bool same = state == _state && song == _song && lines == null && _lines.Count == 0;
        if (song != _song) _songStarted = _songChangedAt;
        _state = state;
        _song = song;
        _lines = lines ?? [];
        _follows = follows;
        CurrentLine = -1;
        if (follows) UpdateCurrentLine();
        if (same) return;
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(Message));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The line being sung: the last one that has started (a moment early, so it's lit as it's sung).</summary>
    private void UpdateCurrentLine()
    {
        double now = _player.Position + 0.25;
        int lo = 0, hi = _lines.Count - 1, found = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if ((_lines[mid].Time ?? 0) <= now)
            {
                found = mid;
                lo = mid + 1;
            }
            else hi = mid - 1;
        }
        CurrentLine = found;
    }

    // ------------------------------------------------------------------ the words

    /// <summary>Plain lyrics, a line each; runs of blank lines (between verses) become one.</summary>
    private static List<LyricLine> PlainLines(string text)
    {
        var lines = new List<LyricLine>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 && (lines.Count == 0 || lines[^1].Text.Length == 0)) continue;
            lines.Add(new LyricLine(line, null));
        }
        while (lines.Count > 0 && lines[^1].Text.Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    /// <summary>Synced lyrics ("[01:23.45] words"), in time order; a line with several times is sung each time.</summary>
    private static List<LyricLine> SyncedLines(string? text)
    {
        var lines = new List<LyricLine>();
        if (string.IsNullOrWhiteSpace(text)) return lines;
        foreach (var raw in text.Split('\n'))
        {
            var times = new List<double>();
            int at = 0;
            Match m;
            while ((m = TimeTag.Match(raw, at)).Success && m.Index == SkipSpaces(raw, at))
            {
                double seconds = int.Parse(m.Groups[1].Value) * 60
                    + double.Parse(m.Groups[2].Value.Replace(':', '.'), System.Globalization.CultureInfo.InvariantCulture);
                times.Add(seconds);
                at = m.Index + m.Length;
            }
            if (times.Count == 0) continue;
            var words = WordTimes.Replace(raw[at..], "").Trim();
            foreach (var t in times) lines.Add(new LyricLine(words, t));
        }
        lines.Sort((a, b) => (a.Time ?? 0).CompareTo(b.Time ?? 0));
        // Blank lines are pauses: keep one between verses, none at the ends
        var kept = new List<LyricLine>();
        foreach (var line in lines)
        {
            if (line.Text.Length == 0 && (kept.Count == 0 || kept[^1].Text.Length == 0)) continue;
            kept.Add(line);
        }
        while (kept.Count > 0 && kept[^1].Text.Length == 0) kept.RemoveAt(kept.Count - 1);
        return kept;
    }

    private static int SkipSpaces(string s, int at)
    {
        while (at < s.Length && char.IsWhiteSpace(s[at])) at++;
        return at;
    }

    // ------------------------------------------------------------------ looking them up

    private async Task<Entry> SearchAsync(string artist, string title, string? album, double duration, CancellationToken ct)
    {
        string a = AlbumArtService.SearchText(artist);
        var cut = CutTitle.Of(title);
        Result? best = null;
        foreach (var t in Spellings(title, cut))
        {
            best = Best(await GetAsync($"{SearchUrl}?track_name={Uri.EscapeDataString(t)}&artist_name={Uri.EscapeDataString(a)}", ct),
                artist, title, cut, album, duration);
            // Stations spell names their own way: a looser search, still checked against the artist and the title
            best ??= Best(await GetAsync($"{SearchUrl}?q={Uri.EscapeDataString(a + " " + t)}", ct), artist, title, cut, album, duration);
            if (best != null) break;
        }
        if (best == null) return new Entry { Found = false, Search = SearchVersion, When = DateTime.UtcNow };
        return new Entry
        {
            Found = true,
            Instrumental = best.Instrumental,
            Plain = best.PlainLyrics,
            Synced = best.SyncedLyrics,
            Duration = best.Duration,
            When = DateTime.UtcNow,
        };
    }

    /// <summary>
    /// The title as it was sent, then the other ways to look for it when nothing is found: its numbers the other way
    /// ("The 12 Days" is there as "The Twelve Days"), and one cut short without its last word, which may be half of one.
    /// </summary>
    private static List<string> Spellings(string title, CutTitle? cut)
    {
        var asSent = AlbumArtService.SearchText(cut?.Text ?? title);
        List<string> list = [asSent, .. NumberWords.Others(asSent)];
        if (cut is { GoesOn: true } && cut.WithoutLastWord() is { } rest && AlbumArtService.SearchText(rest) is { Length: > 0 } shorter) list.Add(shorter);
        return list;
    }

    private async Task<List<Result>> GetAsync(string url, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        // LRCLIB asks apps to say who they are
        request.Headers.UserAgent.ParseAdd(UserAgent);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (response.StatusCode == HttpStatusCode.NotFound) return [];
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        return await JsonSerializer.DeserializeAsync<List<Result>>(stream, Json, timeout.Token) ?? [];
    }

    /// <summary>
    /// The result that is this song: the same title and artist (<see cref="SongName"/>), with words (or marked as
    /// an instrumental). Words beat none, the same artist beats one that only shares a name, and for a music file the
    /// length that matches it (so the synced lines fit it) beats another version's. For a title cut short, one that
    /// begins with what was sent will do; the whole of it beats that, and fewer words more beat many.
    /// </summary>
    private static Result? Best(List<Result> results, string artist, string title, CutTitle? cut, string? album, double duration)
    {
        string wantTitle = Key(cut?.Text ?? title), wantArtist = Key(artist);
        string? wantAlbum = string.IsNullOrWhiteSpace(album) ? null : AlbumArtService.Normalize(album);
        Result? best = null;
        int bestScore = int.MinValue;
        foreach (var r in results)
        {
            if (r.TrackName == null || r.ArtistName == null) continue;
            string found = Key(r.TrackName);
            bool whole = SongName.Same(found, wantTitle);
            int more = 0;
            if (!whole)
            {
                if (cut is not { GoesOn: true } || CutTitle.WordsMore(wantTitle, found) is not { } words) continue;
                more = words;
            }
            var a = Key(r.ArtistName);
            bool sameArtist = SongName.Same(a, wantArtist);
            if (!sameArtist && (a.Length == 0 || wantArtist.Length == 0 || !(a.Contains(wantArtist) || wantArtist.Contains(a)))) continue;
            bool hasWords = !string.IsNullOrWhiteSpace(r.PlainLyrics) || !string.IsNullOrWhiteSpace(r.SyncedLyrics);
            if (!hasWords && !r.Instrumental) continue;
            int score = (hasWords ? 8 : 0) + (sameArtist ? 4 : 0);
            if (cut is { GoesOn: true }) score += whole ? 20 : -Math.Min(more, 6);
            if (!string.IsNullOrWhiteSpace(r.SyncedLyrics)) score += duration > 0 ? 3 : 1;
            if (duration > 0 && r.Duration is double d && d > 0)
            {
                double off = Math.Abs(d - duration);
                score += off <= 3 ? 6 : off <= 10 ? 2 : -4;
            }
            if (wantAlbum != null && r.AlbumName != null && AlbumArtService.Normalize(r.AlbumName) == wantAlbum) score += 2;
            if (score > bestScore)
            {
                best = r;
                bestScore = score;
            }
        }
        return best;
    }

    private static string Key(string name) => SongName.Key(AlbumArtService.Normalize(name));

    // ------------------------------------------------------------------ kept

    private void Remember(string key, Entry entry)
    {
        if (!_memory.ContainsKey(key)) _memoryOrder.Enqueue(key);
        _memory[key] = entry;
        while (_memoryOrder.Count > 40) _memory.Remove(_memoryOrder.Dequeue());
    }

    private static string CacheFile(string key) =>
        Path.Combine(CacheDir, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant() + ".json");

    private static async Task<Entry?> ReadCacheAsync(string key, CancellationToken ct)
    {
        var file = CacheFile(key);
        if (!File.Exists(file)) return null;
        try
        {
            await using var stream = File.OpenRead(file);
            var entry = await JsonSerializer.DeserializeAsync<Entry>(stream, Json, ct);
            if (entry == null || (!entry.Found && (entry.Search < SearchVersion || DateTime.UtcNow - entry.When > KeepMisses))) return null;
            return entry;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Info($"Lyrics cache unreadable, looking again: {ex.Message}");
            return null;
        }
    }

    private static async Task WriteCacheAsync(string key, Entry entry)
    {
        try
        {
            Directory.CreateDirectory(CacheDir);
            var file = CacheFile(key);
            var temp = file + ".tmp";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(entry, Json));
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception ex) { Log.Info($"Couldn't keep the lyrics: {ex.Message}"); }
    }

    /// <summary>What's kept for a song: its words, or that none were found (and when).</summary>
    private sealed class Entry
    {
        public bool Found { get; set; }
        public bool Instrumental { get; set; }
        public string? Plain { get; set; }
        public string? Synced { get; set; }
        /// <summary>None found, looked for as <see cref="SearchVersion"/> was then; 0 before 1.9.40.</summary>
        public int Search { get; set; }
        /// <summary>The song's length, in seconds, which paces a station's lyrics.</summary>
        public double? Duration { get; set; }
        public DateTime When { get; set; }
    }

    /// <summary>One of LRCLIB's search results.</summary>
    private sealed class Result
    {
        public string? TrackName { get; set; }
        public string? ArtistName { get; set; }
        public string? AlbumName { get; set; }
        public double? Duration { get; set; }
        public bool Instrumental { get; set; }
        public string? PlainLyrics { get; set; }
        public string? SyncedLyrics { get; set; }
    }
}
