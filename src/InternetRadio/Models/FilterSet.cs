namespace InternetRadio.Models;

/// <summary>One set of station filters, as kept in the settings: the world maps', or the random button's.</summary>
public sealed class FilterSet
{
    /// <summary>
    /// Only the stations in these languages, such as "Spanish" (and for the random button, StationLanguages.NotListed for those
    /// that name none). Empty: every language.
    /// </summary>
    public List<string>? Languages { get; set; }

    /// <summary>For the random button, without any languages: the stations that name none are left out.</summary>
    public bool UnlistedOut { get; set; }

    /// <summary>The languages leave out stations with a name in another language too, whatever the directory says they speak.</summary>
    public bool Strict { get; set; }

    /// <summary>The station title filter's keywords, as typed: "power,hitz,102" (see MatchEntries).</summary>
    public string? Title { get; set; }

    /// <summary>The stations whose name has one of the keywords are left out; off, the keywords are only kept.</summary>
    public bool TitleOn { get; set; }

    /// <summary>The title filter the other way around: only the stations whose name has one of the keywords.</summary>
    public bool TitleReversed { get; set; }

    /// <summary>Only the stations from these countries (two-letter codes). Empty: every country.</summary>
    public List<string>? Countries { get; set; }

    public FilterSet Copy() => new()
    {
        Languages = Languages?.ToList(),
        UnlistedOut = UnlistedOut,
        Strict = Strict,
        Title = Title,
        TitleOn = TitleOn,
        TitleReversed = TitleReversed,
        Countries = Countries?.ToList(),
    };
}
