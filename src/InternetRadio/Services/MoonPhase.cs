namespace InternetRadio.Services;

/// <summary>
/// The moon's phase, worked out from the date (Meeus, Astronomical Algorithms, ch. 47: the moon's largest terms, good to
/// a few minutes). Nothing is looked up.
/// </summary>
/// <param name="Name">"New moon", "Waxing crescent", "First quarter", "Waxing gibbous", "Full moon", and so on.</param>
/// <param name="Lit">How much of the moon's face is lit, from 0 to 1.</param>
/// <param name="Waxing">It's growing: its right side is lit, seen from the northern hemisphere.</param>
public sealed record MoonPhase(string Name, double Lit, bool Waxing)
{
    private static readonly string[] Quarters = { "New moon", "First quarter", "Full moon", "Last quarter" };
    private static readonly string[] Between = { "Waxing crescent", "Waxing gibbous", "Waning gibbous", "Waning crescent" };

    /// <summary>The phase at a time. A new, half or full moon has its name for the whole day it falls on, as on calendars.</summary>
    public static MoonPhase At(DateTimeOffset time)
    {
        double angle = Angle(time.UtcDateTime);
        var midnight = new DateTimeOffset(time.Date, time.Offset);
        int before = (int)(Angle(midnight.UtcDateTime) / 90), after = (int)(Angle(midnight.AddDays(1).UtcDateTime) / 90);
        string name = before != after ? Quarters[after] : Between[(int)(angle / 90)];
        return new MoonPhase(name, (1 - Math.Cos(angle * Math.PI / 180)) / 2, angle < 180);
    }

    /// <summary>How full it is, in whole percent: 100 only on the day of the full moon, 0 only on the day of the new moon.</summary>
    public int Percent => Name == Quarters[2] ? 100 : Name == Quarters[0] ? 0 : Math.Clamp((int)Math.Round(Lit * 100), 1, 99);

    /// <summary>The next full moon after a time.</summary>
    public static DateTimeOffset NextFull(DateTimeOffset time) => Next(time, 180);

    /// <summary>The next new moon after a time.</summary>
    public static DateTimeOffset NextNew(DateTimeOffset time) => Next(time, 0);

    // When the moon next comes to an angle from the sun: it gains about 12.19 degrees a day, closed in on in a few steps
    private static DateTimeOffset Next(DateTimeOffset time, double angle)
    {
        var at = time.UtcDateTime.AddDays(Wrap(angle - Angle(time.UtcDateTime)) / 12.1907);
        for (int i = 0; i < 6; i++)
        {
            double off = Wrap(angle - Angle(at) + 180) - 180;
            at = at.AddDays(off / 12.1907);
        }
        return new DateTimeOffset(at, TimeSpan.Zero).ToOffset(time.Offset);
    }

    /// <summary>How far the moon is ahead of the sun along the sky, in degrees: 0 is new, 180 full.</summary>
    private static double Angle(DateTime utc)
    {
        double t = (utc - new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc)).TotalDays / 36525;
        double d = 297.8501921 + 445267.1114034 * t - 0.0018819 * t * t;
        double sun = 357.5291092 + 35999.0502909 * t, moon = 134.9633964 + 477198.8675055 * t + 0.0087414 * t * t;
        double node = 93.2720950 + 483202.0175233 * t;
        double moonAhead = 6.288774 * Sin(moon) + 1.274027 * Sin(2 * d - moon) + 0.658314 * Sin(2 * d) + 0.213618 * Sin(2 * moon)
            - 0.185116 * Sin(sun) - 0.114332 * Sin(2 * node) + 0.058793 * Sin(2 * d - 2 * moon) + 0.057066 * Sin(2 * d - sun - moon)
            + 0.053322 * Sin(2 * d + moon) + 0.045758 * Sin(2 * d - sun) - 0.040923 * Sin(sun - moon) - 0.034720 * Sin(d)
            - 0.030383 * Sin(sun + moon) + 0.015327 * Sin(2 * d - 2 * node) - 0.012528 * Sin(moon + 2 * node)
            + 0.010980 * Sin(moon - 2 * node) + 0.010675 * Sin(4 * d - moon) + 0.010034 * Sin(3 * moon);
        double sunAhead = 1.914602 * Sin(sun) + 0.019993 * Sin(2 * sun) + 0.000289 * Sin(3 * sun);
        return Wrap(d + moonAhead - sunAhead);
    }

    private static double Sin(double degrees) => Math.Sin(degrees * Math.PI / 180);

    private static double Wrap(double degrees) => (degrees % 360 + 360) % 360;
}
