using InternetRadio.Models;

namespace InternetRadio.Services;

/// <summary>What a set of filters is for.</summary>
public enum FilterFor
{
    /// <summary>Both world maps: the World map page's and the radio's.</summary>
    Map,
    /// <summary>The radio's random button, while it picks from every station in the world.</summary>
    Random,
}

/// <summary>The station filters: a set for the world maps and another for the random button, each kept in the settings.</summary>
public sealed class FiltersService(SettingsService settings)
{
    public StationFilters Map { get; } = new(() => settings.Current.MapFilters ??= new(), settings.Save, Regions.CountryName);
    public StationFilters Random { get; } = new(() => settings.Current.RandomFilters ??= new(), settings.Save, Regions.CountryName);
    public StationFilters For(FilterFor use) => use == FilterFor.Map ? Map : Random;

    /// <summary>
    /// Reads what the filters will ask about these stations, away from the window's thread: the whole world takes a good part
    /// of a second the first time, and is remembered.
    /// </summary>
    public void Prepare(IReadOnlyList<IFilterStation> stations)
    {
        if (!Map.ReadsNames && !Random.ReadsNames) return;
        foreach (var s in stations) NameLanguages.Of(s.Name);
    }
}
