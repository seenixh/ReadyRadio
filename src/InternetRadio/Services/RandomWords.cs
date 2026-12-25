namespace InternetRadio.Services;

/// <summary>What the radio's random key picks from, in words: for its tooltip and its notes.</summary>
public static class RandomWords
{
    /// <summary>
    /// "Worldwide stations", "Worldwide stations in Spanish", "Worldwide stations with a language listed", "Canada and France",
    /// "Canada (Spanish)", "Worldwide stations, title filter on" or "Saved stations (2 stars and up)", which none of its filters
    /// apply to.
    /// </summary>
    /// <param name="world">It picks from every station in the world, not from the saved ones.</param>
    /// <param name="stars">Picking from the saved ones, the fewest stars they need; 0 for any.</param>
    /// <param name="countries">The names of the countries it's limited to; none for every country.</param>
    /// <param name="languages">The languages it's limited to; none for any language.</param>
    /// <param name="matching">Its station title filter leaves some out.</param>
    /// <param name="listed">Not limited to any languages, it leaves out the stations that name none.</param>
    public static string From(bool world, int stars, IEnumerable<string> countries, IReadOnlyCollection<string> languages, bool matching = false,
        bool listed = false)
    {
        if (!world) return $"Saved stations ({(stars == 0 ? "any" : StarScale.AtLeast(stars))})";
        if (matching) return From(world, stars, countries, languages, listed: listed) + ", title filter on";
        string places = Some(Sorted(countries));
        if (languages.Count == 0)
            return places.Length == 0 ? "Worldwide stations" + (listed ? " with a language listed" : "") : places + (listed ? " (language listed)" : "");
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
    public static string Some(IReadOnlyList<string> names) => names.Count switch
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
