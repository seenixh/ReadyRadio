using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace InternetRadio.Services;

/// <summary>
/// The languages a station broadcasts in, under one name each. The directory's are typed in by hand: "Spanish",
/// "español mexico" and "espanish" are all Spanish here, and "inglés/portugués/español" is three languages.
/// </summary>
public static class StationLanguages
{
    /// <summary>In a choice of languages, stands for the stations that don't name one.</summary>
    public const string NotListed = "Language not listed";

    /// <summary>What the stations that name a language, any, are called where a language would be.</summary>
    public const string Listed = "Language listed";

    private static readonly string[] None = Array.Empty<string>();
    private static readonly ConcurrentDictionary<string, string[]> Known = new(StringComparer.Ordinal);

    // A name, then the other ways it's written (its own name for itself, its name in other languages, common misspellings,
    // and the country, where people put that instead). Accents and capitals don't matter.
    private const string Names = """
        Afrikaans
        Akan: twi, fante
        Albanian: shqip, shqiptare, albania
        Amharic
        Arabic: العربية, عربي, arabi, arabe, arabisch, arapca, tunisian, moroccan, egyptian, saudi arabia
        Armenian: հայերեն, armenia
        Assamese
        Asturian: asturianu
        Aymara
        Azerbaijani: azeri, azerbaycan, azerbaijan
        Bambara
        Banjarese: banjar
        Basque: euskera, euskara
        Belarusian: беларуская, belarus
        Bengali: bangla, বাংলা, bangladesh
        Berber: berbere, amazigh, tamazight, kabyle
        Bhojpuri
        Bislama
        Bosnian: bosanski, bosnia
        Breton: brezhoneg
        Bulgarian: български, bulgaria
        Burmese: myanmar
        Cantonese: cantonce, 粵語, 粤语, 廣東話, guangdong
        Catalan: catala, valencian, valencia
        Chamorro
        Chhattisgarhi
        Chichewa: nyanja, chewa
        Chickasaw
        Chinese: mandarin, 中文, 普通话, 國語, 汉语, china, taiwan, putonghua
        Chinook: upper chinook
        Chipewyan: dene
        Comorian
        Cornish: kernewek
        Corsican: corsu
        Cree
        Creole: jamaican patois, jamaicaans patois, patois, jamaican
        Croatian: hrvatski, hrvatska, croatia, coatian, kroatisch
        Czech: cesky, cestina, tschechisch, bohemian
        Danish: dansk, danmark, denmark, danisch
        Dhivehi: maldivian
        Dutch: nederlands, nederland, nederlandstalig, holland, hollands, netherlands, niederlandisch, neerlandais, flemish, flammish, vlaams, brabants, limburgs, zeelandic, zeeuws, oilsjters, holandes
        English: ingles, inglesa, inglese, anglais, anglaise, englisch, engels, angielski, angol, английский, usa, uk, australian, england, engish, enlgish, englsh
        Esan
        Esperanto
        Estonian: eesti, estonia, estoni
        Faroese: foroyskt
        Fijian
        Filipino: tagalog, pilipino, philippines
        Finnish: suomi, suomeksi, keski suomi, finland, finnisch
        French: francais, francaise, frances, francese, franzosisch, französich, frans, france, franch, fench, frensh, французский
        Frisian: fries, frysk
        Friulian: furlan
        Fula: fulani, fulfulde, pulaar
        Galician: galego, gallego
        Georgian: ქართული, georgia
        German: deutsch, deutch, deutsche, german, gernan, germany, deutschland, allemand, allemande, aleman, alemao, alemanha, tedesco, duits, niemiecki, nemet, немецкий, norddeutsch, schweizerdeutsch, bayrisch, bayerisch, bavarian, frankisch, sachsisch, kolsch, kolscher dialekt, osterreich, austrian
        Gilbertese: kiribati
        Greek: ελληνικα, ellinika, elliniki, griechisch, greece, hellas
        Greenlandic: kalaallisut
        Guarani
        Gujarati: gujurati
        Gwich'in: gwichin
        Haitian Creole: haitian, kreyol, kreyol ayisyen, haiti
        Haryanvi
        Hausa
        Hawaiian: olelo hawaii
        Hebrew: עברית, ivrit, israel
        Hindi: hind, hindu, हिन्दी, हिंदी
        Hokkien: taiwanese
        Hungarian: magyar, hungary, ungarisch
        Icelandic: islenska, iceland
        Igbo
        Indonesian: bahasa, bahasa indonesia, indonesia
        Inuktitut: inuktituk, inuvialuktun, inuit
        Irish: gaeilge, irish gaelic
        Italian: italiano, italiana, italien, italia, italy, italienisch, итальянский
        Japanese: 日本語, nihongo, japones, japonais, japan
        Javanese: bahasa jawa, jawa, basa jawa
        Kannada: ಕನ್ನಡ
        Kashubian: kaszubski
        Kazakh: қазақша, казахский, kazakhstan
        Khmer: cambodian
        Kikongo: kongo
        Kinyarwanda: rwanda
        Kirundi: rundi
        Korean: 한국어, korea, south korea
        Kurdish: kurdi, kurmanji, sorani, kurdi sorani
        Kyrgyz: кыргызча, kirghiz
        Ladin
        Ladino: judeo spanish
        Lakota: sioux, dakota
        Lao: laotian
        Latin
        Latvian: latviesu, latvia, latvija
        Leonese: lliones
        Lingala
        Lithuanian: lietuviu, lietuviskai, lithuania
        Low German: plattdeutsch, plattdeutsk, niederdeutsch
        Luganda: ganda
        Luxembourgish: letzebuergesch, luxembourgeois, luxemburgisch, luxembourg
        Macedonian: македонски, makedonski, macedonia
        Malagasy: malgache
        Malay: melayu, bahasa melayu, bahasa malaysia, malaysia
        Malayalam: മലയാളം
        Maltese: malti, malta
        Manx
        Maori: te reo, te reo maori
        Mapudungun: mapuzungun, mapuche
        Marathi: मराठी
        Marshallese: marhsallese
        Masurian
        Mixtec: mixteco
        Mohawk
        Mongolian: монгол
        Montenegrin: crnogorski, montenegro
        Nahuatl
        Nauruan
        Navajo: dine
        Ndebele: isindebele
        Neapolitan: napoletano
        Nepali: नेपाली, nepal
        Noongar: nyoongar, nyungar
        Norwegian: norsk, bokmal, nynorsk, norway, norge
        Occitan: gascon, provencal
        Odia: oriya
        Ojibwe: ojibwa, ojibway, anishinaabemowin
        Oromo: afaan oromo
        Palauan
        Pali
        Papiamento: papiamentu
        Pashto: pashtu
        Persian: farsi, فارسی, dari, iran
        Pidgin English: pidgin, pigin, naija
        Polish: polski, polskie, polnisch, poland, polska
        Portuguese: portugues, portuguesa, portugais, portugiesisch, portoguese, portugeuse, potuguese, portuques, portugese, portu, brasil, brasileiro, brazilian, brazil, portugal, португальский
        Punjabi: panjabi, ਪੰਜਾਬੀ, punjab
        Purepecha
        Quechua: kichwa, runasimi
        Romani: romany, romanes
        Romanian: romana, romaneste, romania, rumanisch, moldovian, moldovan, moldova
        Romansh: rumantsch
        Russian: русский, russkiy, russisch, ruso, russe, russo, russia, язык ру
        Rusyn: carpatho rusyn
        Sami
        Samoan
        Sanskrit
        Saraiki: seraiki
        Sardinian: sardu
        Scots
        Scottish Gaelic: gaelic, gaidhlig
        Sepedi: northern sotho
        Serbian: српски, srpski, serbia, serbisch
        Serbo-Croatian: srpskohrvatski
        Seychellois Creole
        Shona
        Sicilian: siciliano
        Sindhi
        Sinhala: sinhalese, සිංහල
        Slavey: north slavey, south slavey
        Slovak: slovensky, slovencina, slovakia, slowakisch
        Slovenian: slovenski, slovenscina, slovene, slovenia
        Somali: soomaali
        Sorbian: serbsce
        Sotho: sesotho
        Spanish: espanol, espanola, castellano, castilian, castellana, espanish, spnaish, spaish, spansh, spanol, espanhol, espagnol, spagnolo, spanisch, spaans, испанский, espana, spain, mexicano, mexico, cdmx, latinoamerica, latino, latin america, latin american
        Swahili: kiswahili
        Swazi: siswati
        Swedish: svenska, sverige, sweden, schwedisch
        Tajik: тоҷикӣ
        Tamil: தமிழ், tami
        Tatar
        Telugu: తెలుగు
        Thai: ไทย, ภาษาไทย, thailand
        Tibetan
        Tigrinya
        Tlicho
        Tok Pisin: neo melanesian
        Tongan: tonga
        Tshiluba
        Tsonga: xitsonga
        Tswana: setswana
        Turkish: turkce, turk, turkisch, turkey, turkiye, turco, turc
        Turkmen
        Tuvaluan
        Ukrainian: українська, ukranian, ukrainisch, ukraine, ucrania, ukrainska
        Urdu: اردو, pakistan
        Uyghur
        Uzbek: ozbek
        Venda: tshivenda
        Vietnamese: tieng viet, vietnam
        Welsh: cymraeg
        Wolof
        Xhosa: isixhosa
        Yiddish: יידיש
        Yoruba: yeruoba
        Yupik
        Zapotec: zapoteco
        Zulu: isizulu
        """;

