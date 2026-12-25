using InternetRadio.Services;
using Xunit;

namespace InternetRadio.Tests;

/// <summary>A station's way of writing a song and the lyrics service's are the same song.</summary>
public class SongNameTests
{
    private static bool Same(string station, string found) => SongName.Same(SongName.Key(station), SongName.Key(found));

    [Theory]
    [InlineData("snoopys christmas", "snoopy s christmas")]
    [InlineData("dont go breaking my heart", "don t go breaking my heart")]
    [InlineData("its the most wonderful time of the year", "it s the most wonderful time of the year")]
    [InlineData("were not gonna take it", "we re not gonna take it")]
    [InlineData("ill be home for christmas", "i ll be home for christmas")]
    [InlineData("no ones gonna love you", "no one s gonna love you")]
    [InlineData("rocknroll", "rock n roll")]
    [InlineData("sinead oconnor", "sinead o connor")]
    [InlineData("12 days of christmas", "twelve days of christmas")]
    [InlineData("vitamin d", "vitamin d")]
    public void These_are_the_same(string station, string found) => Assert.True(Same(station, found));

    [Theory]
    [InlineData("snoopys christmas", "story of snoopy s christmas")]
    [InlineData("happy holiday", "happy holiday the holiday season")]
    [InlineData("12 days of christmas", "eleven days of christmas")]
    [InlineData("white christmas", "blue christmas")]
    public void These_are_not(string station, string found) => Assert.False(Same(station, found));

    [Fact]
    public void A_title_cut_short_can_have_its_apostrophe_left_out_too() =>
        Assert.Equal(3, CutTitle.WordsMore(SongName.Key("its the most wonderful ti"), SongName.Key("it s the most wonderful time of the year")));

    [Theory]
    [InlineData("Happy Xmas (War Is Over)", "Happy Xmas  War Is Over ")]
    [InlineData("Happy Xmas (War Is Over) [Ultimate Mix]", "Happy Xmas  War Is Over  [Ultimate Mix]")]
    [InlineData("(Just Like) Starting Over", " Just Like  Starting Over")]
    public void A_title_can_be_sent_without_its_brackets(string title, string written) => Assert.Contains(written, SongName.Unbracketed(title));

    [Fact]
    public void Every_bracket_is_opened_and_kept_in_turn()
    {
        Assert.Equal(["White Christmas"], SongName.Unbracketed("White Christmas"));
        Assert.Equal(["A (b) [c]", "A (b)  c ", "A  b  [c]", "A  b   c "], SongName.Unbracketed("A (b) [c]"));
        Assert.Equal(["Christmas (Baby Please"], SongName.Unbracketed("Christmas (Baby Please"));
    }
}
