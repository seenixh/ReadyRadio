using InternetRadio.Services;
using Xunit;

namespace InternetRadio.Tests;

/// <summary>The lyrics are searched for with a title's numbers in digits and in words.</summary>
public class NumberWordsTests
{
    [Theory]
    [InlineData("The 12 days of Christmas", "The twelve days of Christmas")]
    [InlineData("50 Ways to Leave Your Lover", "fifty Ways to Leave Your Lover")]
    [InlineData("99 Luftballons", "ninety nine Luftballons")]
    [InlineData("100 Years", "one hundred Years")]
    [InlineData("9 to 5", "nine to five")]
    [InlineData("4th of July", "fourth of July")]
    [InlineData("21st Century Schizoid Man", "twenty first Century Schizoid Man")]
    public void A_title_with_digits_is_also_tried_in_words(string title, string other) =>
        Assert.Equal([other], NumberWords.Others(title));

    [Theory]
    [InlineData("The Twelve Days of Christmas", "The 12 Days of Christmas")]
    [InlineData("Twenty-One Guns", "21 Guns")]
    [InlineData("Twenty One Guns", "21 Guns")]
    [InlineData("Seven Nation Army", "7 Nation Army")]
    [InlineData("Another One Bites the Dust", "Another 1 Bites the Dust")]
    [InlineData("One Hundred Ways", "100 Ways")]
    [InlineData("December Twelfth", "December 12th")]
    [InlineData("The Twentieth", "The 20th")]
    public void And_the_other_way_around(string title, string other) => Assert.Equal([other], NumberWords.Others(title));

    [Fact]
    public void One_with_both_is_tried_all_one_way_and_all_the_other() =>
        Assert.Equal(["two Become One", "2 Become 1"], NumberWords.Others("2 Become One"));

    [Theory]
    [InlineData("Silent Night")]
    [InlineData("Someone Often Attends")] // "one" and "ten" inside words
    [InlineData("1999")]
    [InlineData("867-5309")]
    [InlineData("9:30")]
    [InlineData("'74-'75")]
    [InlineData("1,000 Years")]
    [InlineData("$20 Bill")]
    [InlineData("U2")]
    [InlineData("Two Hundred Miles")]
    [InlineData("")]
    public void These_are_left_as_they_are(string title) => Assert.Empty(NumberWords.Others(title));

    [Theory]
    [InlineData("12 days of christmas", "twelve days of christmas")]
    [InlineData("twenty 1 guns", "20 1 guns")]
    [InlineData("4th of july", "fourth of july")]
    public void The_same_title_either_way(string one, string two) => Assert.Equal(NumberWords.ToDigits(one), NumberWords.ToDigits(two));

    [Fact]
    public void Another_number_is_another_title() =>
        Assert.NotEqual(NumberWords.ToDigits("12 days of christmas"), NumberWords.ToDigits("eleven days of christmas"));

    [Fact]
    public void Every_number_goes_there_and_back()
    {
        for (int n = 0; n <= 100; n++) Assert.Equal($"{n} songs", NumberWords.ToDigits(NumberWords.ToWords($"{n} songs")));
    }
}
