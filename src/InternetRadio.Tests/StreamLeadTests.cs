using InternetRadio.Services;
using Xunit;

namespace InternetRadio.Tests;

/// <summary>When a song is heard, after its title came. The numbers are the player's own, from test streams.</summary>
public class StreamLeadTests
{
    [Theory]
    [InlineData(312000, 310961, 2.17)]  // sent a second ahead
    [InlineData(312000, 253701, 5.67)]  // 5 seconds
    [InlineData(312000, 63111, 17.68)]  // 17 seconds
    public void As_measured(int read, int taken, double heardAfter) =>
        Assert.InRange(StreamLead.Seconds(read, taken, 0, 16000, 1.5), heardAfter - 0.15, heardAfter + 0.15);

    [Fact]
    public void Without_a_rate_it_is_the_players_own_buffer() => Assert.Equal(2.1, StreamLead.Seconds(500000, 0, 0, 0, 1.5), 3);

    [Fact]
    public void Counters_that_make_no_sense_are_kept_in_bounds()
    {
        Assert.Equal(2.1, StreamLead.Seconds(1000, 90000, 0, 16000, 1.5), 3);
        Assert.Equal(60, StreamLead.Seconds(int.MaxValue, 0, 0, 16000, 1.5), 3);
    }

    // An AAC station over 8 minutes: without the pieces' headers it would seem to run further and further ahead
    [Theory]
    [InlineData(1167526, 938703, 2799, 15500)]
    [InlineData(3584361, 3309653, 9896, 15500)]
    [InlineData(7833291, 7470293, 22342, 15625)]
    public void An_aac_station_stays_as_far_ahead(int read, int taken, int pieces, double rate) =>
        Assert.InRange(StreamLead.Seconds(read, taken, pieces, rate, 1.5), 14.8, 16.1);

    [Fact]
    public void The_players_counters_can_start_over()
    {
        int taken = int.MaxValue - 1000, read = unchecked(taken + 160000);
        Assert.Equal(12.1, StreamLead.Seconds(read, taken, 0, 16000, 1.5), 3);
    }
}
