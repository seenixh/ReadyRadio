using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Threading;
using InternetRadio.Controls;
using InternetRadio.Models;

namespace InternetRadio.Services;

/// <summary>A station of the directory's, or on the world map: where it is, and enough about it to show and play it.</summary>
public sealed class MapStation : IFilterStation
{
    public string Key { get; init; } = "";
    public string? DirectoryId { get; init; }
    public string Name { get; init; } = "";
    public double Latitude { get; init; }
    public double Longitude { get; init; }
    /// <summary>Position in map units.</summary>
    public Point Position { get; init; }
    /// <summary>The directory gives no exact location, only its country: it's not on the maps, but the random key can pick it.</summary>
    public bool Undisclosed { get; init; }
    public string? Country { get; init; }
    public string? CountryCode { get; init; }
    public string? State { get; init; }
    public string? Tags { get; init; }
    public string? Codec { get; init; }
    public int Bitrate { get; init; }
    public string StreamUrl { get; init; } = "";
    public string? FaviconUrl { get; init; }
    public string? Homepage { get; init; }
    public string? Language { get; init; }
    public int Votes { get; init; }

    /// <summary>The library's copy, when the station is in the library.</summary>
    public Station? Saved { get; set; }

    private string? _markId, _markUrl;
    /// <summary>What the map's marks know the station by: its directory ID (see MapMarksService).</summary>
    internal string? MarkId => string.IsNullOrWhiteSpace(DirectoryId) ? null : _markId ??= "id:" + DirectoryId.Trim().ToLowerInvariant();
    /// <summary>…and its stream, for stations the directory doesn't know.</summary>
    internal string? MarkUrl => string.IsNullOrWhiteSpace(StreamUrl) ? null : _markUrl ??= "url:" + StreamUrl.Trim().TrimEnd('/').ToLowerInvariant();

    /// <summary>The languages it broadcasts in, each under one name; none when the directory (and your library) doesn't say.</summary>
    public IReadOnlyList<string> Languages => StationLanguages.Of(string.IsNullOrWhiteSpace(Language) ? Saved?.Language : Language);

    // The directory's country, or the one you gave your copy when it has none
    string? IFilterStation.CountryCode => string.IsNullOrWhiteSpace(CountryCode) ? Saved?.CountryCode : CountryCode;
    string? IFilterStation.Country => string.IsNullOrWhiteSpace(CountryCode) ? Saved?.Country : Country;

    public bool InLibrary => Saved != null;
    public string Place => string.Join(", ", new[] { State, Country }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()).Distinct());
    public string Details
    {
        get
        {
            var parts = new List<string>();
            var genres = Station.SplitTags(Tags).Take(3).ToList();
            if (genres.Count > 0) parts.Add(string.Join(", ", genres));
            string quality = Station.FormatQuality(Codec, Bitrate);
            if (!string.IsNullOrEmpty(quality)) parts.Add(quality);
            return string.Join(" · ", parts);
        }
    }

    public Station ToStation() => Saved ?? new Station
    {
        RadioBrowserId = DirectoryId,
        Name = Name,
        StreamUrl = StreamUrl,
        Homepage = Homepage,
        FaviconUrl = FaviconUrl,
        Country = Country,
        CountryCode = CountryCode,
        State = State,
        Latitude = Undisclosed ? null : Latitude,
        Longitude = Undisclosed ? null : Longitude,
        Language = Language,
        Tags = Tags,
        Codec = Codec,
        Bitrate = Bitrate,
        DateAdded = DateTime.Now,
    };

    public static MapStation FromLibrary(Station s, Point position) => new()
    {
        Key = "lib:" + s.Id,
        DirectoryId = s.RadioBrowserId,
        Name = s.Name,
        Latitude = s.Latitude ?? 0,
        Longitude = s.Longitude ?? 0,
        Position = position,
        Country = s.Country,
        CountryCode = s.CountryCode,
        State = s.State,
        Tags = s.Tags,
        Codec = s.Codec,
        Bitrate = s.Bitrate,
        StreamUrl = s.StreamUrl,
        FaviconUrl = s.FaviconUrl,
        Homepage = s.Homepage,
        Language = s.Language,
        Saved = s,
    };
}

