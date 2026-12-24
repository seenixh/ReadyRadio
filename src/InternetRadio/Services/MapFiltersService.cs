using InternetRadio.Infrastructure;

namespace InternetRadio.Services;

/// <summary>A language to tick for the world map, with how many of the map's stations broadcast in it.</summary>
public sealed class MapLanguage(string name, int count, bool isChosen) : ObservableObject
{
    private bool _isChosen = isChosen;

    public string Name { get; } = name;
    public int Count { get; } = count;
    public string Detail => Stations(Count);

    /// <summary>"1 station", "2,264 stations".</summary>
    public static string Stations(int count) => count == 1 ? "1 station" : $"{count:N0} stations";

    public bool IsChosen
    {
        get => _isChosen;
        set => Set(ref _isChosen, value);
    }
}

/// <summary>
/// Which stations the world maps show, the World map page's and the radio's alike. With any languages ticked, they show only
/// the stations that broadcast in one of them, and the strict filter leaves out the ones with a name in another language as
/// well. The stations that name no language can be put in with them. The station title filter leaves out the ones whose name
/// has one of its entries, in any language, or shows only those, reversed. With none of these, they show every station. Kept in
/// the settings.
/// </summary>
public sealed class MapFiltersService(SettingsService settings)
{
    /// <summary>Stands for the stations that don't name a language.</summary>
    public const string NotListed = StationLanguages.NotListed;

    private MatchEntries _entries = new(null);
    private string _entriesText = "";

    /// <summary>The languages ticked, the strict filter or the station title filter changed.</summary>
    public event EventHandler? Changed;

    private List<string> Chosen => settings.Current.MapLanguages ??= new();

    /// <summary>The map leaves out some stations.</summary>
    public bool IsOn => HasLanguages || IsMatching;

    /// <summary>The map is limited to some languages. Without, it shows every station, less those of the title filter.</summary>
    public bool HasLanguages => Chosen.Exists(n => n != NotListed);

    /// <summary>
    /// The stations that name no language are put in with the languages ticked. Without any, every station is shown, these
    /// too, and there is nothing to put them in with: it stays off.
    /// </summary>
    public bool HasUnlisted
    {
        get => HasLanguages && IsChosen(NotListed);
        set
        {
            if (HasLanguages) Set(NotListed, value);
        }
    }

    public bool IsChosen(string name) => Chosen.Contains(name);

    /// <summary>The languages ticked (and <see cref="NotListed"/>, if those stations are put in); none for every language.</summary>
    public IReadOnlySet<string> Names => HasLanguages ? Chosen.ToHashSet() : new HashSet<string>();

    /// <summary>Ticks a language, or unticks it.</summary>
    public void Set(string name, bool chosen)
    {
        if (chosen == IsChosen(name)) return;
        // (the stations that name none go with the languages: they were put in with the ones before, if any)
        if (!HasLanguages) Chosen.Clear();
        if (chosen) Chosen.Add(name);
        else Chosen.RemoveAll(n => n == name);
        if (!HasLanguages) Chosen.Clear();
        Save();
    }

