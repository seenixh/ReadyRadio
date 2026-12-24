using System.Text;

namespace InternetRadio.Services;

/// <summary>
/// The entries of the world map's station title filter, "power,hitz,news,102,95.6", and which stations' names have one of
/// them. An entry can be anywhere in the name, whatever its capitals and accents: "news" is in "NewsTalk 1230". One in
/// quotes has to be a whole word: "rap" in quotes isn't in "Grand Rapids". Numbers are whole ones: "102" is in "HOT102" and
/// "102.7 KIIS", but not in "1029".
/// </summary>
public sealed class MatchEntries
{
    private static readonly char[] Separators = [',', ';', '\n', '\r', '，', '、', '،'];
    private static readonly char[] Quotes = ['"', '“', '”', '„', '‟', '«', '»'];

    private readonly (string Text, bool Whole)[] _entries;

    public MatchEntries(string? text)
    {
        var entries = new List<(string, bool)>();
        foreach (var part in (text ?? "").Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string bare = part.Trim(Quotes);
            var entry = (Plain(bare), bare.Length < part.Length);
            if (entry.Item1.Length > 0 && !entries.Contains(entry)) entries.Add(entry);
        }
        _entries = entries.ToArray();
    }

    /// <summary>How many different entries there are.</summary>
    public int Count => _entries.Length;

    /// <summary>The name has one of the entries.</summary>
    public bool Matches(string? name)
    {
        if (_entries.Length == 0 || string.IsNullOrWhiteSpace(name)) return false;
        string plain = Plain(name);
        foreach (var (text, whole) in _entries)
            for (int at = plain.IndexOf(text, StringComparison.Ordinal); at >= 0; at = plain.IndexOf(text, at + 1, StringComparison.Ordinal))
                if (Stands(plain, at, text, whole)) return true;
        return false;
    }

    // The entry is there by itself, as far as it has to be
    private static bool Stands(string name, int at, string text, bool whole)
    {
        int end = at + text.Length;
        if (whole && (at > 0 && char.IsLetterOrDigit(name[at - 1]) || end < name.Length && char.IsLetterOrDigit(name[end]))) return false;
        // Not a piece of a number: "102" in "1029", or "5" in "95.5"
        if (char.IsAsciiDigit(text[0]) && at > 0 && (char.IsAsciiDigit(name[at - 1]) || name[at - 1] == '.' && at > 1 && char.IsAsciiDigit(name[at - 2])))
            return false;
        if (!char.IsAsciiDigit(text[^1])) return true;
        if (EndsInDecimals(text))
            while (end < name.Length && name[end] == '0') end++; // "95.5" is "95.50" as well
        else if (whole && end + 1 < name.Length && name[end] == '.' && char.IsAsciiDigit(name[end + 1]))
            return false; // "102" in quotes isn't "102.7"
        return end == name.Length || !char.IsAsciiDigit(name[end]);
    }

    private static bool EndsInDecimals(string text)
    {
        int digits = text.Length;
        while (digits > 0 && char.IsAsciiDigit(text[digits - 1])) digits--;
        return digits > 1 && text[digits - 1] == '.' && char.IsAsciiDigit(text[digits - 2]);
    }

    /// <summary>In small letters without accents, with single spaces, and "95,5" as "95.5".</summary>
    private static string Plain(string text)
    {
        if (!Ascii.IsValid(text)) text = text.Normalize(NormalizationForm.FormD);
        var plain = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is >= '\u0300' and <= '\u036F') continue; // an accent
            if (c == ',' && i > 0 && i + 1 < text.Length && char.IsAsciiDigit(text[i - 1]) && char.IsAsciiDigit(text[i + 1])) c = '.';
            if (c == '_' || char.IsWhiteSpace(c))
            {
                if (plain.Length > 0 && plain[^1] != ' ') plain.Append(' ');
                continue;
            }
            plain.Append(char.ToLowerInvariant(c) switch { 'ı' => 'i', 'ø' => 'o', 'ł' => 'l', 'đ' => 'd', '’' or '‘' => '\'', var small => small });
        }
        string read = plain.ToString().TrimEnd();
        return Ascii.IsValid(read) ? read : read.Normalize(NormalizationForm.FormC);
    }
}
