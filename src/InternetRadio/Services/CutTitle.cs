using System.Text.RegularExpressions;

namespace InternetRadio.Services;

/// <summary>
/// A song title as a station sends it, which can be cut short: "Happy Holiday/The Holiday…" for "Happy Holiday/The
/// Holiday Season". One that ends in dots is; a title cut without them can't be told from a whole one.
/// </summary>
/// <param name="Text">The title without the dots, and without a bracket that was cut ("Song (feat. Som…" is "Song").</param>
/// <param name="GoesOn">The title goes on after <paramref name="Text"/>, maybe in the middle of a word.</param>
public sealed record CutTitle(string Text, bool GoesOn)
{
    private static readonly Regex Dots = new(@"\s*(\.{2,}|…)\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex OpenBracket = new(@"\s*[\(\[][^\)\]]*$", RegexOptions.CultureInvariant);

    /// <summary>What a title says, when it ends in dots; null for any other.</summary>
    public static CutTitle? Of(string title)
    {
        var dots = Dots.Match(title);
        if (dots.Index == 0 || !dots.Success) return null;
        string text = title[..dots.Index];
        // Cut in a bracket: the song's own name is whole
        var bracket = OpenBracket.Match(text);
        return bracket.Success && bracket.Index > 0 ? new CutTitle(text[..bracket.Index], false) : new CutTitle(text, true);
    }

    /// <summary>The title without its last word, which may be a part of one; null when it's the only one.</summary>
    public string? WithoutLastWord()
    {
        int end = Text.LastIndexOfAny([' ', '/', '-']);
        var rest = end > 0 ? Text[..end].TrimEnd(' ', '/', '-', '(', '[', ',', '&') : "";
        return rest.Length > 0 ? rest : null;
    }

    /// <summary>
    /// Whether a title that goes on can be the one found, and how many words the found one has more (both as songs are
    /// compared by: lower case, without punctuation). Null when it can't. One short word is too little to go by.
    /// </summary>
    public static int? WordsMore(string cut, string found)
    {
        if (!cut.Contains(' ') && cut.Length < 10) return null;
        if (!found.StartsWith(cut, StringComparison.Ordinal)) return null;
        return found.Count(c => c == ' ') - cut.Count(c => c == ' ');
    }
}
