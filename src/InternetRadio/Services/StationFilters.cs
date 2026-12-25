using System.ComponentModel;
using InternetRadio.Models;

namespace InternetRadio.Services;

/// <summary>What the filters go by: a station's name, languages and country.</summary>
public interface IFilterStation
{
    string Name { get; }

    /// <summary>The languages it broadcasts in, each under one name; none if it doesn't say.</summary>
    IReadOnlyList<string> Languages { get; }

    /// <summary>Its two-letter country code, if it gives one.</summary>
    string? CountryCode { get; }

    /// <summary>Its country's name, as the directory has it.</summary>
    string? Country { get; }
}

/// <summary>A language or a country to tick in the filters, with how many stations it has.</summary>
public sealed class FilterChoice(string id, string name, int count, bool isChosen) : INotifyPropertyChanged
{
    private int _count = count;
    private bool _isChosen = isChosen;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The language's name, or the country's code.</summary>
    public string Id { get; } = id;
    public string Name { get; } = name;

    /// <summary>The stations it would show on its own, with the other filters as they are.</summary>
    public int Count
    {
        get => _count;
        set
        {
            if (_count == value) return;
            _count = value;
            PropertyChanged?.Invoke(this, new(nameof(Detail)));
        }
    }

    public string Detail => Stations(Count);

    public bool IsChosen
    {
        get => _isChosen;
        set
        {
            if (_isChosen == value) return;
            _isChosen = value;
            PropertyChanged?.Invoke(this, new(nameof(IsChosen)));
        }
    }

    /// <summary>"1 station", "2,264 stations".</summary>
    public static string Stations(int count) => count == 1 ? "1 station" : $"{count:N0} stations";
}

/// <summary>What the filters do with some stations (see <see cref="StationFilters.Count"/>).</summary>
/// <param name="All">How many stations there are.</param>
/// <param name="Shown">How many the filters leave.</param>
/// <param name="Unlisted">
/// How many that name no language are left when they're included: the strict filter and the title filter go for them as well.
/// </param>
/// <param name="ByStrict">How many the strict filter leaves out, that the languages ticked alone would leave.</param>
/// <param name="ByTitle">How many more the station title filter leaves out.</param>
/// <param name="Languages">Their languages by name, and any that's ticked but none of them broadcast in.</param>
/// <param name="Countries">Their countries by name, and any that's ticked but none of them are from.</param>
public sealed record FilterCounts(int All, int Shown, int Unlisted, int ByStrict, int ByTitle,
    List<FilterChoice> Languages, List<FilterChoice> Countries);

/// <summary>
/// The filters of the world maps, or of the random button (see <see cref="FiltersService"/>): which stations they leave.
/// With any languages ticked, only the stations that broadcast in one of them, and the strict filter leaves out the ones with
/// a name in another language as well. For the random button, the stations that name no language can be put in with them, or
/// with no language ticked, left out. The station title filter leaves out the ones whose name has one of its keywords, in any
/// language, or leaves only those, reversed. With any countries ticked, only the stations from one of them. With none of these,
/// every station.
/// </summary>
/// <param name="current">The set it goes by, in the settings as they are now.</param>
/// <param name="save">Keeps a change.</param>
/// <param name="countryName">A country's name for its code, or the code itself if it isn't known.</param>
public sealed class StationFilters(Func<FilterSet> current, Action save, Func<string, string> countryName)
{
    /// <summary>Stands for the stations that don't name a language.</summary>
    public const string NotListed = StationLanguages.NotListed;

    private MatchEntries _entries = new(null);
    private string _entriesText = "";

    /// <summary>Any of the filters changed.</summary>
    public event EventHandler? Changed;

