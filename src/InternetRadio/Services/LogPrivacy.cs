using System.Text.RegularExpressions;

namespace InternetRadio.Services;

/// <summary>
/// Keeps personal details out of the log. Every line is masked as it's written, and the whole log again when it's saved
/// to send (so lines an older version wrote are masked too). Masked: the user's folder (C:\Users\name) and the user's
/// name, this PC's name, email addresses, IP addresses (but 127.0.0.1, this PC itself), coordinates, and the area set for
/// the weather and local stations (its town, ZIP or postal code and state) and the places near it. The stations played
/// stay, as most problems are about one of them, but not the place a NOAA weather station is for: it's the listener's.
/// </summary>
public static class LogPrivacy
{
    public const string UserMark = "<user>", PcMark = "<pc>", EmailMark = "<email>", IpMark = "<ip>",
        LocationMark = "<location>", AreaMark = "<area>", ProfileMark = "%USERPROFILE%";

    /// <summary>The words of the area set in the app (town, ZIP or postal code, state): set once settings are loaded.</summary>
    public static Func<IEnumerable<string?>>? AreaWords { get; set; }

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    // C:\Users\name, or /Users/name in a file:/// address: another account's folder, or one the profile path missed
    private static readonly Regex UsersFolder = new(
        @"(?<lead>[\\/]users[\\/]+)(?!(?:public|default|all users|default user)(?:[\\/]|$))[^\\/\r\n:*?""<>|]+",
        Options | RegexOptions.Compiled);

    private static readonly Regex Email = new(
        @"[A-Z0-9._%+-]+@[A-Z0-9-]+(?:\.[A-Z0-9-]+)*\.[A-Z]{2,}", Options | RegexOptions.Compiled);

    // Four numbers 0-255, but not a version number (1.7.0.0, Version=10.0.0.0) and not this PC itself (127.x.x.x)
    // One at the end of a sentence counts ("connected from 192.168.1.13."), and so does one after ::ffff: (as .NET
    // writes an IPv4 address it got over IPv6).
    private static readonly Regex Ipv4 = new(
        @"(?<![\w.=-])(?<!version\s*)(?!127\.)(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?!\w|\.\d)",
        Options | RegexOptions.Compiled);

    // An IPv6 address in brackets, as in an address: http://[2001:db8::1]:8000/
    private static readonly Regex Ipv6 = new(@"\[(?!::1\])[0-9A-F]*:[0-9A-F:]*:[0-9A-F:.%\w]*\]", Options | RegexOptions.Compiled);

    // An IPv6 address without brackets, as Windows and .NET write them: fe80::1c2b:3a4d%12, 2001:db8::8a2e:370:7334
    // (eight groups, or fewer around ::); not ::1 (this PC), and not a time (12:05:09) or C++'s name::name.
    private static readonly Regex Ipv6Bare = new(
        @"(?<![\w:.])(?!::1(?![\w:]))(?:(?:[0-9A-F]{1,4}:){7}[0-9A-F]{1,4}|(?:[0-9A-F]{1,4}:){0,6}[0-9A-F]{0,4}::(?:[0-9A-F]{1,4}:){0,6}[0-9A-F]{1,4})(?:%\w+)?(?![\w:]|\.\d)",
        Options | RegexOptions.Compiled);

    // A latitude and longitude: "40.71, -74.01", or lat=40.71 and lon=-74.01 in an address
    private static readonly Regex Coordinates = new(
        @"(?<![\w.])-?\d{1,3}\.\d+\s*,\s*-?\d{1,3}\.\d+(?![\w.])", Options | RegexOptions.Compiled);
    private static readonly Regex CoordinateParameter = new(
        @"\b(?<name>lat|latitude|lon|lng|long|longitude)=-?\d+(?:\.\d+)?", Options | RegexOptions.Compiled);

