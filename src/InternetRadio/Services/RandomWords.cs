namespace InternetRadio.Services;

/// <summary>What the radio's random key picks from, in words: for its tooltip and its notes.</summary>
public static class RandomWords
{
    /// <summary>
    /// "Worldwide stations", "Worldwide stations in Spanish", "Canada and France", "Canada (Spanish)", "Worldwide stations,
    /// match filter on" or "Saved stations (2 stars and up) in Canada".
    /// </summary>
    /// <param name="world">It picks from every station in the world, not from the saved ones.</param>
    /// <param name="stars">Picking from the saved ones, the fewest stars they need; 0 for any.</param>
    /// <param name="countries">The names of the countries ticked for it; none for every country.</param>
    /// <param name="languages">Picking from the world, the languages it's limited to; none for any language.</param>
    /// <param name="matching">Picking from the world, the map's station match filter leaves some out.</param>
    /// <param name="listed">Picking from the world, the stations that name no language are left out.</param>
    public static string From(bool world, int stars, IEnumerable<string> countries, IReadOnlyCollection<string> languages, bool matching = false,
        bool listed = false)
    {
        if (world && matching) return From(world, stars, countries, languages, listed: listed) + ", match filter on";
        string places = Some(Sorted(countries));
        if (!world)
            return $"Saved stations ({(stars == 0 ? "any" : StarScale.AtLeast(stars))})" + (places.Length == 0 ? "" : $" in {places}");
        if (languages.Count == 0)
            return listed ? places.Length == 0 ? "Worldwide stations with a language listed" : $"{places} (with a language listed)"
                : places.Length == 0 ? "Worldwide stations" : places;
        if (places.Length == 0) return "Worldwide stations " + In(languages);
        string spoken = Some(Spoken(languages));
        if (languages.Contains(StationLanguages.NotListed))
            spoken += spoken.Length == 0 ? "no language listed" : " or no language listed";
        return $"{places} ({spoken})";
    }

    /// <summary>"in French and Spanish", "with no language listed" or "in Spanish or with no language listed".</summary>
    public static string In(IReadOnlyCollection<string> languages)
    {
        string spoken = Some(Spoken(languages));
        if (!languages.Contains(StationLanguages.NotListed)) return "in " + spoken;
        return spoken.Length == 0 ? "with no language listed" : $"in {spoken} or with no language listed";
    }

    /// <summary>Up to three of the names, and how many more there are.</summary>
    private static string Some(List<string> names) => names.Count switch
    {
        0 => "",
        1 => names[0],
        2 => $"{names[0]} and {names[1]}",
        3 => $"{names[0]}, {names[1]} and {names[2]}",
        _ => $"{names[0]}, {names[1]}, {names[2]} and {names.Count - 3} more",
    };

    private static List<string> Spoken(IEnumerable<string> languages) => Sorted(languages.Where(l => l != StationLanguages.NotListed));

    private static List<string> Sorted(IEnumerable<string> names) => names.OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
}