/// <summary>
/// Finds where stations are for the world map: the library's own stations (looked up in the directory by ID when the
/// library doesn't know yet), and every station in the directory that has a location, downloaded once and kept on
/// this PC for a week. The World map page and the radio's map share it. A station without an exact location isn't on the
/// maps, saved or not; the directory's are a list of their own, kept the same way, which only the random key picks from.
/// </summary>
public sealed class StationMapService
{
    private static readonly TimeSpan DirectoryMaxAge = TimeSpan.FromDays(7);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(10);
    private static string DirectoryFile => Path.Combine(AppPaths.CacheDir, "map-stations.json.gz");
    private static string UndisclosedFile => Path.Combine(AppPaths.CacheDir, "undisclosed-stations.json.gz");

    private readonly LibraryService _library;
    private readonly RadioBrowserClient _directory;
    private readonly HashSet<string> _lookedUp = new();
    private Task? _directoryTask;
    private Task? _undisclosedReading, _undisclosedDownload;
    private DateTime _undisclosedFailed;
    private List<MapStation> _undisclosed = new();
    private readonly DispatcherTimer _changeTimer;

    public StationMapService(LibraryService library, RadioBrowserClient directory)
    {
        _library = library;
        _directory = directory;
        // Saving or removing stations changes their color on the map: tell the maps once things settle
        _changeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _changeTimer.Tick += (_, _) =>
        {
            _changeTimer.Stop();
            Changed?.Invoke(this, EventArgs.Empty);
        };
        _library.StationsChanged += (_, _) => RaiseChanged();
    }

    /// <summary>What to work out about the directory's stations before the maps get them; runs in the background.</summary>
    public Action<IReadOnlyList<MapStation>>? Prepare { get; set; }

    /// <summary>The stations on the map changed: the library changed, locations were found or the list arrived.</summary>
    public event EventHandler? Changed;

    private void RaiseChanged()
    {
        _changeTimer.Stop();
        _changeTimer.Start();
    }

    /// <summary>
    /// The stations to draw: the library's, or every located station in the directory with the library's own marked
    /// (plus library stations that have a location the directory doesn't know).
    /// </summary>
    public List<MapStation> Build(bool everyStation)
    {
        var mine = LibraryStations();
        if (!everyStation || Directory.Count == 0) return mine;
        var all = new List<MapStation>(Directory.Count + mine.Count);
        var placed = new HashSet<Station>();
        foreach (var d in Directory)
        {
            d.Saved = _library.FindExisting(d.DirectoryId, d.StreamUrl);
            if (d.Saved != null) placed.Add(d.Saved);
            all.Add(d);
        }
        foreach (var m in mine)
            if (!placed.Contains(m.Saved!)) all.Add(m);
        return all;
    }

