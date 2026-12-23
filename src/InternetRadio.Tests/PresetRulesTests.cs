using InternetRadio.Services;
using Xunit;

namespace InternetRadio.Tests;

/// <summary>The radio's presets: how many its LCD shows, moving a station between them, and typing a number.</summary>
public class PresetRulesTests
{
    [Fact]
    public void The_LCD_shows_ten_to_fifty_presets_in_whole_rows() =>
        Assert.Equal([10, 20, 30, 40, 50], PresetRules.LcdCounts);

    [Theory]
    [InlineData(20, 20)]
    [InlineData(0, 10)]
    [InlineData(-30, 10)]
    [InlineData(24, 20)]
    [InlineData(25, 30)]
    [InlineData(50, 50)]
    [InlineData(1000, 50)]
    public void A_number_of_presets_from_the_settings_file_fits_the_LCD(int saved, int shown) =>
        Assert.Equal(shown, PresetRules.FitLcd(saved));

    [Fact]
    public void A_station_moves_to_an_empty_preset_and_leaves_its_own_empty()
    {
        var presets = new List<string?> { "a", "b", null };
        Assert.Null(PresetRules.Move(presets, "a", 3));
        Assert.Equal([null, "b", "a"], presets.Take(3));
    }

    [Fact]
    public void A_station_trades_places_with_the_one_on_the_preset_it_moves_to()
    {
        var presets = new List<string?> { "a", "b", "c" };
        Assert.Null(PresetRules.Move(presets, "a", 3));
        Assert.Equal(["c", "b", "a"], presets.Take(3));
    }

    [Fact]
    public void A_station_on_no_preset_takes_the_place_of_the_one_there()
    {
        var presets = new List<string?> { "a", "b" };
        Assert.Equal("b", PresetRules.Move(presets, "new", 2));
        Assert.Equal(["a", "new"], presets.Take(2));
        Assert.DoesNotContain("b", presets);
    }

    [Fact]
    public void Presets_saved_by_an_older_version_grow_to_hold_the_last_one()
    {
        var presets = new List<string?> { "a", null, null, null, null, null };
        Assert.Null(PresetRules.Move(presets, "a", 50));
        Assert.Equal(PresetRules.Most, presets.Count);
        Assert.Null(presets[0]);
        Assert.Equal("a", presets[49]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(51)]
    public void Moving_a_station_to_its_own_preset_or_to_none_changes_nothing(int number)
    {
        var presets = new List<string?> { "a", "b" };
        Assert.Null(PresetRules.Move(presets, "a", number));
        Assert.Equal(["a", "b"], presets.Take(2));
    }

    // Digits typed one after another; what each gives, 0 while it waits (or for no preset)
    [Theory]
    [InlineData(50, "23", "0,23")]
    [InlineData(50, "50", "0,50")]
    [InlineData(50, "51", "0,0")]      // no 51: the 1 starts over, and waits
    [InlineData(50, "7", "7")]         // nothing longer starts with 7
    [InlineData(20, "7", "7")]
    [InlineData(20, "3", "3")]
    [InlineData(20, "20", "0,20")]
    [InlineData(20, "25", "0,5")]      // no 25: the 5 starts over
    [InlineData(20, "110", "0,11,0")]  // 11, then a 0 that's no preset
    [InlineData(10, "10", "0,10")]
    [InlineData(10, "2", "2")]
    [InlineData(20, "0", "0")]
    public void A_preset_is_typed_a_digit_at_a_time(int count, string digits, string pressed)
    {
        var typing = new PresetTyping();
        Assert.Equal(pressed, string.Join(",", digits.Select(d => typing.Type(d - '0', count))));
    }

    [Fact]
    public void A_digit_that_waited_is_the_preset_when_no_other_comes()
    {
        var typing = new PresetTyping();
        Assert.Equal(0, typing.Type(2, 30));
        Assert.Equal(2, typing.Typed);
        Assert.Equal(2, typing.Finish());
        Assert.Equal(0, typing.Typed);
        Assert.Equal(0, typing.Finish());
    }

    [Fact]
    public void Typing_can_be_given_up()
    {
        var typing = new PresetTyping();
        typing.Type(2, 30);
        typing.Cancel();
        Assert.Equal(0, typing.Finish());
        Assert.Equal(0, typing.Type(3, 30)); // a new number, not 23
    }
}
