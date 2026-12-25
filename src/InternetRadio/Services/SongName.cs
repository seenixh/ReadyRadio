using System.Text.RegularExpressions;

namespace InternetRadio.Services;

/// <summary>
/// Compares a song's title or artist as a station writes it with how the lyrics and cover services do. Both come as
/// <see cref="AlbumArtService.Normalize"/> leaves them: lower case, with a space for an apostrophe or other punctuation.
/// </summary>
public static class SongName
{
    // What an apostrophe leaves behind: "snoopy s", "don t", "we re"
    private static readonly Regex Ending = new(@"(?<=\p{L}) (?=(s|t|d|m|re|ve|ll)\b)", RegexOptions.CultureInvariant);

    /// <summary>
    /// What a name is compared by. Stations leave apostrophes out ("Snoopys Christmas" is "Snoopy's Christmas"), and
    /// numbers come in digits or in words ("The 12 Days of Christmas" is "The Twelve Days of Christmas").
    /// </summary>
    public static string Key(string normalized) => NumberWords.ToDigits(Ending.Replace(normalized, ""));

    private static readonly Regex Brackets = new(@"[\(\[]([^\(\)\[\]]*)[\)\]]", RegexOptions.CultureInvariant);

    /// <summary>
    /// The ways a title with brackets can be written without them, itself first. What's in brackets is left out when
    /// songs are compared, since it's mostly the version ("(2011 Remaster)"); but it can be part of the name too:
    /// "Happy Xmas (War Is Over)" is sent as "Happy Xmas War Is Over". So each one is opened, and kept, in turn.
    /// </summary>
    public static IReadOnlyList<string> Unbracketed(string title)
    {
        var all = new List<string> { title };
        foreach (var bracket in Brackets.Matches(title).Take(3).Reverse())
            all.AddRange(all.Select(t => $"{t[..bracket.Index]} {bracket.Groups[1].Value} {t[(bracket.Index + bracket.Length)..]}").ToList());
        return all;
    }

    /// <summary>The same name, wherever its spaces are: "rock n roll" is "rocknroll", and "o connor" is "oconnor".</summary>
    public static bool Same(string key, string other) => key == other || key.Replace(" ", "") == other.Replace(" ", "");
}
