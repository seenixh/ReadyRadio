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

    /// <summary>The same name, wherever its spaces are: "rock n roll" is "rocknroll", and "o connor" is "oconnor".</summary>
    public static bool Same(string key, string other) => key == other || key.Replace(" ", "") == other.Replace(" ", "");
}
