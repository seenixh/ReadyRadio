using InternetRadio.Services;
using Xunit;

namespace InternetRadio.Tests;

/// <summary>Which stations' names the world map's station match filter leaves out.</summary>
public class MatchEntriesTests
{
    private const string Example = "power,hitz,news,102,95.6";

    [Theory]
    [InlineData("Power 106 FM")]
    [InlineData("PowerHouse Radio")]
    [InlineData("100hitz - 90's Alternative")]
    [InlineData("NewsTalk 1230 AM")]
    [InlineData("102.7 KIIS FM Los Angeles")]
    [InlineData("HOT102")]
    [InlineData("KZ102.3")]
    [InlineData("Radio Berg 95.6")]
    [InlineData("95,6 Radio Nord")]
    public void These_match_the_example(string name) => Assert.True(new MatchEntries(Example).Matches(name));

    [Theory]
    [InlineData("WHCR 1029")]
    [InlineData("RFI 1021 FM")]
    [InlineData("88.102 Somewhere")]
    [InlineData("Classic Rock 95.5")]
    [InlineData("Radio 195.6")]
    [InlineData("Radio 95.65")]
    [InlineData("Jazz Radio")]
    [InlineData("")]
    [InlineData(null)]
    public void These_do_not(string? name) => Assert.False(new MatchEntries(Example).Matches(name));

    [Theory]
    [InlineData("musica", "Rádio Música FM", true)] // accents, both ways
    [InlineData("música", "RADIO MUSICA", true)]
    [InlineData("ŁÓDŹ", "Radio Lodz", true)]
    [InlineData("радио", "РАДИО Маяк", true)]
    [InlineData("라디오", "KBS 라디오", true)]
    [InlineData("la poderosa", "La_Poderosa  96.1", true)] // the space can be any
    [InlineData("rock'n'roll", "Rock’n’Roll Radio", true)]
    [InlineData("95.5", "Radio FM 95.50 MHz", true)]
    [InlineData("95.5", "95.505", false)]
    [InlineData("5", "Classic Rock 95.5", false)]
    [InlineData("5", "Radio 5 Live", true)]
    [InlineData("r&b", "Smooth R&B 105.7", true)]
    [InlineData("80s", "1980s Radio", false)]
    [InlineData("80s", "All80s", true)]
    public void As_they_are_written(string entry, string name, bool matches) => Assert.Equal(matches, new MatchEntries(entry).Matches(name));

    [Theory]
    [InlineData("rap", "Mix 99.9 Grand Rapids", true)]
    [InlineData("\"rap\"", "Mix 99.9 Grand Rapids", false)]
    [InlineData("\"rap\"", "Best of Rap-FM", true)]
    [InlineData("“rap”", "Rapstation", false)] // as some keyboards type them
    [InlineData("\"am\"", "Radio Islam", false)]
    [InlineData("\"am\"", "NewsTalk 1230 AM", true)]
    [InlineData("\"am", "Radio Islam", false)] // while it's being typed
    [InlineData("\"new york\"", "New Yorkers Radio", false)]
    [InlineData("\"102\"", "102.7 KIIS", false)]
    [InlineData("\"102\"", "HOT102", false)]
    [InlineData("\"102\"", "Antenne 102", true)]
    [InlineData("\"95.5\"", "95.5 KLOS", true)]
    public void Quotes_ask_for_a_whole_word(string entry, string name, bool matches) => Assert.Equal(matches, new MatchEntries(entry).Matches(name));

    [Theory]
    [InlineData(null, 0)]
    [InlineData("", 0)]
    [InlineData(" , ,, \"\" ", 0)]
    [InlineData("power", 1)]
    [InlineData("power, Power ,POWER", 1)]
    [InlineData("rap,\"rap\"", 2)]
    [InlineData(Example, 5)]
    [InlineData("news; talk\nsport", 3)]
    public void Entries_are_counted_once(string? text, int count) => Assert.Equal(count, new MatchEntries(text).Count);

    [Fact]
    public void With_no_entries_nothing_matches() => Assert.False(new MatchEntries(" , ").Matches("Any Radio"));
}
