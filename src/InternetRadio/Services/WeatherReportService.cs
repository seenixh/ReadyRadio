using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Threading;
using InternetRadio.Infrastructure;

namespace InternetRadio.Services;

/// <summary>What a weather icon shows.</summary>
public enum WeatherSky { Clear, PartlyCloudy, Cloudy, Rain, Thunder, Snow, Fog, Wind }

/// <summary>The latest conditions at the nearest weather station, in the units the report is in.</summary>
public sealed record WeatherNow(double? Temperature, double? FeelsLike, string Sky, WeatherSky Kind, string? Wind, double? Humidity,
    DateTimeOffset Observed, string Station);

/// <summary>
/// One part of the forecast, such as "Tonight" or "Saturday", in the words the weather service writes it, and when it
/// starts (in the area's own time), when the service says.
/// </summary>
public sealed record WeatherPeriod(string Name, bool IsDaytime, int? Temperature, string Short, string Detailed, WeatherSky Kind,
    string? Wind, DateTimeOffset? Start = null);

/// <summary>The forecast for an area, and the latest conditions near it.</summary>
public sealed record WeatherReport(string Point, string Place, WeatherNow? Now, IReadOnlyList<WeatherPeriod> Periods, DateTime Fetched,
    bool Metric)
{
    /// <summary>"°F" or "°C".</summary>
    public string Unit => Metric ? "°C" : "°F";

    /// <summary>Whether it's day now, by the forecast: its first part is the day or the night under way.</summary>
    public bool IsDay => Periods.Count == 0 || Periods[0].IsDaytime;
}

/// <summary>
/// Gets the local forecast and the latest conditions from the US National Weather Service, the same reports its weather
/// radio reads, while something shows them (the modern radio's screen while the weather plays). Only the area's
/// coordinates, already rounded to about 10 km, are sent. It checks again every half hour while it's shown.
/// </summary>
public sealed class WeatherReportService : ObservableObject
{
    public static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(30);
    /// <summary>After a failure, how long before trying the same area again.</summary>
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(3);
    /// <summary>Conditions older than this are left out: the station has stopped reporting.</summary>
    private static readonly TimeSpan StaleAfter = TimeSpan.FromHours(3);

    private readonly WeatherService _weather;
    private readonly HttpClient _http;
    private readonly DispatcherTimer _timer;
    private readonly HashSet<object> _viewers = new();
    private WeatherReport? _report;
    private string? _error;
    private bool _fetching;
    private DateTime _failedAt;
    private string? _failedFor;
    // The service's forecast address, stations and place name for an area, which don't change
    private (string Point, string Forecast, string Stations, string Place)? _grid;

    public WeatherReportService(WeatherService weather, HttpClient http)
    {
        _weather = weather;
        _http = http;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _timer.Tick += (_, _) => RefreshIfDue();
        // A new area: its forecast straight away
        _weather.Changed += (_, _) =>
        {
            Changed();
            RefreshIfDue();
        };
    }

    /// <summary>The report for the area as it's set now, or null until there is one.</summary>
    public WeatherReport? Report => _report is { } r && r.Point == Point ? r : null;

    public bool IsFetching => _fetching;

    /// <summary>The weather service only covers the United States and its territories.</summary>
    public bool IsCovered => WeatherAlertService.Covers(_weather.CountryCode);

    /// <summary>What to say in the report's place while there's none, or null.</summary>
    public string? Message
    {
        get
        {
            if (!IsCovered) return "The forecast comes from the US National Weather Service, so it's only for the United States.";
            if (Point == null) return "Set your area by ZIP code, or with Use my location, on the Local weather page to see the forecast.";
            if (Report != null) return null;
            if (_error != null && !_fetching) return $"Couldn't get the forecast: {_error}. Trying again in a few minutes.";
            return "Getting the forecast…";
        }
    }

    /// <summary>The report, its message, or whether it's being fetched changed.</summary>
    public event EventHandler? ReportChanged;

