namespace InternetRadio.Services;

/// <summary>The scale stations are rated on: up to three stars, in quarter stars.</summary>
public static class StarScale
{
    public const int Most = 3;

    /// <summary>The smallest part of a star.</summary>
    public const double Step = 0.25;

    /// <summary>What ratings were out of before Ready Radio 1.9.8, and are in a file that doesn't say.</summary>
    public const int Before = 5;

    /// <summary>A rating rounded to the nearest quarter star, from none to three.</summary>
    public static double Snap(double stars) =>
        double.IsNaN(stars) ? 0 : Math.Clamp(Math.Round(stars / Step, MidpointRounding.AwayFromZero) * Step, 0, Most);

    /// <summary>
    /// A rating given out of another number of stars, out of three. Whole stars stay whole (out of five: 5 is 3, 4 and 3
    /// are 2, 2 and 1 are 1), and a rating never becomes none.
    /// </summary>
    public static double From(double stars, int outOf)
    {
        if (double.IsNaN(stars) || stars <= 0) return 0;
        if (outOf == Most || outOf <= 0) return Snap(stars);
        double scaled = stars * Most / outOf;
        return stars == Math.Floor(stars)
            ? Math.Clamp(Math.Round(scaled, MidpointRounding.AwayFromZero), 1, Most)
            : Math.Max(Step, Snap(scaled));
    }

    /// <summary>"1 star and up", "2 stars and up", "3 stars only": what a least number of stars lets through.</summary>
    public static string AtLeast(int stars) => stars >= Most ? $"{Most} stars only" : stars == 1 ? "1 star and up" : $"{stars} stars and up";
}
