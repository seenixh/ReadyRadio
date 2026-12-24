using InternetRadio.Services;
using Xunit;

namespace InternetRadio.Tests;

/// <summary>What the random key's tooltip says it picks from, and which stations a choice of languages takes.</summary>
public class RandomWordsTests
{
    private const string NotListed = StationLanguages.NotListed;

    private static string[] Each(string names) => names.Split(',', StringSplitOptions.RemoveEmptyEntries);

    [Theory]
    [InlineData("", "Worldwide stations")]
    [InlineData("Canada", "Canada")]
    [InlineData("France,Canada", "Canada and France")]
    [InlineData("Japan,France,Canada", "Canada, France and Japan")]
    [InlineData("Japan,France,Canada,Spain,Peru", "Canada, France, Japan and 2 more")]
    public void The_world_by_country(string countries, string words) =>
        Assert.Equal(words, RandomWords.From(world: true, 0, Each(countries), []));

    [Theory]
    [InlineData(0, "", "Saved stations (any)")]
    [InlineData(1, "", "Saved stations (1 star and up)")]
    [InlineData(3, "", "Saved stations (3 stars only)")]
    [InlineData(2, "France,Canada", "Saved stations (2 stars and up) in Canada and France")]
    public void Saved_stations(int stars, string countries, string words) =>
        Assert.Equal(words, RandomWords.From(world: false, stars, Each(countries), []));

    [Fact]
    public void Saved_stations_are_never_filtered() =>
        Assert.Equal("Saved stations (any)", RandomWords.From(world: false, 0, [], ["Spanish"], matching: true));

    [Theory]
    [InlineData("", "", "Worldwide stations, match filter on")]
    [InlineData("", "English", "Worldwide stations in English, match filter on")]
    [InlineData("Canada", "English", "Canada (English), match filter on")]
    public void The_world_with_the_match_filter(string countries, string languages, string words) =>
        Assert.Equal(words, RandomWords.From(world: true, 0, Each(countries), Each(languages), matching: true));

    [Theory]
    [InlineData("", false, "Worldwide stations with a language listed")]
    [InlineData("Canada", false, "Canada (with a language listed)")]
    [InlineData("", true, "Worldwide stations with a language listed, match filter on")]
    public void The_world_without_the_stations_that_name_no_language(string countries, bool matching, string words) =>
        Assert.Equal(words, RandomWords.From(world: true, 0, Each(countries), [], matching, listed: true));

    [Theory]
    [InlineData("", "Spanish", "Worldwide stations in Spanish")]
    [InlineData("", "Spanish,French", "Worldwide stations in French and Spanish")]
    [InlineData("", "Spanish,French,Greek,Welsh", "Worldwide stations in French, Greek, Spanish and 1 more")]
    [InlineData("", NotListed, "Worldwide stations with no language listed")]
    [InlineData("", "Spanish," + NotListed, "Worldwide stations in Spanish or with no language listed")]
    [InlineData("Canada", "Spanish", "Canada (Spanish)")]
    [InlineData("France,Canada", "Spanish,French", "Canada and France (French and Spanish)")]
    [InlineData("Canada", NotListed, "Canada (no language listed)")]
    [InlineData("Canada", "Spanish," + NotListed, "Canada (Spanish or no language listed)")]
    [InlineData("", "", "Worldwide stations")]
    public void The_world_in_some_languages(string countries, string languages, string words) =>
        Assert.Equal(words, RandomWords.From(world: true, 0, Each(countries), Each(languages)));

    [Theory]
    [InlineData("español mexico", "Spanish", true)]
    [InlineData("english,spanish", "Spanish", true)]
    [InlineData("english", "Spanish", false)]
    [InlineData("english", "Spanish,English", true)]
    [InlineData("", "Spanish", false)]
    [InlineData(null, NotListed, true)]
    [InlineData("english", NotListed, false)]
    [InlineData("", "Spanish," + NotListed, true)]
    public void A_station_fits_the_languages_chosen(string? listed, string chosen, bool fits) =>
        Assert.Equal(fits, StationLanguages.Fits(StationLanguages.Of(listed), Each(chosen).ToHashSet()));
}
