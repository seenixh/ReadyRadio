using System.Text.Json.Serialization;
using System.Windows.Threading;
using InternetRadio.Infrastructure;
using InternetRadio.Models;

namespace InternetRadio.Services;

/// <summary>A station's rating, as kept in station-ratings.json.</summary>
public sealed class StationRating
{
    public string? Name { get; set; }

    /// <summary>The station's id in the Radio Browser directory, when it came from there.</summary>
    public string? RadioBrowserId { get; set; }

    public string? StreamUrl { get; set; }

    /// <summary>0.25 to 3, in quarter stars.</summary>
    public double Stars { get; set; }

    /// <summary>How many stars there were to give: a rating that doesn't say is out of five, from before 1.9.8.</summary>
    public int OutOf { get; set; } = StarScale.Before;

    /// <summary>The station was removed from the saved ones: its stars don't show, and come back if it's saved again.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Removed { get; set; }

    public DateTime Rated { get; set; } = DateTime.Now;
}

/// <summary>
/// How the user rated their stations, from a quarter star to three stars. A rating belongs to the station (its
/// directory id, or its stream address), not to one copy of it, so it shows the same stars wherever it's listed. The
/// stations with stars are saved ones: giving a station stars saves it. Kept in station-ratings.json.
/// </summary>
public sealed class StationRatingsService
{
    private readonly DispatcherTimer _saveTimer;
    private List<StationRating> _ratings = new();
    private Dictionary<string, StationRating> _byId = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, StationRating> _byUrl = new(StringComparer.OrdinalIgnoreCase);

    public StationRatingsService()
    {
        Shared = this;
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _saveTimer.Tick += (_, _) => SaveNow();
    }

    /// <summary>The one the stations read their ratings from.</summary>
    public static StationRatingsService? Shared { get; private set; }

    /// <summary>A station's rating changed.</summary>
    public event EventHandler? Changed;

    /// <summary>Saves a station (if it isn't yet) and returns its saved copy: what giving it stars does first.</summary>
    public Func<Station, Station>? SaveStation { get; set; }

    public int Count => _ratings.Count;

    public void Load()
    {
        var list = JsonStore.Load<List<StationRating>>(AppPaths.StationRatingsFile);
        _ratings = list?.Where(r => r.Stars > 0 && (!string.IsNullOrWhiteSpace(r.RadioBrowserId) || !string.IsNullOrWhiteSpace(r.StreamUrl))).ToList()
                   ?? new List<StationRating>();
        int converted = _ratings.Count(ToThree);
        Index();
        if (converted == 0) return;
        Log.Info($"{converted:N0} station ratings out of five are out of {StarScale.Most} now");
        SaveNow();
    }

    /// <summary>A rating out of five becomes one out of three. False when it was out of three already.</summary>
    private static bool ToThree(StationRating rating)
    {
        if (rating.OutOf == StarScale.Most) return false;
        rating.Stars = StarScale.From(rating.Stars, rating.OutOf);
        rating.OutOf = StarScale.Most;
        return true;
    }

    /// <summary>Writes the ratings to disk. False when that failed.</summary>
    public bool SaveNow()
    {
        _saveTimer.Stop();
        try
        {
            JsonStore.Save(AppPaths.StationRatingsFile, _ratings, indented: true);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Could not save the station ratings", ex);
            return false;
        }
    }

    /// <summary>A station's rating (0 when it hasn't been rated).</summary>
    public double Get(Station station) => Shown(Find(station));

    private static double Shown(StationRating? rating) => rating is { Removed: false } ? rating.Stars : 0;