    // The states around the area, as versions before 1.9.0 wrote them
    private static readonly Regex Neighbours = new(
        @"(?<=\bLocal stations: )(?!a neighbouring\b).+?(?= has \d)|(?<=\bwith those listed in )[^\r\n]+", Options | RegexOptions.Compiled);

    // The place a NOAA weather station is for, in its name and in its address
    private static readonly Regex WeatherStation = new(
        @"(?<=\bNOAA Weather Radio )(?!and\b)[^:()""\r\n]*[^:()""\r\n\s]|(?<=\bwxradio\.org/)[^\s()""'<>]+", Options | RegexOptions.Compiled);

    // Words too common to mask as a name: a user called "radio" mustn't turn the app's name into "Ready <user>"
    private static readonly HashSet<string> CommonWords = new(StringComparer.OrdinalIgnoreCase)
        { "user", "users", "admin", "administrator", "owner", "guest", "radio", "ready", "music", "station", "stations", "default", "public", "pc" };

    private static readonly string Profile = Folder(Environment.SpecialFolder.UserProfile);
    private static readonly Regex? UserName = WholeWord(Environment.UserName, 3);
    private static readonly Regex? MachineName = WholeWord(Environment.MachineName, 3);

    private static string? _areaKey;
    private static Regex[] _area = Array.Empty<Regex>();
    private static readonly object AreaGate = new();

    /// <summary>The text with the personal details in it masked.</summary>
    public static string Scrub(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        try
        {
            if (Profile.Length > 3)
            {
                text = Replace(text, Profile, ProfileMark);
                text = Replace(text, Profile.Replace('\\', '/'), ProfileMark);
                text = Replace(text, Uri.EscapeDataString(Profile.Replace('\\', '/')).Replace("%2F", "/"), ProfileMark);
            }
            text = UsersFolder.Replace(text, m => m.Groups["lead"].Value + UserMark);
            text = Email.Replace(text, EmailMark);
            text = CoordinateParameter.Replace(text, m => m.Groups["name"].Value + "=" + LocationMark);
            text = Coordinates.Replace(text, LocationMark);
            text = Ipv6.Replace(text, "[" + IpMark + "]");
            text = Ipv4.Replace(text, IpMark);
            text = Ipv6Bare.Replace(text, IpMark);
            text = Neighbours.Replace(text, AreaMark);
            text = WeatherStation.Replace(text, AreaMark);
            if (UserName != null) text = UserName.Replace(text, UserMark);
            if (MachineName != null) text = MachineName.Replace(text, PcMark);
            foreach (var word in Area()) text = word.Replace(text, AreaMark);
            return text;
        }
        catch
        {
            // Masking must never lose a line: with no way to mask it, say so rather than write it as it is
            return "(a line that couldn't be checked for personal details was left out)";
        }
    }

    // The area's words, made into patterns again only when the area changes
    private static Regex[] Area()
    {
        var words = AreaWords?.Invoke()?
            .Select(w => w?.Trim())
            .Where(w => !string.IsNullOrEmpty(w))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        string key = words == null ? "" : string.Join("\n", words);
        lock (AreaGate)
        {
            if (key == _areaKey) return _area;
            _areaKey = key;
            _area = (words ?? new List<string?>())
                .Select(w => WholeWord(w, 3))
                .Where(r => r != null)
                .Cast<Regex>()
                .ToArray();
            return _area;
        }
    }

    private static Regex? WholeWord(string? word, int shortest)
    {
        word = word?.Trim();
        if (string.IsNullOrEmpty(word) || word.Length < shortest || CommonWords.Contains(word)) return null;
        return new Regex(@"(?<![\w])" + Regex.Escape(word) + @"(?![\w])", Options);
    }

    private static string Replace(string text, string find, string with) =>
        find.Length == 0 ? text : text.Replace(find, with, StringComparison.OrdinalIgnoreCase);

    private static string Folder(Environment.SpecialFolder folder)
    {
        try { return Environment.GetFolderPath(folder).TrimEnd('\\', '/'); }
        catch { return ""; }
    }
}
