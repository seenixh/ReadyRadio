using InternetRadio.Services;
using Xunit;

namespace InternetRadio.Tests;

/// <summary>
/// What languages a station's name can be in, and which stations the map's strict filter leaves out. The names are stations'
/// in the directory.
/// </summary>
public class NameLanguagesTests
{
    private static HashSet<string> Only(string languages) => languages.Split(',').ToHashSet();

    [Theory]
    [InlineData("Pura Palabra Radio")]
    [InlineData("La Poderosa 96.1")]
    [InlineData("LA TUYA 105 FM")]
    [InlineData("La 97 Radio")]
    [InlineData("La Grande De Chivarreto FM")]
    [InlineData("La_Romantica_99.5_Fm")]
    [InlineData("El Zol 95.3")]
    [InlineData("Radio El Fin Del Mundo")]
    [InlineData("Radio Cristo te Llama Los Angeles")]
    [InlineData("Radio unificaciòn")]
    [InlineData("Radio Jesus y Maria")]
    [InlineData("Radio Lobo 106.5")]
    [InlineData("Gualaceñita radio")]
    [InlineData("KENO ESPN Deportes 1460 AM")]
    [InlineData("I Love Bachata")]
    [InlineData("Radio Fiesta Online")]
    [InlineData("BBN Radio Spanish")]
    [InlineData("Tejanotymes.com")]
    [InlineData("Salsarengue")]
    [InlineData("LaOndaTejana.com")]
    [InlineData("TuVidaFM")]
    public void Spanish_names_go_from_English_and_stay_in_Spanish(string name)
    {
        Assert.True(NameLanguages.IsOther(name, Only("English")));
        Assert.False(NameLanguages.IsOther(name, Only("Spanish")));
        Assert.False(NameLanguages.IsOther(name, Only("English,Spanish")));
    }

    [Theory]
    [InlineData("Radio La Voix Des Pelerins", "French")]
    [InlineData("Radio Patriote Internationale Fm", "French")]
    [InlineData("Zo Kreyol FM", "Haitian Creole")]
    [InlineData("Radio em busca do espirito santo", "Portuguese")]
    [InlineData("Rádio Mil", "Portuguese")]
    [InlineData("Polskie Radio WPNA 103.1 FM", "Polish")]
    [InlineData("Narodni Radio Milvoki", "Serbian")]
    [InlineData("Freies Radio Freudenstadt", "German")]
    [InlineData("L-FM - De gezelligste zender van Brabant", "Dutch")]
    [InlineData("Dubai Radio Italia", "Italian")]
    [InlineData("Dai Phat Thanh Viet Nam", "Vietnamese")]
    [InlineData("SUARA SALIRA", "Indonesian")]
    [InlineData("BBN Radio Japanese", "Japanese")]
    [InlineData("Лучшее радио", "Russian")]
    [InlineData("HOUB Radio (حُب)", "Arabic")]
    [InlineData("רדיו כחול לבן", "Hebrew")]
    [InlineData("สบายดี เรดิโอ", "Thai")]
    public void Names_in_other_languages_go_from_English_and_stay_in_their_own(string name, string language)
    {
        Assert.True(NameLanguages.IsOther(name, Only("English")));
        Assert.False(NameLanguages.IsOther(name, Only(language)));
    }

    [Theory]
    [InlineData("98.1 KJUG")]
    [InlineData("Power FM")]
    [InlineData("102.7 KIIS FM Los Angeles")]
    [InlineData("Midnight LA Radio")]
    [InlineData("LA 405 FM")]
    [InlineData("WBRH -- 90.3 FM -- Baton Rouge, LA")]
    [InlineData("KLAQ 95.5 El Paso, TX")]
    [InlineData("KVXL-LP 101.1 \"Experience Liberty Radio\" Las Vegas, Nevada")]
    [InlineData("KHQN 1480 AM - \"Krishna Radio\" - Spanish Fork, Utah")]
    [InlineData("CJJM 99.3 \"Moose FM\" Espanola, ON")]
    [InlineData("Antenna Web Des Moines")]
    [InlineData("Santa 104 All-Christmas Hits HD3")]
    [InlineData("Ave Maria Radio - Ann Arbor, MI")]
    [InlineData("Free FM X-Mas")]
    [InlineData("97.5 Y-Country")]
    [InlineData("Jazz Con Class Radio")]
    [InlineData("El Shaddai Words FM")]
    [InlineData("SomaFM DEF CON Radio (128k AAC)")]
    [InlineData("Tropical FM Canada")]
    [InlineData("Mater Dei Radio")]
    [InlineData("In Da Streets Radio")]
    [InlineData("W.D.O.P.E Radio")]
    [InlineData("KOTA")]
    [InlineData("Salsa Music with Raul Rosales")]
    [InlineData("1st Greek Hits Radio MP3")]
    [InlineData("Chicago Greek Radio")]
    [InlineData("LaCrosse Classic Rock")]
    [InlineData("")]
    [InlineData(null)]
    public void These_stay_in_English(string? name) => Assert.False(NameLanguages.IsOther(name, Only("English")));

    [Theory]
    [InlineData("The Voice Radio")]
    [InlineData("Rock and More")]
    [InlineData("Christian Oldies")]
    [InlineData("Best of 90s")]
    public void English_names_go_from_other_languages(string name)
    {
        Assert.True(NameLanguages.IsOther(name, Only("Spanish")));
        Assert.True(NameLanguages.IsOther(name, Only("German")));
        Assert.False(NameLanguages.IsOther(name, Only("English")));
    }

    [Theory]
    [InlineData("Rádio Máxima FM", "Portuguese")]
    [InlineData("Radio Universitaria Salamanca", "Spanish")]
    [InlineData("Radio Fantastica", "Italian")]
    [InlineData("Onda Cero Lleida", "Spanish")]
    [InlineData("Nostalgie 90", "Dutch")]
    [InlineData("Hitradio Orlando", "French")]
    [InlineData("Power FM", "Greek")]
    [InlineData("Radio Energy", "Turkish")]
    public void Shared_words_and_names_the_world_over_stay(string name, string language) => Assert.False(NameLanguages.IsOther(name, Only(language)));

    /// <summary>A language misspelled in the word lists would leave out its own stations.</summary>
    [Fact]
    public void Every_language_it_tells_is_one_the_map_lists()
    {
        var unknown = NameLanguages.All.Where(l => !StationLanguages.Of(l).SequenceEqual([l]));
        Assert.Equal("", string.Join(", ", unknown));
        Assert.True(NameLanguages.All.Count() > 60);
    }
}