    /// <summary>Rates a station, saving it first if it isn't saved; 0 takes its rating away.</summary>
    public void Set(Station station, double stars)
    {
        if (station.IsLocal) return;
        stars = StarScale.Snap(stars);
        if (stars > 0 && SaveStation != null) station = SaveStation(station);
        var rating = Find(station);
        if (Math.Abs(Shown(rating) - stars) < 0.001) return;
        if (stars <= 0)
        {
            if (rating != null) _ratings.Remove(rating);
        }
        else
        {
            if (rating == null) _ratings.Add(rating = new StationRating());
            rating.Name = station.Name;
            if (!string.IsNullOrWhiteSpace(station.RadioBrowserId)) rating.RadioBrowserId = station.RadioBrowserId;
            if (!string.IsNullOrWhiteSpace(station.StreamUrl)) rating.StreamUrl = station.StreamUrl;
            rating.Stars = stars;
            rating.OutOf = StarScale.Most;
            rating.Removed = false;
            rating.Rated = DateTime.Now;
        }
        Index();
        RaiseChanged();
    }

    private void RaiseChanged()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>These stations were removed from the saved ones: their stars are put aside.</summary>
    public void PutAside(IEnumerable<Station> stations) => Mark(stations, removed: true);

    /// <summary>These stations were saved: ones that had stars when they were removed have them again.</summary>
    public void BringBack(IEnumerable<Station> stations) => Mark(stations, removed: false);

    private void Mark(IEnumerable<Station> stations, bool removed)
    {
        bool changed = false;
        foreach (var station in stations)
        {
            if (Find(station) is not { } rating || rating.Removed == removed) continue;
            rating.Removed = removed;
            station.RaiseRating();
            changed = true;
        }
        if (changed) RaiseChanged();
    }

    /// <summary>Changes a station's details (its stream address, say), and keeps its stars with it.</summary>
    public void KeepWith(Station station, Action edit)
    {
        var rating = Find(station);
        edit();
        if (rating == null) return;
        var now = Find(station);
        if (ReferenceEquals(now, rating)) return;
        if (now != null) _ratings.Remove(now);
        rating.Name = station.Name;
        rating.StreamUrl = station.StreamUrl;
        Index();
        RaiseChanged();
    }

    /// <summary>The ratings of the saved stations, for a backup.</summary>
    public List<StationRating> ForBackup() => _ratings.Where(r => !r.Removed).ToList();

    /// <summary>Brings a backup's ratings in. Stations rated here keep the stars they have. Returns how many were new.</summary>
    public int Merge(IEnumerable<StationRating> ratings)
    {
        int added = 0;
        foreach (var r in ratings)
        {
            if (r.Stars <= 0 || (string.IsNullOrWhiteSpace(r.RadioBrowserId) && string.IsNullOrWhiteSpace(r.StreamUrl))) continue;
            if (Find(r.RadioBrowserId, r.StreamUrl) is { } mine)
            {
                if (!mine.Removed) continue;
                _ratings.Remove(mine);
            }
            ToThree(r);
            r.Removed = false;
            _ratings.Add(r);
            Index(r);
            added++;
        }
        if (added > 0) RaiseChanged();
        return added;
    }

    /// <summary>The rating for a station: by its directory id, or failing that its stream address.</summary>
    private StationRating? Find(Station station) => Find(station.RadioBrowserId, station.StreamUrl);

    private StationRating? Find(string? directoryId, string? url)
    {
        if (!string.IsNullOrWhiteSpace(directoryId) && _byId.TryGetValue(directoryId, out var byId)) return byId;
        return !string.IsNullOrWhiteSpace(url) && _byUrl.TryGetValue(LibraryService.NormalizeUrl(url), out var byUrl) ? byUrl : null;
    }

    private void Index()
    {
        _byId = new(StringComparer.OrdinalIgnoreCase);
        _byUrl = new(StringComparer.OrdinalIgnoreCase);
        foreach (var r in _ratings) Index(r);
    }

    private void Index(StationRating r)
    {
        if (!string.IsNullOrWhiteSpace(r.RadioBrowserId)) _byId[r.RadioBrowserId!] = r;
        if (!string.IsNullOrWhiteSpace(r.StreamUrl)) _byUrl[LibraryService.NormalizeUrl(r.StreamUrl!)] = r;
    }
}
