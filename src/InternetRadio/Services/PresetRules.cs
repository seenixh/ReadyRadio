namespace InternetRadio.Services;

/// <summary>
/// The rules of the radio's presets that need nothing else from the app: how many the LCD shows, moving a station from
/// one to another, and typing a preset's number on the keyboard.
/// </summary>
public static class PresetRules
{
    /// <summary>All the presets there can be.</summary>
    public const int Most = 50;
    /// <summary>The numbers in a row of the LCD: its presets are added a row at a time.</summary>
    public const int LcdRow = 10;
    /// <summary>How many presets the LCD shows until you choose.</summary>
    public const int LcdDefault = 20;

    /// <summary>The numbers of presets the LCD can show: 10, 20, 30, 40 or 50.</summary>
    public static IReadOnlyList<int> LcdCounts { get; } = Enumerable.Range(1, Most / LcdRow).Select(rows => rows * LcdRow).ToArray();

    /// <summary>A number of presets the LCD can show: whole rows, from one to five.</summary>
    public static int FitLcd(int count) => Math.Clamp((count + LcdRow / 2) / LcdRow * LcdRow, LcdRow, Most);

    /// <summary>
    /// Puts a station on a preset, wherever it is now. One that comes from another preset trades places with the station
    /// it finds there; one that was on none takes the other's place. Empty presets hold null.
    /// </summary>
    /// <returns>The station that lost its preset, or null when none did.</returns>
    public static string? Move(List<string?> presets, string station, int number)
    {
        if (number is < 1 or > Most) return null;
        while (presets.Count < Most) presets.Add(null);
        string? there = presets[number - 1];
        if (there == station) return null;
        int from = presets.IndexOf(station);
        if (from >= 0) presets[from] = there;
        presets[number - 1] = station;
        return from >= 0 ? null : there;
    }
}

/// <summary>
/// A preset's number typed on the keyboard, a digit at a time: 2 then 3 is preset 23. A digit that no longer number
/// starts with is taken at once; one that could go on waits for the next (the radio takes it when none comes).
/// </summary>
public sealed class PresetTyping
{
    private int _typed;

    /// <summary>The digit that waits for another; 0 when none does.</summary>
    public int Typed => _typed;

    /// <summary>A digit typed, with this many presets on the radio. Returns the preset to press, or 0 while it waits (or for no preset).</summary>
    public int Type(int digit, int count)
    {
        if (digit is < 0 or > 9) return 0;
        int number = _typed * 10 + digit;
        if (_typed > 0 && number > count) number = digit; // 2 then 5 with 20 presets: the 5 starts over
        _typed = 0;
        if (number == 0 || number > count) return 0;
        if (number < 10 && number * 10 <= count && number == digit)
        {
            _typed = number;
            return 0;
        }
        return number;
    }

    /// <summary>No more digits: the preset typed so far, or 0 for none.</summary>
    public int Finish()
    {
        int number = _typed;
        _typed = 0;
        return number;
    }

    public void Cancel() => _typed = 0;
}