    // The short codes only count on their own: "it" or "no" can be a word in something longer
    private const string Codes =
        "en English, eng English, es Spanish, spa Spanish, esp Spanish, de German, ger German, deu German, fr French, fra French, fre French, " +
        "pt Portuguese, por Portuguese, br Portuguese, pt br Portuguese, it Italian, ita Italian, nl Dutch, nld Dutch, ru Russian, rus Russian, ру Russian, " +
        "pl Polish, pol Polish, ar Arabic, ara Arabic, el Greek, gr Greek, gre Greek, tr Turkish, tur Turkish, ro Romanian, ron Romanian, " +
        "hr Croatian, sr Serbian, sv Swedish, swe Swedish, da Danish, dk Danish, fi Finnish, fin Finnish, nb Norwegian, nor Norwegian, hu Hungarian, " +
        "hun Hungarian, cs Czech, cz Czech, sk Slovak, sl Slovenian, bg Bulgarian, uk Ukrainian, ua Ukrainian, ca Catalan, zh Chinese, cn Chinese, " +
        "ja Japanese, jp Japanese, ko Korean, kr Korean, he Hebrew, hi Hindi, ga Irish, eu Basque, gl Galician";

    private static readonly Dictionary<string, string> ByName = Build();
    private static readonly Dictionary<string, string> ByCode = Codes.Split(", ")
        .ToDictionary(c => c[..c.LastIndexOf(' ')], c => c[(c.LastIndexOf(' ') + 1)..]);
    private const int LongestName = 3; // words
    // In a station's name these are a kind of music or people as often as what it speaks: "Irish Radio", "Latin Hits"
    private static readonly HashSet<string> Kinds = ["Latin", "Irish", "Creole", "Hawaiian", "Scots", "Romani", "Cree", "Pali", "Akan"];

