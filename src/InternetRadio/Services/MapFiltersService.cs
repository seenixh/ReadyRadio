using InternetRadio.Infrastructure;

namespace InternetRadio.Services;

/// <summary>A language to tick for the world map, with how many of the map's stations broadcast in it.</summary>
public sealed class MapLanguage(string name, int count, bool isChosen) : ObservableObject
{
    private bool _isChosen = isChosen;

    public string Name { get; } = name;
    public int Count { get; } = count;
    public string Detail => Count == 1 ? "1 station" : $"{Count:N0} stations";

    public bool IsChosen
    {
        get => _isChosen;
        set => Set(ref _isChosen, value);
    }
}

/// <summary>
/// Which stations the world maps show, the World map page's and the radio's alike. With any languages ticked, they show only
/// the stations that broadcast in one of them, and the strict filter leaves out the ones with a name in another language as
/// well. The stations that name no language can be left out or put in, with some languages or with all of them. The station
/// match filter leaves out the ones whose name has one of its entries, in any language. With none of these, they show every
/// station. Kept in the settings.
/// </summary>
public sealed class MapFiltersService(SettingsService settings)
{
    /// <summary>Stands for the stations that don't name a language.</summary>
    public const string NotListed = StationLanguages.NotListed;

    private MatchEntries _entries = new(null);
    private string _entriesText = "";

    /// <summary>The languages ticked, the strict filter or the station match filter changed.</summary>
    public event EventHandler? Changed;

    private List<string> Chosen => settings.Current.MapLanguages ??= new();

    /// <summary>The map leaves out some stations.</summary>
    public bool IsOn => HasLanguages || IsListedOnly || IsMatching;

    /// <summary>The map is limited to some languages.</summary>
    public bool HasLanguages => Chosen.Count > 0;

    /// <summary>The map shows every language, but not the stations that name none.</summary>
    public bool IsListedOnly => !HasLanguages && settings.Current.MapUnlistedOut;

    /// <summary>
    /// The map shows the stations that name no language: with every language unless they're taken out, and with some only if
    /// they're put in.
    /// </summary>
    public bool HasUnlisted
    {
        get => HasLanguages ? IsChosen(NotListed) : !settings.Current.MapUnlistedOut;
        set
        {
            if (value == HasUnlisted) return;
            if (HasLanguages && (value || CanBeStrict)) Set(NotListed, value);
            else
            {
                // With every language; also when they were all there was, and there'd be nothing left to show
                Chosen.Clear();
                settings.Current.MapUnlistedOut = !value;
                Save();
            }
        }
    }

    /// <summary>A language is ticked, which the strict filter needs to compare the names with.</summary>
    public bool CanBeStrict => Chosen.Exists(n => n != NotListed);

    public bool IsChosen(string name) => Chosen.Contains(name);

    /// <summary>The languages ticked (and <see cref="NotListed"/>, if it is); none for every language.</summary>
    public IReadOnlySet<string> Names => Chosen.ToHashSet();

    public void Set(string name, bool chosen)
    {
        if (chosen == IsChosen(name)) return;
        if (chosen) Chosen.Add(name);
        else Chosen.RemoveAll(n => n == name);
        // Back at every language later, that is every station again
        settings.Current.MapUnlistedOut = false;
        Save();
    }

    /// <summary>Every language again, and the stations that name none.</summary>
    public void Clear()
    {
        if (!HasLanguages && !IsListedOnly) return;
        Chosen.Clear();
        settings.Current.MapUnlistedOut = false;
        Save();
    }

