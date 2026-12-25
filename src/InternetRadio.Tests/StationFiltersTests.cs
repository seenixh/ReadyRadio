using InternetRadio.Models;
using InternetRadio.Services;
using Xunit;

namespace InternetRadio.Tests;

/// <summary>Which stations the filters leave, what they count, and how they're put in words.</summary>
public class StationFiltersTests
{
    private sealed record Station(string Name, string? Listed, string? CountryCode, string? Country = null) : IFilterStation
    {
        public IReadOnlyList<string> Languages => StationLanguages.Of(Listed);
    }

    private static readonly List<Station> World =
    [
        new("Power FM", "english", "US"), new("News 102", "english", "CA"), new("Radio Lumen", "french", "FR"),
        new("Canal Sur Noticias", "english", "US"), new("Jazz Nord", "french,english", "ca "), new("Quiet Strings", null, "AT"),
        new("Harbor Jazz", "", null), new("Island Sound", "english", "XK", "Kosovo"),
    ];

    private readonly FilterSet _set = new();
    private int _changes;
    private readonly StationFilters _filters;

    public StationFiltersTests() => _filters = new(() => _set, () => _changes++, code => code switch
    {
        "US" => "United States", "CA" => "Canada", "FR" => "France", "AT" => "Austria", _ => code,
    });

    private string Left => string.Join(", ", _filters.Filter(World).Select(s => s.Name));
    private static string Counts(IEnumerable<FilterChoice> choices) => string.Join(", ", choices.Select(c => $"{c.Name} {c.Count}{(c.IsChosen ? "*" : "")}"));

    [Fact]
    public void With_none_on_every_station_is_left()
    {
        Assert.False(_filters.IsOn);
        Assert.Same(World, _filters.Filter(World));
        var counts = _filters.Count(World);
        Assert.Equal((8, 8, 2), (counts.All, counts.Shown, counts.Unlisted));
        Assert.True(_filters.HasUnlisted);
        Assert.Equal("English 5, French 2", Counts(counts.Languages));
        Assert.Equal("Austria 1, Canada 2, France 1, Kosovo 1, United States 2", Counts(counts.Countries));
        Assert.Equal(("", "No filters on: every station"), (_filters.Text, _filters.Words));
    }

    [Fact]
    public void Countries_leave_only_their_stations()
    {
        _filters.SetCountry("ca", true);
        Assert.Equal("News 102, Jazz Nord", Left);
        _filters.SetCountry("FR", true);
        Assert.Equal("News 102, Radio Lumen, Jazz Nord", Left);
        Assert.Equal(("CA,FR", 2), (string.Join(",", _set.Countries!), _changes));
        _filters.SetCountry("CA", true);
        Assert.Equal(2, _changes);
        Assert.Equal(("Canada and France", "Canada and France"), (_filters.Text, _filters.Words));
        _filters.SetCountry("CA", false);
        Assert.Equal("Radio Lumen", Left);
        _filters.ClearCountries();
        Assert.False(_filters.IsOn);
    }

    [Fact]
    public void Each_choice_counts_with_the_other_filters_as_they_are()
    {
        _filters.Set("English", true);
        _filters.SetCountry("CA", true);
        var counts = _filters.Count(World);
        Assert.Equal((8, 2), (counts.All, counts.Shown));
        Assert.Equal("English 2*, French 1", Counts(counts.Languages));
        Assert.Equal("Austria 0, Canada 2*, France 0, Kosovo 1, United States 2", Counts(counts.Countries));
        Assert.Equal(_filters.Filter(World).Count, counts.Shown);
    }

    [Fact]
    public void All_of_them_together()
    {
        _filters.Set("English", true);
        _filters.HasUnlisted = true;
        _filters.IsStrict = true;
        _filters.Match("power, news");
        Assert.Equal("Jazz Nord, Quiet Strings, Harbor Jazz, Island Sound", Left);
        var counts = _filters.Count(World);
        Assert.Equal((4, 1, 2, 2), (counts.Shown, counts.ByStrict, counts.ByTitle, counts.Unlisted));
        Assert.Equal("English (strict), with undefined stations · no titles with power, news", _filters.Words);
        Assert.Equal("English · title filter", _filters.Text);
        _filters.IsReversed = true;
        Assert.Equal("Power FM, News 102", Left);
        _filters.SetCountry("US", true);
        Assert.Equal("Power FM", Left);
        Assert.Equal("English (strict), with undefined stations · only titles with power, news · United States", _filters.Words);
        // Without a language, there is nothing for the strict filter to go by, and the ones not listed are in with the rest
        _filters.ClearLanguages();
        Assert.True(_filters.HasUnlisted);
        Assert.Equal("only titles with power, news · United States", _filters.Words);
    }

