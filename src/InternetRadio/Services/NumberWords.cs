using System.Text.RegularExpressions;

namespace InternetRadio.Services;

/// <summary>
/// Numbers in song titles, in digits or in words: a station's "The 12 Days of Christmas" is the lyrics service's
/// "The Twelve Days of Christmas". For 0 to 100 in English, and 1st to 100th.
/// </summary>
public static class NumberWords
{
    private static readonly string[] Small =
    [
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen",
        "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen",
    ];
    private static readonly string[] Tens = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];

    private static readonly Dictionary<string, string> Words = new(), Digits = new();
    private static readonly Regex InWords, InDigits;

    static NumberWords()
    {
        for (int n = 0; n <= 100; n++)
        {
            string word = n < 20 ? Small[n] : n == 100 ? "one hundred" : Tens[n / 10] + (n % 10 > 0 ? " " + Small[n % 10] : "");
            Add($"{n}", word);
            if (n > 0) Add(n + Ending(n), Ordinal(word));
        }
        // The longest first, so "twenty one" is one number. Not part of a bigger one ("two hundred").
        InWords = new Regex(@"\b(" + string.Join("|", Digits.Keys.OrderByDescending(w => w.Length).Select(w => w.Replace(" ", @"[\s-]+")))
            + @")\b(?![\s-]+(hundred|thousand|million|billion)\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // On its own: not part of a time, a year, a price or a bigger number ("9:30", "'74", "$20", "1,000", "2.0")
        InDigits = new Regex(@"(?<![\w$£€'’]|\d[.,:/])(" + string.Join("|", Words.Keys.OrderByDescending(d => d.Length))
            + @")(?![\w%]|[.,:/]\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static void Add(string digits, string word)
    {
        Words[digits] = word;
        Digits[word] = digits;
    }

    private static string Ending(int n) => (n % 100 is >= 11 and <= 13 ? 0 : n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };

    private static string Ordinal(string word)
    {
        int last = word.LastIndexOf(' ') + 1;
        return word[..last] + word[last..] switch
        {
            "one" => "first",
            "two" => "second",
            "three" => "third",
            "five" => "fifth",
            "eight" => "eighth",
            "nine" => "ninth",
            "twelve" => "twelfth",
            var w when w.EndsWith('y') => w[..^1] + "ieth",
            var w => w + "th",
        };
    }

    /// <summary>With its numbers in digits: "Twelve Days" is "12 Days".</summary>
    public static string ToDigits(string text) =>
        InWords.Replace(text, m => Digits[Regex.Replace(m.Value.ToLowerInvariant(), @"[\s-]+", " ")]);

    /// <summary>With its numbers in words: "12 Days" is "twelve Days".</summary>
    public static string ToWords(string text) => InDigits.Replace(text, m => Words[m.Value.ToLowerInvariant()]);

    /// <summary>The other ways to write a title that has a number in it; none for one that hasn't.</summary>
    public static IReadOnlyList<string> Others(string title) =>
        new[] { ToWords(title), ToDigits(title) }.Where(t => t != title).Distinct().ToList();
}