    /// <summary>
    /// Gets what the map needs: library locations, and the directory's list when <paramref name="everyStation"/>.
    /// Raises <see cref="Changed"/> when anything new arrived.
    /// </summary>
    public async Task LoadAsync(bool everyStation, bool refresh, IProgress<string>? progress = null)
    {
        if (await LocateLibraryAsync() > 0) RaiseChanged();
        if (!everyStation) return;
        int before = Directory.Count;
        var updated = DirectoryUpdated;
        await LoadDirectoryAsync(refresh, progress);
        if (Directory.Count != before || DirectoryUpdated != updated) Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The directory's located stations, once loaded.</summary>
    public IReadOnlyList<MapStation> Directory { get; private set; } = Array.Empty<MapStation>();

    /// <summary>When the copy of the directory was downloaded.</summary>
    public DateTime? DirectoryUpdated { get; private set; }

    /// <summary>The library's stations, where they are. One without an exact location isn't on the map.</summary>
    public List<MapStation> LibraryStations()
    {
        var list = new List<MapStation>();
        foreach (var s in _library.Stations)
        {
            if (s.Latitude is { } lat && s.Longitude is { } lon && !(lat == 0 && lon == 0))
                list.Add(MapStation.FromLibrary(s, WorldMapData.Project(lat, lon)));
        }
        return list;
    }

    /// <summary>
    /// Asks the directory where library stations are when the library doesn't know (stations saved before locations
    /// were kept). Only the stations' directory IDs are sent. Returns how many were found.
    /// </summary>
    public async Task<int> LocateLibraryAsync(CancellationToken ct = default)
    {
        var missing = _library.Stations
            .Where(s => s.Latitude == null && !string.IsNullOrEmpty(s.RadioBrowserId) && _lookedUp.Add(s.RadioBrowserId!))
            .ToList();
        if (missing.Count == 0) return 0;

        int found = 0;
        foreach (var chunk in missing.Chunk(100))
        {
            List<RbStation> results;
            try { results = await _directory.GetByUuidsAsync(chunk.Select(s => s.RadioBrowserId!), ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                Log.Error("Looking up station locations failed", ex);
                foreach (var s in chunk) _lookedUp.Remove(s.RadioBrowserId!);
                break;
            }
            var byId = results.Where(r => r.GeoLat != null && r.GeoLong != null).ToDictionary(r => r.StationUuid);
            foreach (var s in chunk)
            {
                if (!byId.TryGetValue(s.RadioBrowserId!, out var r)) continue;
                s.Latitude = r.GeoLat;
                s.Longitude = r.GeoLong;
                found++;
            }
        }
        if (found > 0) _library.ScheduleSave();
        return found;
    }

    /// <summary>Loads the directory's located stations: from this PC when the copy is fresh, otherwise from the directory.</summary>
    public Task LoadDirectoryAsync(bool refresh, IProgress<string>? progress)
    {
        if (_directoryTask is { IsCompleted: false }) return _directoryTask;
        return _directoryTask = LoadDirectoryCoreAsync(refresh, progress);
    }

    private async Task LoadDirectoryCoreAsync(bool refresh, IProgress<string>? progress)
    {
        if (!refresh && Directory.Count > 0 && DirectoryUpdated is { } at && DateTime.Now - at < DirectoryMaxAge) return;

        var file = new FileInfo(DirectoryFile);
        if (!refresh && Directory.Count == 0 && file.Exists)
        {
            progress?.Report("Loading the station map…");
            var cached = await Task.Run(() => Prepared(ReadCache(file.FullName)));
            if (cached != null)
            {
                await SetDirectoryAsync(cached, file.LastWriteTime);
                if (DateTime.Now - file.LastWriteTime < DirectoryMaxAge) return;
            }
        }

        progress?.Report("Downloading every station with a location from Radio Browser (about 25,000)…");
        var stations = await _directory.GetLocatedStationsAsync();
        var located = await Task.Run(() =>
        {
            var list = new List<CachedStation>(stations.Count);
            foreach (var r in stations)
            {
                if (r.GeoLat is not { } lat || r.GeoLong is not { } lon) continue;
                if (lat == 0 && lon == 0 || Math.Abs(lat) > 90 || Math.Abs(lon) > 180) continue;
                if (string.IsNullOrWhiteSpace(r.StreamUrl)) continue;
                var c = ToCache(r);
                (c.A, c.O) = (Math.Round(lat, 4), Math.Round(lon, 4));
                list.Add(c);
            }
            WriteCache(DirectoryFile, list);
            return Prepared(list.Select(ToMapStation).ToList());
        });
        await SetDirectoryAsync(located!, DateTime.Now);
    }

    private async Task SetDirectoryAsync(List<MapStation> stations, DateTime updated)
    {
        // The two lists are fetched on their own days: a station that has got a location since is on the map's now
        while (UndisclosedLoaded)
        {
            var all = _undisclosed;
            var apart = await Task.Run(() => Apart(all, stations));
            if (!ReferenceEquals(all, _undisclosed)) continue; // a newer copy came in the meantime
            Undisclosed = apart;
            break;
        }
        Directory = stations;
        DirectoryUpdated = updated;
    }

    // ------------------------------------------------------------------ the stations without an exact location

    /// <summary>
    /// The directory's stations that give no exact location, once loaded, without those whose stream is one of the map's
    /// stations' too.
    /// </summary>
    public IReadOnlyList<MapStation> Undisclosed { get; private set; } = Array.Empty<MapStation>();

    /// <summary>When the copy of <see cref="Undisclosed"/> was downloaded.</summary>
    public DateTime? UndisclosedUpdated { get; private set; }

    public bool UndisclosedLoaded => UndisclosedUpdated != null;

    /// <summary>
    /// Gets the stations without an exact location: from this PC, or from the directory when there's no copy yet, which
    /// it waits for only with <paramref name="wait"/>. A copy of a week or more does until the new one is here. If they
    /// can't be fetched, it's in the log, and they're still not loaded.
    /// </summary>
    public async Task LoadUndisclosedAsync(bool wait)
    {
        if (!UndisclosedLoaded) await (_undisclosedReading ??= ReadUndisclosedAsync());
        if (UndisclosedUpdated is { } at && DateTime.Now - at < DirectoryMaxAge) return;
        wait &= !UndisclosedLoaded;
        if (_undisclosedDownload is not { IsCompleted: false })
        {
            if (!wait && DateTime.Now - _undisclosedFailed < RetryAfter) return;
            _undisclosedDownload = DownloadUndisclosedAsync();
        }
        if (wait) await _undisclosedDownload;
    }

    private async Task ReadUndisclosedAsync()
    {
        var file = new FileInfo(UndisclosedFile);
        if (!file.Exists) return;
        var map = Directory;
        var (all, apart) = await Task.Run(() =>
        {
            var list = Named(ReadCache(file.FullName));
            return (list, list == null ? null : Apart(list, map));
        });
        if (all != null && !UndisclosedLoaded) await SetUndisclosedAsync(all, apart!, map, file.LastWriteTime);
    }

    private async Task DownloadUndisclosedAsync()
    {
        try
        {
            var stations = await _directory.GetUnlocatedStationsAsync();
            var map = Directory;
            var (all, apart) = await Task.Run(() =>
            {
                var list = stations.Where(r => !string.IsNullOrWhiteSpace(r.StreamUrl)).Select(ToCache).ToList();
                WriteCache(UndisclosedFile, list);
                var named = Named(list.Select(ToMapStation).ToList())!;
                return (named, Apart(named, map));
            });
            await SetUndisclosedAsync(all, apart, map, DateTime.Now);
            Log.Info($"Got the {all.Count:N0} stations without an exact location from the directory; {all.Count - apart.Count:N0} are on the map by another entry.");
        }
        catch (Exception ex)
        {
            _undisclosedFailed = DateTime.Now;
            Log.Error("Getting the stations without an exact location failed", ex);
        }
    }

    private async Task SetUndisclosedAsync(List<MapStation> all, List<MapStation> apart, IReadOnlyList<MapStation> map, DateTime updated)
    {
        // The map's list came in the meantime
        while (!ReferenceEquals(map, Directory))
        {
            map = Directory;
            apart = await Task.Run(() => Apart(all, map));
        }
        _undisclosed = all;
        Undisclosed = apart;
        UndisclosedUpdated = updated;
    }

    /// <summary>These stations without the ones that are among the map's too, by the directory's ID or by their stream.</summary>
    private static List<MapStation> Apart(List<MapStation> stations, IReadOnlyList<MapStation> map)
    {
        static string Stream(MapStation s) => s.StreamUrl.Trim().TrimEnd('/');
        var ids = new HashSet<string>(map.Where(s => s.DirectoryId != null).Select(s => s.DirectoryId!), StringComparer.OrdinalIgnoreCase);
        var streams = new HashSet<string>(map.Select(Stream), StringComparer.OrdinalIgnoreCase);
        return stations.Where(s => !(s.DirectoryId is { } id && ids.Contains(id)) && !streams.Contains(Stream(s))).ToList();
    }

    /// <summary>Reads the languages of their names now, away from the window's thread: the strict filter will ask for them.</summary>
    private static List<MapStation>? Named(List<MapStation>? stations)
    {
        if (stations != null)
            foreach (var s in stations) NameLanguages.Of(s.Name);
        return stations;
    }

    private static CachedStation ToCache(RbStation r) => new()
    {
        U = r.StationUuid, N = r.DisplayName, C = r.Country, CC = r.CountryCode, S = string.IsNullOrWhiteSpace(r.State) ? null : r.State.Trim(),
        T = string.IsNullOrWhiteSpace(r.Tags) ? null : r.Tags, K = r.Codec, B = r.Bitrate, R = r.StreamUrl,
        F = string.IsNullOrWhiteSpace(r.Favicon) ? null : r.Favicon, H = string.IsNullOrWhiteSpace(r.Homepage) ? null : r.Homepage,
        L = string.IsNullOrWhiteSpace(r.Language) ? null : r.Language, V = r.Votes,
    };

    private List<MapStation>? Prepared(List<MapStation>? stations)
    {
        if (stations != null) Prepare?.Invoke(stations);
        return stations;
    }

    private static List<MapStation>? ReadCache(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            using var unzip = new GZipStream(file, CompressionMode.Decompress);
            var list = JsonSerializer.Deserialize<List<CachedStation>>(unzip);
            return list?.Select(ToMapStation).ToList();
        }
        catch (Exception ex)
        {
            Log.Error("Reading the saved station map failed", ex);
            return null;
        }
    }

    private static void WriteCache(string path, List<CachedStation> list)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + ".tmp";
            using (var file = File.Create(temp))
            using (var zip = new GZipStream(file, CompressionLevel.Optimal))
                JsonSerializer.Serialize(zip, list);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error("Saving the station map failed", ex);
        }
    }

    private static MapStation ToMapStation(CachedStation c) => new()
    {
        Key = "dir:" + c.U,
        DirectoryId = c.U,
        Name = c.N,
        Latitude = c.A ?? 0,
        Longitude = c.O ?? 0,
        Position = c.A is { } lat && c.O is { } lon ? WorldMapData.Project(lat, lon) : default,
        Undisclosed = c.A == null || c.O == null,
        Country = c.C,
        CountryCode = c.CC,
        State = c.S,
        Tags = c.T,
        Codec = c.K,
        Bitrate = c.B,
        StreamUrl = c.R,
        FaviconUrl = c.F,
        Homepage = c.H,
        Language = c.L,
        Votes = c.V,
    };

    /// <summary>A directory station as kept on disk: short names keep the file small.</summary>
    private sealed class CachedStation
    {
        [JsonPropertyName("u")] public string U { get; set; } = "";
        [JsonPropertyName("n")] public string N { get; set; } = "";
        /// <summary>Where it is; neither for one without an exact location.</summary>
        [JsonPropertyName("a")] public double? A { get; set; }
        [JsonPropertyName("o")] public double? O { get; set; }
        [JsonPropertyName("c")] public string? C { get; set; }
        [JsonPropertyName("cc")] public string? CC { get; set; }
        [JsonPropertyName("s")] public string? S { get; set; }
        [JsonPropertyName("t")] public string? T { get; set; }
        [JsonPropertyName("k")] public string? K { get; set; }
        [JsonPropertyName("b")] public int B { get; set; }
        [JsonPropertyName("r")] public string R { get; set; } = "";
        [JsonPropertyName("f")] public string? F { get; set; }
        [JsonPropertyName("h")] public string? H { get; set; }
        [JsonPropertyName("l")] public string? L { get; set; }
        [JsonPropertyName("v")] public int V { get; set; }
    }
}