    /// <summary>Every station again, in any language. The title filter stays as it is, on or off.</summary>
    public void ClearLanguages()
    {
        if (!HasLanguages) return;
        Chosen.Clear();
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

    /// <summary>The station title filter's entries, as typed.</summary>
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

    /// <summary>The station title filter has something to look for.</summary>
    public bool HasEntries => Entries.Count > 0;

    /// <summary>
    /// The station title filter leaves out the stations whose name has one of its entries, or all others if it's reversed. It
    /// needs some to be on.
    /// </summary>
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

    /// <summary>
    /// The station title filter shows only the stations whose name has one of its entries, instead of leaving them out.
    /// Reversing it turns it on. It's kept while the filter is off, or has no entries.
    /// </summary>
    public bool IsReversed
    {
        get => settings.Current.MapMatchReversed;
        set
        {
            if (value == IsReversed) return;
            settings.Current.MapMatchReversed = value;
            if (value && HasEntries) settings.Current.MapMatchOn = true;
            Save();
        }
    }

    /// <summary>Whether the station title filter, as it is now, leaves out a station with this name.</summary>
    private Func<string?, bool> TitleLeavesOut()
    {
        if (!IsMatching) return _ => false;
        var entries = Entries;
        bool reversed = IsReversed;
        return name => entries.Matches(name) != reversed;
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
        bool some = HasLanguages, strict = IsStrict;
        var leavesOut = TitleLeavesOut();
        return (spoken, name) =>
            (!some || StationLanguages.Fits(spoken, chosen) && !(strict && NameLanguages.IsOther(name, chosen))) &&
            !leavesOut(name);
    }

    /// <summary>
    /// Reads what the filters will ask about these stations, away from the window's thread: the whole world takes a good part
    /// of a second the first time, and is remembered.
    /// </summary>
    public void Prepare(IReadOnlyList<MapStation> stations)
    {
        if (!HasLanguages || !IsStrict) return;
        foreach (var s in stations) NameLanguages.Of(s.Name);
    }

    /// <summary>
    /// How many of these stations the strict filter leaves out, that the languages ticked alone would show, and how many more
    /// the station title filter does. And how many that name no language are shown when they're included: both filters go for
    /// them as well. And how many are shown with no language ticked: every one, less those of the title filter.
    /// </summary>
    public (int Strict, int Match, int Unlisted, int Every) Count(IEnumerable<MapStation> stations)
    {
        var chosen = Names;
        bool some = HasLanguages, isStrict = some && IsStrict, unlistedOut = some && !HasUnlisted;
        var leavesOut = TitleLeavesOut();
        int strict = 0, match = 0, unlisted = 0, every = 0;
        foreach (var s in stations)
        {
            bool names = s.Languages.Count > 0, isLeftOut = leavesOut(s.Name);
            if (!isLeftOut) every++;
            if (names && some && !StationLanguages.Fits(s.Languages, chosen)) continue;
            bool isOut = !names && unlistedOut; // not one of those the other two leave out
            if (isStrict && NameLanguages.IsOther(s.Name, chosen)) strict += isOut ? 0 : 1;
            else if (isLeftOut) match += isOut ? 0 : 1;
            else if (!names) unlisted++;
        }
        return (strict, match, unlisted, every);
    }

    /// <summary>
    /// The languages of these stations by name, with those that are ticked but none of them broadcast in. Each counts the
    /// stations it would show on its own, with the other filters as they are.
    /// </summary>
    public List<MapLanguage> Choices(IEnumerable<MapStation> stations)
    {
        var counts = new Dictionary<string, int>();
        var alone = new Dictionary<string, HashSet<string>>();
        bool strict = IsStrict;
        var leavesOut = TitleLeavesOut();
        foreach (var s in stations)
        {
            bool isLeftOut = leavesOut(s.Name);
            foreach (var name in s.Languages)
            {
                if (strict && !alone.ContainsKey(name)) alone[name] = [name];
                counts[name] = counts.GetValueOrDefault(name) + (isLeftOut || strict && NameLanguages.IsOther(s.Name, alone[name]) ? 0 : 1);
            }
        }
        foreach (var name in Chosen)
            if (name != NotListed) counts.TryAdd(name, 0);
        return counts.Select(c => new MapLanguage(c.Key, c.Value, IsChosen(c.Key)))
            .OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>The filters that are on, in short: "Spanish", "4 languages · title filter", "Title filter" (empty with none on).</summary>
    public string Text => !IsMatching ? LanguagesText : LanguagesText.Length > 0 ? $"{LanguagesText} · title filter" : "Title filter";

    /// <summary>"Spanish", "French and Spanish", "4 languages": the languages ticked (empty for every station).</summary>
    public string LanguagesText
    {
        get
        {
            var names = Chosen.Where(n => n != NotListed).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
            if (names.Count > 0 && IsChosen(NotListed)) names.Add("not listed");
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