    private void Save()
    {
        settings.Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The strict filter: a station whose name is in another language than those ticked is left out too, though the directory
    /// says it broadcasts in one of them. A name that gives no sign of a language stays.
    /// </summary>
    public bool IsStrict
    {
        get => settings.Current.MapLanguagesStrict;
        set
        {
            if (value == IsStrict) return;
            settings.Current.MapLanguagesStrict = value;
            Save();
        }
    }

    /// <summary>The station match filter's entries, as typed.</summary>
    public string MatchText => settings.Current.MapMatch ?? "";

    private MatchEntries Entries
    {
        get
        {
            if (_entriesText == MatchText) return _entries;
            _entriesText = MatchText;
            return _entries = new MatchEntries(_entriesText);
        }
    }

    /// <summary>The station match filter has something to look for.</summary>
    public bool HasEntries => Entries.Count > 0;

    /// <summary>The station match filter leaves out the stations whose name has one of its entries. It needs some to be on.</summary>
    public bool IsMatching
    {
        get => settings.Current.MapMatchOn && HasEntries;
        set
        {
            if (value == IsMatching || value && !HasEntries) return;
            settings.Current.MapMatchOn = value;
            Save();
        }
    }

    /// <summary>New entries go to work at once, whether the filter was on or not; with none left, it's off.</summary>
    public void Match(string text)
    {
        if (text == MatchText) return;
        settings.Current.MapMatch = text;
        settings.Current.MapMatchOn = HasEntries;
        Save();
    }

    /// <summary>The stations to show, or the same list with nothing to leave out.</summary>
    public List<MapStation> Filter(List<MapStation> stations)
    {
        if (!IsOn) return stations;
        var shows = Shows();
        return stations.Where(s => shows(s.Languages, s.Name)).ToList();
    }

    /// <summary>
    /// The filters as they are now, to ask about many stations: whether one that broadcasts in these languages (none, if the
    /// directory doesn't say) under this name is shown.
    /// </summary>
    public Func<IReadOnlyList<string>, string?, bool> Shows()
    {
        var chosen = Names;
        bool some = HasLanguages, listed = IsListedOnly, strict = IsStrict;
        var left = IsMatching ? Entries : null;
        return (spoken, name) =>
            (some ? StationLanguages.Fits(spoken, chosen) && !(strict && NamesOther(name, chosen)) : !listed || spoken.Count > 0) &&
            left?.Matches(name) != true;
    }

    // With only "Language not listed" chosen, there is no language to compare a name with
    private static bool NamesOther(string? name, IReadOnlySet<string> chosen) =>
        (chosen.Count > 1 || !chosen.Contains(NotListed)) && NameLanguages.IsOther(name, chosen);

    /// <summary>
    /// Reads what the filters will ask about these stations, away from the window's thread: the whole world takes a good part
    /// of a second the first time, and is remembered.
    /// </summary>
    public void Prepare(IReadOnlyList<MapStation> stations)
    {
        if (!HasLanguages) return;
        bool strict = IsStrict;
        foreach (var s in stations)
            if (s.Languages.Count > 0 && strict) NameLanguages.Of(s.Name);
    }

    /// <summary>
    /// How many of these stations the strict filter leaves out, that the languages ticked alone would show, and how many more
    /// the station match filter does.
    /// </summary>
    public (int Strict, int Match) LeftOut(IEnumerable<MapStation> stations)
    {
        var chosen = Names;
        bool some = HasLanguages, listed = IsListedOnly, isStrict = some && IsStrict;
        var left = IsMatching ? Entries : null;
        int strict = 0, match = 0;
        if (isStrict || left != null)
            foreach (var s in stations)
                if (some ? !StationLanguages.Fits(s.Languages, chosen) : listed && s.Languages.Count == 0) continue;
                else if (isStrict && NamesOther(s.Name, chosen)) strict++;
                else if (left?.Matches(s.Name) == true) match++;
        return (strict, match);
    }

    /// <summary>
    /// The languages of these stations by name, with those that are ticked but none of them broadcast in, and how many
    /// name no language. Each counts the stations it would show on its own, with the other filters as they are.
    /// </summary>
    public (List<MapLanguage> Languages, MapLanguage NotListed) Choices(IEnumerable<MapStation> stations)
    {
        var counts = new Dictionary<string, int>();
        var alone = new Dictionary<string, HashSet<string>>();
        bool strict = IsStrict;
        var left = IsMatching ? Entries : null;
        int notListed = 0;
        foreach (var s in stations)
        {
            bool matched = left?.Matches(s.Name) == true;
            if (s.Languages.Count == 0 && !matched) notListed++;
            foreach (var name in s.Languages)
            {
                if (strict && !alone.ContainsKey(name)) alone[name] = [name];
                counts[name] = counts.GetValueOrDefault(name) + (matched || strict && NameLanguages.IsOther(s.Name, alone[name]) ? 0 : 1);
            }
        }
        foreach (var name in Chosen)
            if (name != NotListed) counts.TryAdd(name, 0);
        return (counts.Select(c => new MapLanguage(c.Key, c.Value, IsChosen(c.Key)))
                .OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            new MapLanguage(NotListed, notListed, HasUnlisted));
    }

    /// <summary>The filters that are on, in short: "Spanish", "4 languages · match filter", "Match filter" (empty with none on).</summary>
    public string Text => !IsMatching ? LanguagesText : LanguagesText.Length > 0 ? $"{LanguagesText} · match filter" : "Match filter";

    /// <summary>"Spanish", "French and Spanish", "4 languages": the languages ticked (empty for every station).</summary>
    public string LanguagesText
    {
        get
        {
            if (IsListedOnly) return StationLanguages.Listed;
            var names = Chosen.Where(n => n != NotListed).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
            if (IsChosen(NotListed)) names.Add(names.Count == 0 ? NotListed : "not listed");
            return names.Count switch
            {
                0 => "",
                1 => names[0],
                2 => $"{names[0]} and {names[1]}",
                _ => IsChosen(NotListed) ? $"{names.Count - 1} languages and not listed" : $"{names.Count} languages",
            };
        }
    }
}
