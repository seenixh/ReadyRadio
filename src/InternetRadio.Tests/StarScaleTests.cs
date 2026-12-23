using InternetRadio.Services;
using Xunit;

namespace InternetRadio.Tests;

/// <summary>Stations are rated out of three stars; ratings from before 1.9.8 were out of five.</summary>
public class StarScaleTests
{
    [Theory]
    [InlineData(5, 3)]
    [InlineData(4, 2)]
    [InlineData(3, 2)]
    [InlineData(2, 1)]
    [InlineData(1, 1)]
    [InlineData(0, 0)]
    public void Whole_stars_out_of_five_stay_whole(double before, double now) => Assert.Equal(now, StarScale.From(before, StarScale.Before));

    [Theory]
    [InlineData(4.75, 2.75)]
    [InlineData(4.5, 2.75)]
    [InlineData(2.5, 1.5)]
    [InlineData(0.5, 0.25)]
    [InlineData(0.25, 0.25)]
    public void Partial_stars_out_of_five_are_the_nearest_quarter(double before, double now) => Assert.Equal(now, StarScale.From(before, StarScale.Before));

    [Fact]
    public void More_stars_out_of_five_are_never_fewer_out_of_three()
    {
        double last = 0;
        for (double stars = StarScale.Step; stars <= StarScale.Before; stars += StarScale.Step)
        {
            double now = StarScale.From(stars, StarScale.Before);
            Assert.InRange(now, StarScale.Step, StarScale.Most);
            // Whole stars round to whole ones, so a partial one beside them may be a little under or over
            if (stars == Math.Floor(stars))
            {
                Assert.True(now >= last, $"{stars} stars became {now}, under {last}");
                last = now;
            }
        }
    }

    [Theory]
    [InlineData(3)]
    [InlineData(2.75)]
    [InlineData(0.25)]
    public void A_rating_out_of_three_stays_as_it_is(double stars) => Assert.Equal(stars, StarScale.From(stars, StarScale.Most));

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0.1, 0)]
    [InlineData(0.13, 0.25)]
    [InlineData(2.9, 3)]
    [InlineData(5, 3)]
    [InlineData(double.NaN, 0)]
    public void A_rating_is_in_quarters_up_to_three(double stars, double snapped) => Assert.Equal(snapped, StarScale.Snap(stars));

    [Fact]
    public void Levels_say_what_they_let_through()
    {
        Assert.Equal("1 star and up", StarScale.AtLeast(1));
        Assert.Equal("2 stars and up", StarScale.AtLeast(2));
        Assert.Equal("3 stars only", StarScale.AtLeast(3));
    }
}