    /// <summary>Something showing the report: while anything is, it's kept up to date.</summary>
    public void Watch(object viewer, bool watching)
    {
        if (!(watching ? _viewers.Add(viewer) : _viewers.Remove(viewer))) return;
        if (_viewers.Count > 0)
        {
            _timer.Start();
            RefreshIfDue();
        }
        else _timer.Stop();
    }

    private static bool Metric => !WeatherService.UsesMiles;

    /// <summary>The area as the service takes it: "latitude,longitude", or null when the area has no coordinates.</summary>
    private string? Point => _weather.HasCoordinates
        ? string.Create(CultureInfo.InvariantCulture, $"{_weather.Area.Latitude:0.0###},{_weather.Area.Longitude:0.0###}")
        : null;

    /// <summary>The weather service's web page for the area: the forecast, any alerts, and the radar.</summary>
    public string WebPage => WebAddress.Weather(_weather.Area.Latitude, _weather.Area.Longitude);

    private void RefreshIfDue()
    {
        if (_fetching || _viewers.Count == 0 || !IsCovered || Point is not { } point) return;
        var report = Report;
        if (report != null && DateTime.Now - report.Fetched < RefreshEvery && report.Metric == Metric) return;
        if (_failedFor == point && DateTime.Now - _failedAt < RetryAfter) return;
        _ = FetchAsync(point);
    }

