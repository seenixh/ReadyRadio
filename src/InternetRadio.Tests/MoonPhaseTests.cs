using InternetRadio.Services;
using Xunit;

namespace InternetRadio.Tests;

/// <summary>The moon's phase against the US Naval Observatory's published times (UTC).</summary>
public class MoonPhaseTests
{
    private static DateTimeOffset Utc(string time) => DateTimeOffset.Parse(time + "Z", System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("2025-03-14T06:55")]
    [InlineData("2025-09-07T18:09")]
    [InlineData("2026-03-03T11:38")]
    [InlineData("2026-08-28T04:18")]
    [InlineData("2026-12-24T01:28")]
    public void Full_moons_come_when_published(string published)
    {
        var at = Utc(published);
        Assert.InRange((MoonPhase.NextFull(at.AddDays(-9)) - at).TotalMinutes, -10, 10);
        Assert.InRange(MoonPhase.At(at).Lit, 0.995, 1);
    }

    [Theory]
    [InlineData("2024-04-08T18:21")]
    [InlineData("2025-01-29T12:36")]
    [InlineData("2026-02-17T12:01")]
    [InlineData("2026-08-12T17:37")]
    [InlineData("2027-08-02T10:05")]
    public void New_moons_come_when_published(string published)
    {
        var at = Utc(published);
        Assert.InRange((MoonPhase.NextNew(at.AddDays(-9)) - at).TotalMinutes, -10, 10);
        Assert.InRange(MoonPhase.At(at).Lit, 0, 0.005);
    }

    [Theory]
    [InlineData("2026-12-24T01:28", 100)]
    [InlineData("2026-12-23T12:00", 99)]
    [InlineData("2026-08-12T17:37", 0)]
    [InlineData("2026-08-13T18:00", 1)]
    public void The_percentage_is_100_only_when_full(string time, int percent) =>
        Assert.Equal(percent, MoonPhase.At(Utc(time)).Percent);

    [Theory]
    [InlineData("2025-01-02T12:00", "Waxing crescent", true)]
    [InlineData("2025-01-06T12:00", "First quarter", true)]
    [InlineData("2025-01-10T12:00", "Waxing gibbous", true)]
    [InlineData("2025-01-13T12:00", "Full moon", true)]
    [InlineData("2025-01-17T12:00", "Waning gibbous", false)]
    [InlineData("2025-01-21T12:00", "Last quarter", false)]
    [InlineData("2025-01-25T12:00", "Waning crescent", false)]
    [InlineData("2025-01-29T12:00", "New moon", false)]
    public void Each_phase_has_its_name(string time, string name, bool waxing)
    {
        var phase = MoonPhase.At(Utc(time));
        Assert.Equal(name, phase.Name);
        Assert.Equal(waxing, phase.Waxing);
    }

    [Fact]
    public void The_day_is_the_local_one()
    {
        // Full at 01:28 UTC on the 24th: on the evening of the 23rd in New York
        var newYork = TimeSpan.FromHours(-5);
        Assert.Equal("Waxing gibbous", MoonPhase.At(new DateTimeOffset(2026, 12, 22, 9, 0, 0, newYork)).Name);
        Assert.Equal("Full moon", MoonPhase.At(new DateTimeOffset(2026, 12, 23, 9, 0, 0, newYork)).Name);
        Assert.Equal("Waning gibbous", MoonPhase.At(new DateTimeOffset(2026, 12, 24, 9, 0, 0, newYork)).Name);
        Assert.Equal(23, MoonPhase.NextFull(new DateTimeOffset(2026, 12, 22, 9, 0, 0, newYork)).Day);
    }
}