    private void Keep()
    {
        save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private List<string> Chosen => current().Languages ??= new();
    private List<string> Places => current().Countries ??= new();

    /// <summary>Some stations are left out.</summary>
    public bool IsOn => HasLanguages || !HasUnlisted || IsMatching || HasCountries;

    // ------------------------------------------------------------------ languages

    /// <summary>Only some languages.</summary>
    public bool HasLanguages => Chosen.Exists(n => n != NotListed);

    /// <summary>
    /// The stations that name no language are in. Without any language ticked they are, with every other station, unless the
    /// random button's filters leave them out. Ticking the first language leaves them out, and they can be put in with it; with
    /// the last one unticked, they're in again. (The maps' filters have no choice for it.)
    /// </summary>
    public bool HasUnlisted
    {
        get => HasLanguages ? IsChosen(NotListed) : !current().UnlistedOut;
        set
        {
            if (value == HasUnlisted) return;
            if (HasLanguages)
            {
                Set(NotListed, value);
                return;
            }
            current().UnlistedOut = !value;
            Keep();
        }
    }

    public bool IsChosen(string name) => Chosen.Contains(name);

    /// <summary>The languages ticked (and <see cref="NotListed"/>, if those stations are put in); none for every language.</summary>
    public IReadOnlySet<string> Names => HasLanguages ? Chosen.ToHashSet() : new HashSet<string>();

    /// <summary>Ticks a language, or unticks it.</summary>
    public void Set(string name, bool chosen)
    {
        if (chosen == IsChosen(name)) return;
        bool had = HasLanguages;
        // (the stations that name none go with the languages: they were put in with the ones before, if any)
        if (!had) Chosen.Clear();
        if (chosen) Chosen.Add(name);
        else Chosen.RemoveAll(n => n == name);
        if (!HasLanguages) Chosen.Clear();
        if (had != HasLanguages) current().UnlistedOut = false;
        Keep();
    }

    /// <summary>Every language again. The other filters stay as they are, on or off.</summary>
    public void ClearLanguages()
    {
        if (!HasLanguages) return;
        Chosen.Clear();
        Keep();
    }

    /// <summary>
    /// The strict filter: a station whose name is in another language than those ticked is left out too, though the directory
    /// says it broadcasts in one of them. A name that gives no sign of a language stays.
    /// </summary>
    public bool IsStrict
    {
        get => current().Strict;
        set
        {
            if (value == IsStrict) return;
            current().Strict = value;
            Keep();
        }
    }

    // ------------------------------------------------------------------ countries

    /// <summary>Only some countries. A station that doesn't say where it's from is left out then.</summary>
    public bool HasCountries => Places.Count > 0;

    public bool IsFrom(string code) => Places.Contains(code, StringComparer.OrdinalIgnoreCase);

    /// <summary>Ticks a country (its two-letter code), or unticks it.</summary>
    public void SetCountry(string code, bool chosen)
    {
        if (chosen == IsFrom(code)) return;
        if (chosen) Places.Add(code.ToUpperInvariant());
        else Places.RemoveAll(c => c.Equals(code, StringComparison.OrdinalIgnoreCase));
        Keep();
    }

    /// <summary>Every country again. The other filters stay as they are.</summary>
    public void ClearCountries()
    {
        if (!HasCountries) return;
        Places.Clear();
        Keep();
    }

    /// <summary>The names of the countries ticked.</summary>
    public IReadOnlyList<string> CountryNames =>
        Places.Select(c => countryName(c.ToUpperInvariant())).Order(StringComparer.CurrentCultureIgnoreCase).ToList();

    // ------------------------------------------------------------------ the title

    /// <summary>The station title filter's keywords, as typed.</summary>
    public string MatchText => current().Title ?? "";

    private MatchEntries Entries
    {
        get
        {
            if (_entriesText == MatchText) return _entries;
            _entriesText = MatchText;
            return _entries = new MatchEntries(_entriesText);
        }
    }

    /// <summary>The station title filter has something to look for.</summary>
    public bool HasEntries => Entries.Count > 0;

    /// <summary>
    /// The station title filter leaves out the stations whose name has one of its keywords, or all others if it's reversed.
    /// It needs some to be on.
    /// </summary>
    public bool IsMatching
    {
        get => current().TitleOn && HasEntries;
        set
        {
            if (value == IsMatching || value && !HasEntries) return;
            current().TitleOn = value;
            Keep();
        }
    }

    /// <summary>
    /// The station title filter leaves only the stations whose name has one of its keywords, instead of leaving them out.
    /// Reversing it turns it on. It's kept while the filter is off, or has no keywords.
    /// </summary>
    public bool IsReversed
    {
        get => current().TitleReversed;
        set
        {
            if (value == IsReversed) return;
            current().TitleReversed = value;
            if (value && HasEntries) current().TitleOn = true;
            Keep();
        }
    }

    /// <summary>New keywords go to work at once, whether the filter was on or not; with none left, it's off.</summary>
    public void Match(string text)
    {
        if (text == MatchText) return;
        current().Title = text;
        current().TitleOn = HasEntries;
        Keep();
    }

    /// <summary>Whether the station title filter, as it is now, leaves out a station with this name.</summary>
    private Func<string?, bool> TitleLeavesOut()
    {
        if (!IsMatching) return _ => false;
        var entries = Entries;
        bool reversed = IsReversed;
        return name => entries.Matches(name) != reversed;
    }

    // ------------------------------------------------------------------ the stations

    /// <summary>The stations the filters leave, or the same list with nothing to leave out.</summary>
    public List<T> Filter<T>(List<T> stations) where T : IFilterStation
    {
        if (!IsOn) return stations;
        var shows = Shows();
        return stations.Where(s => shows(s)).ToList();
    }

    /// <summary>The filters as they are now, to ask about many stations: whether they leave one.</summary>
    public Func<IFilterStation, bool> Shows()
    {
        var chosen = Names;
        bool some = HasLanguages, strict = IsStrict, unlistedOut = !some && !HasUnlisted;
        var from = HasCountries ? new HashSet<string>(Places, StringComparer.OrdinalIgnoreCase) : null;
        var leavesOut = TitleLeavesOut();
        return s =>
            (from == null || s.CountryCode is { } code && from.Contains(code.Trim())) &&
            (!some || StationLanguages.Fits(s.Languages, chosen) && !(strict && NameLanguages.IsOther(s.Name, chosen))) &&
            !(unlistedOut && s.Languages.Count == 0) &&
            !leavesOut(s.Name);
    }

    /// <summary>The names' languages are needed: reading those of the whole world takes a moment the first time.</summary>
    internal bool ReadsNames => HasLanguages && IsStrict;

    /// <summary>
    /// What the filters do with these stations, and the languages and countries to choose from. Each of those counts the
    /// stations it would leave on its own, with the other filters as they are.
    /// </summary>
    public FilterCounts Count(IEnumerable<IFilterStation> stations)
    {
        var chosen = Names;
        bool some = HasLanguages, strict = IsStrict, unlistedOut = !HasUnlisted;
        var from = HasCountries ? new HashSet<string>(Places, StringComparer.OrdinalIgnoreCase) : null;
        var leavesOut = TitleLeavesOut();
        var languages = new Dictionary<string, int>();
        var alone = new Dictionary<string, HashSet<string>>();
        var countries = new Dictionary<string, (int Count, string? Name)>(StringComparer.OrdinalIgnoreCase);
        int all = 0, shown = 0, unlisted = 0, byStrict = 0, byTitle = 0;
        foreach (var s in stations)
        {
            all++;
            var spoken = s.Languages;
            string code = s.CountryCode?.Trim() ?? "";
            bool isThere = from == null || from.Contains(code), isLeftOut = leavesOut(s.Name);
            foreach (var name in spoken)
            {
                if (strict && !alone.ContainsKey(name)) alone[name] = [name];
                bool counts = isThere && !isLeftOut && !(strict && NameLanguages.IsOther(s.Name, alone[name]));
                languages[name] = languages.GetValueOrDefault(name) + (counts ? 1 : 0);
            }
            bool fits = some ? StationLanguages.Fits(spoken, chosen) : spoken.Count > 0 || !unlistedOut;
            bool isOther = some && strict && NameLanguages.IsOther(s.Name, chosen);
            bool isLeft = fits && !isOther && !isLeftOut;
            if (code.Length > 0)
            {
                var (count, name) = countries.GetValueOrDefault(code);
                countries[code] = (count + (isLeft ? 1 : 0), name ?? s.Country);
            }
            if (!isThere) continue;
            if (isLeft) shown++;
            if (spoken.Count > 0 && !fits) continue;
            // One that names no language isn't among those the other two leave out, unless it's put in
            bool isOut = spoken.Count == 0 && unlistedOut;
            if (isOther) byStrict += isOut ? 0 : 1;
            else if (isLeftOut) byTitle += isOut ? 0 : 1;
            else if (spoken.Count == 0) unlisted++;
        }
        foreach (var name in Chosen)
            if (name != NotListed) languages.TryAdd(name, 0);
        foreach (var code in Places) countries.TryAdd(code, (0, null));
        return new FilterCounts(all, shown, unlisted, byStrict, byTitle,
            Sorted(languages.Select(l => new FilterChoice(l.Key, l.Key, l.Value, IsChosen(l.Key)))),
            Sorted(countries.Select(c => new FilterChoice(c.Key.ToUpperInvariant(), NameOf(c.Key.ToUpperInvariant(), c.Value.Name), c.Value.Count, IsFrom(c.Key)))));
    }

    private static List<FilterChoice> Sorted(IEnumerable<FilterChoice> choices) =>
        choices.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>"United Kingdom" for GB, rather than the directory's long names; the station's own name for a code that isn't known.</summary>
    private string NameOf(string code, string? listed)
    {
        string name = countryName(code);
        return name != code || string.IsNullOrWhiteSpace(listed) ? name : listed.Trim();
    }

    // ------------------------------------------------------------------ in words

    /// <summary>The filters that are on, in short, for the radio's map: "Spanish", "4 languages · title filter · Canada" (empty with none on).</summary>
    public string Text
    {
        get
        {
            var parts = new List<string>();
            if (HasLanguages) parts.Add(LanguagesText);
            if (IsMatching) parts.Add(parts.Count == 0 ? "Title filter" : "title filter");
            if (CountryNames is { Count: > 0 } places) parts.Add(places.Count > 2 ? $"{places.Count} countries" : RandomWords.Some(places));
            return string.Join(" · ", parts);
        }
    }

    /// <summary>The filters that are on, one by one: "English (strict) · no titles with news · Canada and France".</summary>
    public string Words
    {
        get
        {
            var parts = new List<string>();
            if (HasLanguages)
                parts.Add(RandomWords.Some(Chosen.Where(n => n != NotListed).Order(StringComparer.CurrentCultureIgnoreCase).ToList()) +
                          (IsStrict ? " (strict)" : "") + (HasUnlisted ? ", with undefined stations" : ""));
            else if (!HasUnlisted) parts.Add("no undefined stations");
            if (IsMatching)
            {
                string typed = string.Join(' ', MatchText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                parts.Add((IsReversed ? "only titles with " : "no titles with ") + (typed.Length > 40 ? typed[..38].TrimEnd(' ', ',') + "…" : typed));
            }
            if (HasCountries) parts.Add(RandomWords.Some(CountryNames));
            return parts.Count == 0 ? "No filters on: every station" : string.Join(" · ", parts);
        }
    }

    /// <summary>"Spanish", "French and Spanish", "4 languages": the languages ticked (empty for every language).</summary>
    public string LanguagesText
    {
        get
        {
            var names = Chosen.Where(n => n != NotListed).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
            return names.Count switch
            {
                0 => "",
                1 => names[0],
                2 => $"{names[0]} and {names[1]}",
                _ => $"{names.Count} languages",
            };
        }
    }
}