    [Fact]
    public void Undefined_stations_can_be_left_out_without_a_language()
    {
        _filters.HasUnlisted = false;
        Assert.True(_filters.IsOn);
        Assert.Equal("Power FM, News 102, Radio Lumen, Canal Sur Noticias, Jazz Nord, Island Sound", Left);
        var counts = _filters.Count(World);
        // The number stays on the choice: how many ticking it puts back
        Assert.Equal((8, 6, 2), (counts.All, counts.Shown, counts.Unlisted));
        Assert.Equal("Austria 0, Canada 2, France 1, Kosovo 1, United States 2", Counts(counts.Countries));
        Assert.Equal("no undefined stations", _filters.Words);
        Assert.Empty(_filters.Names);
        _filters.Match("harbor, power");
        counts = _filters.Count(World);
        Assert.Equal((5, 1, 1), (counts.Shown, counts.ByTitle, counts.Unlisted));
        Assert.Equal("no undefined stations · no titles with harbor, power", _filters.Words);
        _filters.Match("");
        _filters.HasUnlisted = true;
        Assert.False(_filters.IsOn);
        Assert.Equal(World.Count, _filters.Filter(World).Count);
    }

    [Fact]
    public void The_first_language_leaves_undefined_stations_out_and_the_last_puts_them_back()
    {
        _filters.Set("French", true);
        Assert.False(_filters.HasUnlisted);
        Assert.Equal("Radio Lumen, Jazz Nord", Left);
        _filters.HasUnlisted = true;
        _filters.Set("English", true); // another language keeps the choice
        Assert.True(_filters.HasUnlisted);
        Assert.Equal(World.Count, _filters.Filter(World).Count);
        _filters.Set("English", false);
        Assert.Equal("Radio Lumen, Jazz Nord, Quiet Strings, Harbor Jazz", Left);
        _filters.HasUnlisted = false;
        _filters.Set("French", false);
        Assert.True(_filters.HasUnlisted);
        Assert.False(_filters.IsOn);
        // Left out before the first language: the same after the last
        _filters.HasUnlisted = false;
        _filters.Set("French", true);
        _filters.ClearLanguages();
        Assert.True(_filters.HasUnlisted);
        Assert.Empty(_set.Languages!);
    }

    [Fact]
    public void A_ticked_one_without_stations_can_still_be_unticked()
    {
        _filters.Set("Welsh", true);
        _filters.SetCountry("ZZ", true);
        var counts = _filters.Count(World);
        Assert.Contains(counts.Languages, l => l is { Name: "Welsh", Count: 0, IsChosen: true });
        Assert.Contains(counts.Countries, c => c is { Id: "ZZ", Count: 0, IsChosen: true });
    }

    [Fact]
    public void Long_lists_and_keywords_are_cut_short()
    {
        foreach (var code in new[] { "US", "CA", "FR", "AT" }) _filters.SetCountry(code, true);
        _filters.Match("power,  hitz,\nnews,102,95.6,disco,country,gospel,talk,sports");
        Assert.Equal("no titles with power, hitz, news,102,95.6,disco,count… · Austria, Canada, France and 1 more", _filters.Words);
        Assert.Equal("Title filter · 4 countries", _filters.Text);
    }

    [Fact]
    public void A_copy_is_a_set_of_its_own()
    {
        _filters.HasUnlisted = false;
        Assert.True(_set.Copy().UnlistedOut);
        _filters.Set("English", true);
        _filters.SetCountry("CA", true);
        _filters.Match("news");
        var copy = _set.Copy();
        _filters.ClearLanguages();
        _filters.ClearCountries();
        _filters.Match("");
        Assert.Equal(("English", "CA", "news", true), (copy.Languages!.Single(), copy.Countries!.Single(), copy.Title, copy.TitleOn));
    }
}
