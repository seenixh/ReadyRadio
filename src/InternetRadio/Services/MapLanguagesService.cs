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
/// The languages the world maps are limited to, the World map page's and the radio's alike: with any ticked, they show
/// only the stations that broadcast in one of them. None ticked, they show every station. The strict filter leaves out the
/// stations with a name in another language as well. Kept in the settings.
/// </summary>
public sealed class MapLanguagesService(SettingsService settings)
{
    /// <summary>Stands for the stations that don't name a language.</summary>
    public const string NotListed = StationLanguages.NotListed;

    /// <summary>The languages ticked, or the strict filter, changed.</summary>
    public event EventHandler? Changed;

    private List<string> Chosen => settings.Current.MapLanguages ??= new();

    /// <summary>The map is limited to some languages.</summary>
    public bool IsOn => Chosen.Count > 0;

    public bool IsChosen(string name) => Chosen.Contains(name);

    /// <summary>The languages ticked (and <see cref="NotListed"/>, if it is); none for every language.</summary>
    public IReadOnlySet<string> Names => Chosen.ToHashSet();

    public void Set(string name, bool chosen)
    {
        if (chosen == IsChosen(name)) return;
        if (chosen) Chosen.Add(name);
        else Chosen.RemoveAll(n => n == name);
        Save();
    }

    /// <summary>Every language again.</summary>
    public void Clear()
    {
        if (!IsOn) return;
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

    /// <summary>The stations to show: those in the languages ticked, or the same list with none ticked.</summary>
    public List<MapStation> Filter(List<MapStation> stations)
    {
        if (!IsOn) return stations;
        var chosen = Names;
        return stations.Where(s => Fits(s.Languages, s.Name, chosen)).ToList();
    }

    /// <summary>
    /// A station that broadcasts in these languages, by the directory, is one of those chosen; with the strict filter, only
    /// if its name isn't in another language.
    /// </summary>
    public bool Fits(IReadOnlyList<string> spoken, string? name, IReadOnlySet<string> chosen) =>
        StationLanguages.Fits(spoken, chosen) && !(IsStrict && NamesOther(name, chosen));

    // With only "Language not listed" chosen, there is no language to compare a name with
    private static bool NamesOther(string? name, IReadOnlySet<string> chosen) =>
        (chosen.Count > 1 || !chosen.Contains(NotListed)) && NameLanguages.IsOther(name, chosen);

    /// <summary>
    /// Reads what the filter will ask about these stations, away from the window's thread: the whole world takes a good part
    /// of a second the first time, and is remembered.
    /// </summary>
    public void Prepare(IReadOnlyList<MapStation> stations)
    {
        if (!IsOn) return;
        bool strict = IsStrict;
        foreach (var s in stations)
            if (s.Languages.Count > 0 && strict) NameLanguages.Of(s.Name);
    }

    /// <summary>How many of these stations the strict filter leaves out, that the languages ticked alone would show.</summary>
    public int LeftOut(IEnumerable<MapStation> stations)
    {
        if (!IsOn || !IsStrict) return 0;
        var chosen = Names;
        return stations.Count(s => StationLanguages.Fits(s.Languages, chosen) && NamesOther(s.Name, chosen));
    }

    /// <summary>
    /// The languages of these stations by name, with those that are ticked but none of them broadcast in, and how many
    /// name no language. With the strict filter, each counts the stations it would show on its own.
    /// </summary>
    public (List<MapLanguage> Languages, MapLanguage NotListed) Choices(IEnumerable<MapStation> stations)
    {
        var counts = new Dictionary<string, int>();
        var alone = new Dictionary<string, HashSet<string>>();
        bool strict = IsStrict;
        int notListed = 0;
        foreach (var s in stations)
        {
            if (s.Languages.Count == 0) notListed++;
            foreach (var name in s.Languages)
            {
                if (strict && !alone.ContainsKey(name)) alone[name] = [name];
                counts[name] = counts.GetValueOrDefault(name) + (strict && NameLanguages.IsOther(s.Name, alone[name]) ? 0 : 1);
            }
        }
        foreach (var name in Chosen)
            if (name != NotListed) counts.TryAdd(name, 0);
        return (counts.Select(c => new MapLanguage(c.Key, c.Value, IsChosen(c.Key)))
                .OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            new MapLanguage(NotListed, notListed, IsChosen(NotListed)));
    }

    /// <summary>"Spanish", "French and Spanish", "4 languages": what the map is limited to (empty with none ticked).</summary>
    public string Text
    {
        get
        {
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
