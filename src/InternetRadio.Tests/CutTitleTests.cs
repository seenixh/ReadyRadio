using InternetRadio.Services;
using Xunit;

namespace InternetRadio.Tests;

/// <summary>Titles a station cut short, for finding their lyrics.</summary>
public class CutTitleTests
{
    [Theory]
    [InlineData("Happy Holiday/The Holiday...", "Happy Holiday/The Holiday")]
    [InlineData("Happy Holiday/The Holiday…", "Happy Holiday/The Holiday")]
    [InlineData("Happy Holiday/The Holid ... ", "Happy Holiday/The Holid")]
    [InlineData("It's the Most Wonderful Ti..", "It's the Most Wonderful Ti")]
    public void One_that_ends_in_dots_goes_on(string title, string text) => Assert.Equal(new CutTitle(text, true), CutTitle.Of(title));

    [Theory]
    [InlineData("Let It Snow (feat. Some...", "Let It Snow")]
    [InlineData("White Christmas [Remas…", "White Christmas")]
    public void Cut_in_a_bracket_the_name_is_whole(string title, string text) => Assert.Equal(new CutTitle(text, false), CutTitle.Of(title));

    [Theory]
    [InlineData("Happy Holiday/The Holiday Season")]
    [InlineData("...Baby One More Time")]
    [InlineData("Mr. Blue Sky")]
    [InlineData("S.O.S.")]
    [InlineData("...")]
    [InlineData("")]
    public void Any_other_is_whole(string title) => Assert.Null(CutTitle.Of(title));

    [Theory]
    [InlineData("Happy Holiday/The Holid", "Happy Holiday/The")]
    [InlineData("Happy Holiday/The", "Happy Holiday")]
    [InlineData("Let It Snow / Win", "Let It Snow")]
    [InlineData("Supercalifrag", null)]
    public void Searched_for_without_the_word_that_may_be_cut(string text, string? rest) =>
        Assert.Equal(rest, new CutTitle(text, true).WithoutLastWord());

    [Theory]
    [InlineData("happy holiday the holiday", "happy holiday the holiday season", 1)]
    [InlineData("happy holiday the holid", "happy holiday the holiday season", 1)]
    [InlineData("happy holiday the holiday", "happy holiday the holiday", 0)]
    [InlineData("happy holiday the holiday", "happy holiday", null)]
    [InlineData("happy holiday the holiday", "the holiday season", null)]
    [InlineData("supercalifrag", "supercalifragilisticexpialidocious", 0)]
    [InlineData("happy", "happy together", null)] // too little to go by
    public void What_it_can_be(string cut, string found, int? more) => Assert.Equal(more, CutTitle.WordsMore(cut, found));
}