    /// <summary>The language this word is the English name of ("spanish"); null if it's another word.</summary>
    internal static string? Named(string plain) =>
        ByName.TryGetValue(plain, out var name) && name.Equals(plain, StringComparison.OrdinalIgnoreCase) && !Kinds.Contains(name) ? name : null;

    private static Dictionary<string, string> Build()
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in Names.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int colon = line.IndexOf(':');
            string name = colon < 0 ? line : line[..colon];
            names[Plain(name)] = name;
            if (colon < 0) continue;
            foreach (var other in line[(colon + 1)..].Split(',')) names.TryAdd(Plain(other), name);
        }
        return names;
    }

    /// <summary>The languages in what the directory says ("english,español mexico"), each once; none when it names no language.</summary>
    public static IReadOnlyList<string> Of(string? listed) =>
        string.IsNullOrWhiteSpace(listed) ? None : Known.GetOrAdd(listed, Read);

    /// <summary>
    /// A station that broadcasts in these languages is one of those chosen: it has one of them, or it names none and
    /// <see cref="NotListed"/> is chosen.
    /// </summary>
    public static bool Fits(IReadOnlyList<string> spoken, IReadOnlySet<string> chosen) =>
        spoken.Count > 0 ? spoken.Any(chosen.Contains) : chosen.Contains(NotListed);

    private static string[] Read(string listed)
    {
        var found = new List<string>();
        void Add(string name)
        {
            if (!found.Contains(name)) found.Add(name);
        }
        foreach (var part in listed.Split([',', ';', '/', '&', '|', '+'], StringSplitOptions.RemoveEmptyEntries))
        {
            string plain = Plain(part);
            if (ByCode.TryGetValue(plain, out var coded))
            {
                Add(coded);
                continue;
            }
            // The longest names first, so "haitian creole" and "pidgin english" aren't creole and English
            var words = plain.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < words.Length;)
            {
                int used = 0;
                for (int length = Math.Min(LongestName, words.Length - i); length > 0 && used == 0; length--)
                    if (ByName.TryGetValue(string.Join(' ', words, i, length), out var name))
                    {
                        Add(name);
                        used = length;
                    }
                i += Math.Max(1, used);
            }
        }
        return found.Count == 0 ? None : found.ToArray();
    }

    /// <summary>In small letters without accents, and with a space for anything that isn't a letter or a number.</summary>
    internal static string Plain(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (char c in text.ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark || c is '\'' or '’') continue;
            char letter = c switch { 'ı' => 'i', 'ø' => 'o', 'ł' => 'l', 'đ' => 'd', _ => c };
            if (char.IsLetterOrDigit(letter) || CharUnicodeInfo.GetUnicodeCategory(letter) == UnicodeCategory.SpacingCombiningMark) plain.Append(letter);
            else if (plain.Length > 0 && plain[^1] != ' ') plain.Append(' ');
        }
        return plain.ToString().Trim();
    }
}