    private async Task FetchAsync(string point)
    {
        bool metric = Metric;
        _fetching = true;
        Changed();
        string? error = null;
        WeatherReport? fresh = null;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        try
        {
            if (_grid is not { } grid || grid.Point != point) _grid = grid = await GridAsync(point, cts.Token);
            var periods = await PeriodsAsync(grid.Forecast + (metric ? "?units=si" : ""), metric, cts.Token);
            WeatherNow? now = null;
            try
            {
                now = await NowAsync(grid.Stations, metric, cts.Token);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException)
            {
                // The forecast is what matters: the conditions are left out
                Log.Error("Getting the weather conditions failed", ex);
            }
            fresh = new WeatherReport(point, grid.Place, now, periods, DateTime.Now, metric);
        }
        catch (OperationCanceledException)
        {
            error = "the weather service didn't answer";
        }
        catch (HttpRequestException ex)
        {
            error = ex.StatusCode is { } code ? $"the weather service answered {(int)code}" : "no connection to the weather service";
            Log.Error("Getting the forecast failed", ex);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            error = "the weather service's answer couldn't be read";
            Log.Error("Reading the forecast failed", ex);
        }
        finally
        {
            _fetching = false;
        }

        if (fresh != null)
        {
            _report = fresh;
            _failedFor = null;
        }
        else
        {
            _failedFor = point;
            _failedAt = DateTime.Now;
        }
        _error = error;
        Changed();
        // The area changed while it was fetching
        if (Point != point) RefreshIfDue();
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(Report));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(IsFetching));
        ReportChanged?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ the weather service

    private async Task<JsonDocument> GetAsync(string url, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd("application/geo+json");
        using var response = await _http.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        return await JsonDocument.ParseAsync(stream, cancellationToken: token);
    }

    /// <summary>Where the area's forecast and weather stations are, and the town it's near ("Springfield, IL").</summary>
    private async Task<(string Point, string Forecast, string Stations, string Place)> GridAsync(string point, CancellationToken token)
    {
        using var doc = await GetAsync($"https://api.weather.gov/points/{point}", token);
        var p = doc.RootElement.GetProperty("properties");
        string forecast = p.GetProperty("forecast").GetString() ?? throw new InvalidOperationException("no forecast for the area");
        string stations = p.GetProperty("observationStations").GetString() ?? throw new InvalidOperationException("no stations for the area");
        string place = "";
        if (p.TryGetProperty("relativeLocation", out var rel) && rel.TryGetProperty("properties", out var rp))
        {
            string? city = Text(rp, "city"), state = Text(rp, "state");
            place = string.Join(", ", new[] { city, state }.Where(t => !string.IsNullOrWhiteSpace(t)));
        }
        return (point, forecast, stations, place);
    }

    private async Task<List<WeatherPeriod>> PeriodsAsync(string url, bool metric, CancellationToken token)
    {
        using var doc = await GetAsync(url, token);
        var periods = new List<WeatherPeriod>();
        foreach (var p in doc.RootElement.GetProperty("properties").GetProperty("periods").EnumerateArray())
        {
            string name = Text(p, "name") ?? "";
            string shortText = Text(p, "shortForecast") ?? "";
            int? temperature = p.TryGetProperty("temperature", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt32() : null;
            // The service gives the unit it chose: in case it isn't the one asked for
            if (temperature is { } value && Text(p, "temperatureUnit") is { } unit)
            {
                if (metric && unit == "F") temperature = (int)Math.Round((value - 32) / 1.8);
                else if (!metric && unit == "C") temperature = (int)Math.Round(value * 1.8 + 32);
            }
            string? wind = string.Join(" ", new[] { Text(p, "windDirection"), Text(p, "windSpeed") }.Where(w => !string.IsNullOrWhiteSpace(w)));
            bool day = p.TryGetProperty("isDaytime", out var d) && d.ValueKind == JsonValueKind.True;
            DateTimeOffset? start = DateTimeOffset.TryParse(Text(p, "startTime"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var s)
                ? s : null;
            periods.Add(new WeatherPeriod(name, day, temperature, shortText, Text(p, "detailedForecast") ?? shortText,
                KindOf(Text(p, "icon"), shortText), string.IsNullOrWhiteSpace(wind) ? null : wind, start));
        }
        return periods;
    }

    /// <summary>The latest conditions from the nearest of the area's stations that has reported lately.</summary>
    private async Task<WeatherNow?> NowAsync(string stationsUrl, bool metric, CancellationToken token)
    {
        List<(string Id, string Name)> stations;
        using (var doc = await GetAsync(stationsUrl, token))
        {
            stations = doc.RootElement.GetProperty("features").EnumerateArray()
                .Select(f => f.GetProperty("properties"))
                .Select(p => (Text(p, "stationIdentifier") ?? "", Text(p, "name") ?? ""))
                .Where(s => s.Item1 != "")
                .Take(3)
                .ToList();
        }
        foreach (var (id, name) in stations)
        {
            using var doc = await GetAsync($"https://api.weather.gov/stations/{Uri.EscapeDataString(id)}/observations/latest", token);
            var p = doc.RootElement.GetProperty("properties");
            double? celsius = Measure(p, "temperature");
            if (celsius == null || !DateTimeOffset.TryParse(Text(p, "timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) continue;
            if (DateTimeOffset.Now - at > StaleAfter) continue;
            double? feels = Measure(p, "windChill") ?? Measure(p, "heatIndex");
            string? icon = Text(p, "icon");
            string sky = Text(p, "textDescription") ?? "";
            // No words from the station: its icon's, when it has one (with neither, the card uses the forecast's)
            if (sky.Length == 0 && IconKind(icon) is { } seen) sky = Words(seen);
            double? kmh = Measure(p, "windSpeed");
            double? from = Measure(p, "windDirection");
            string? wind = kmh == null ? null
                : kmh < 1 ? "Calm"
                : $"{(from is { } deg ? Compass(deg) + " " : "")}{Math.Round(metric ? kmh.Value : kmh.Value * 0.621371)} {(metric ? "km/h" : "mph")}";
            double? Shown(double? c) => c is { } v ? (metric ? v : v * 1.8 + 32) : null;
            return new WeatherNow(Shown(celsius), Shown(feels), sky, KindOf(icon, sky), wind, Measure(p, "relativeHumidity"), at, name);
        }
        return null;
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>A measurement's value ({"unitCode": …, "value": …}), or null when the station didn't give one.</summary>
    private static double? Measure(JsonElement e, string name) =>
        e.TryGetProperty(name, out var m) && m.ValueKind == JsonValueKind.Object && m.TryGetProperty("value", out var v) &&
        v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static readonly string[] Points = { "N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE", "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW" };

    /// <summary>"NW" for a wind from 315°.</summary>
    public static string Compass(double degrees) => Points[(int)Math.Round(((degrees % 360) + 360) % 360 / 22.5) % 16];

    // ------------------------------------------------------------------ icons

    /// <summary>
    /// What a forecast's icon shows, from the conditions the service names in the icon's address
    /// (".../icons/land/day/tsra_sct,40/rain,20"): the stormiest of them, as a radio report would lead with it.
    /// Failing that, from the words.
    /// </summary>
    public static WeatherSky KindOf(string? icon, string words) => IconKind(icon) ?? WordsKind(words);

    /// <summary>The sky in words, as the weather service puts it, for a station that gives only its icon.</summary>
    private static string Words(WeatherSky kind) => kind switch
    {
        WeatherSky.Clear => "Clear", WeatherSky.PartlyCloudy => "Partly Cloudy", WeatherSky.Cloudy => "Cloudy",
        WeatherSky.Rain => "Rain", WeatherSky.Thunder => "Thunderstorms", WeatherSky.Snow => "Snow", WeatherSky.Fog => "Fog",
        _ => "Windy",
    };

    // The stormiest of the codes in the weather service's icon address
    private static WeatherSky? IconKind(string? icon)
    {
        WeatherSky? best = null;
        if (icon != null && icon.IndexOf("/icons/", StringComparison.OrdinalIgnoreCase) is int at and >= 0)
        {
            var path = icon[(at + 7)..].Split('?')[0].Split('/');
            // land/day/code,pop/code,pop
            foreach (var part in path.Skip(2))
            {
                if (CodeKind(part.Split(',')[0]) is { } kind && (best == null || Rank(kind) > Rank(best.Value))) best = kind;
            }
        }
        return best;
    }

    private static int Rank(WeatherSky kind) => kind switch
    {
        WeatherSky.Thunder => 7, WeatherSky.Snow => 6, WeatherSky.Rain => 5, WeatherSky.Fog => 4, WeatherSky.Wind => 3,
        WeatherSky.Cloudy => 2, WeatherSky.PartlyCloudy => 1, _ => 0,
    };

    private static WeatherSky? CodeKind(string code) => code switch
    {
        "skc" or "few" or "hot" or "cold" => WeatherSky.Clear,
        "sct" => WeatherSky.PartlyCloudy,
        "bkn" or "ovc" => WeatherSky.Cloudy,
        _ when code.StartsWith("wind", StringComparison.Ordinal) => WeatherSky.Wind,
        "snow" or "blizzard" or "snow_sleet" or "snow_fzra" or "rain_snow" => WeatherSky.Snow,
        "rain" or "rain_showers" or "rain_showers_hi" or "fzra" or "rain_fzra" or "rain_sleet" or "sleet" => WeatherSky.Rain,
        "tsra" or "tsra_sct" or "tsra_hi" or "tornado" or "hurricane" or "tropical_storm" => WeatherSky.Thunder,
        "fog" or "haze" or "smoke" or "dust" => WeatherSky.Fog,
        _ => null,
    };

    private static WeatherSky WordsKind(string words)
    {
        string w = words.ToLowerInvariant();
        bool Has(params string[] any) => any.Any(w.Contains);
        if (Has("thunder", "tornado", "hurricane", "tropical storm")) return WeatherSky.Thunder;
        if (Has("snow", "flurr", "blizzard")) return WeatherSky.Snow;
        if (Has("rain", "shower", "drizzle", "sleet", "freezing", "ice pellets")) return WeatherSky.Rain;
        if (Has("fog", "haze", "smoke", "mist", "dust")) return WeatherSky.Fog;
        if (Has("wind", "breezy", "blustery")) return WeatherSky.Wind;
        if (Has("partly", "mostly sunny", "mostly clear")) return WeatherSky.PartlyCloudy;
        if (Has("cloud", "overcast")) return WeatherSky.Cloudy;
        if (Has("clear", "sunny", "fair")) return WeatherSky.Clear;
        return WeatherSky.Cloudy;
    }
}
