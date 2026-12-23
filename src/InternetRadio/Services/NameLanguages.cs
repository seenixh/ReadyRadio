using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace InternetRadio.Services;

/// <summary>
/// Tells what languages a station's name can be in: "Pura Palabra Radio" is Spanish, "Radio La Voix" French, "Радио Шансон"
/// Russian or a neighbor of it. The directory's language is often wrong (it says English for thousands of stations in the
/// US, whatever they broadcast in), and then the name is the only sign. It goes by words, and by the alphabet. Most names
/// ("Power FM", "WXYZ 101.5") give no sign of a language.
/// </summary>
public static partial class NameLanguages
{
    // The words of each language, without accents. One before the bar is enough; those after it are short, or in other
    // languages' names now and then ("DEF CON Radio"), and it takes two. A word can be in several languages: then the name can
    // be in any of them. English has only the words that aren't in station names the world over, as "hit" and "power" are.
    private const string Words = """
        Afrikaans: afrikaans gemeenskap grense musiek sonder stem vir | die en ons op van
        Albanian: kosova kosoves muzike shqip shqiperia shqiptar shqiptare zeri | te
        Arabic: sawt | al el
        Azerbaijani: azerbaycan radyo turk | bir ve
        Basque: euskadi euskal gaztea irrati irratia | eta
        Bosnian: bosanski bosna domaca domace domaci glas hercegovina krajina lepa ljubav muzicki muzika narodna narodne
            narodni nase otvorena otvoreni pesma pjesma sevdah slovo starogradska zabavna | je na nas nasa sa za
        Bulgarian: balgarska narodna
        Catalan: amb amor cadena catala catalana catalunya ciutat comarca els emissora familia festa melodia musica nacional
            ona onada paraula pau unica veu vida | al banda de del dels en flaix la les nova que sant santa sol un una
        Croatian: domaca domace domaci glas gradski hrvata hrvatska hrvatske hrvatski katolicki krajina lepa ljubav muzicki
            muzika narodna narodne narodni nase otvorena otvoreni pesma pjesma sevdah slovo starogradska zabavna | je na nas
            nasa sa za
        Czech: ceska ceske cesko cesky dechovka hudba hudebni krestanske nejlepsi pisne pisnicky rozhlas vase vsechno | je na
            pro
        Danish: altid danmark danmarks dansk danske kanalen klassisk lokalradio naerradio og radioen | den det en er med musik
            pa
        Dutch: antenne beste bij een gelderse gezellig gezelligheid gezelligste gouden gouwe grootste het hollands hollandse
            jouw lokaal lokale muziek nederland nederlands nederlandse nederlandstalig nederlandstalige nieuws noordzee
            nostalgie omroep onze oude piraat piraten piratenzender regionale schlager stad stem streek streekomroep uit
            vlaams vlaamse vlaanderen voor zender zenders zonder | de die en hitradio muz ons op te van
        English: and are because bible blessed brought children christian church college community county every faith from
            greatest heritage of our praise public school soldiers spoken state the their this truth university voice voices
            weather with without worship you your | all best better big black blue book by call city classic country down
            everything family for free friends good great hits home hot is island just kids life light live local lost love me
            music my network new news night now old oldies on one online only out over performance player power real river
            rock show sky smooth sports station street sun superb talk that time to today top up valley we west what where who
            word world
        Estonian: eesti muusika raadio | ja
        Filipino: ang bayan bombo mga natin pilipinas pilipino pinas pinoy radyo tambayan | ako na ng sa
        Finnish: ikuisesti iskelma jarviradio kaupunki musiikki musiikkia paikallisradio radiot suomen suomi suomipop uusi |
            ja
        French: ambiance amitie amour antenne avec bonheur bonjour bonne campagne chaine chanson chansons chante chez chretien
            chretienne coeur decouverte delivrance des dieu ecoute eglise eglises enfant enfants ensemble esperance espoir
            evangelique evangile foi francais francaise francophone frequence gloire guerriers heureux instant internationale
            jeune jeunes jeunesse joie jour jours liberte louange louanges lumiere matin messager monde musique musiques
            nostalgie notre nouveau nouveaux nouvelle nouvelles nuit oublies ouvriers paix parole paroles pelerins premiere
            puissance reussite reveil salut sante seigneur sentinelle soleil sourire toujours tous toute toutes triomphe une
            verite victoire vie vive voix | au aux bon ce classique dans de du en es est et haiti je la le les mais mon nos
            nous par pour que sans son sud sur tele ton un votre
        Frisian: frysk fryslan omrop | de fan
        Galician: amor azul cadena cidade familia galega galego mundo musica nacional nosa noso noticias onda ondas paz terra
            unica vida voz | banda da das de dos en lobo mar norte os para por que sol sur
        German: aktuell aktuelle alpen antenne arabella beste dein deine der deutsch deutsche deutscher deutsches deutschland
            deutschlandfunk deutschrap einfach freies frohlich gute guten gutes heimat jugend junge kinderlieder kirche
            klassik kultur landeswelle laune leben liebe lieblings lieder lokalradio meine mitte nachrichten nacht neue neuen
            neuerscheinungen neuheiten nichts nostalgie osterreich ostseewelle regenbogen rundfunk schlager schlagerwelt
            schoner schonste sender stadt stadtradio traumerei und volksmusik volkstumlich weihnachten weihnachts welle wir
            zum zur zwischen | alles am auf aus bei bis charivari das die ein eine fur hitradio im immer ist mehr mein mit
            musik nur schwarzwald uber vom von welt
        Greek: ellada ellhnika ellinika ellinikos erotikos kriti kritis laiko melodia mousiki rebetika rembetika | laika
        Haitian Creole: ayisyen ayiti bondye delivrance evangelique foi haitien haitienne kreyol lakay lanmou lavi levanjil
            lumiere pawol peyi radyo salut verite viktwa zanmi | de des du haiti internationale la nou pou tele yo
        Hungarian: csak hirek kozossegi magyar magyarorszag mindig mulatos szent sztar zene zenei zenek | az es nota
        Icelandic: islenska rikisutvarpid utvarp | og
        Indonesian: cinta dakwah dangdut gema hati indah lagu masyarakat nusantara pesona rakyat rodja sahabat suara swara |
            dan di indonesia kita kota merdeka musik yang
        Irish: gaeltachta raidio | na
        Italian: amici amore anni bachata bella buona buono canale cantautori canzone canzoni centrale citta classica
            cristiana cristiano cuore degli della delle dolce emozioni famiglia fantastica fantastico festa giovane giovani
            gli internazionale italia italiana italiane italiani italiano latina latino liscio lombardia melodia metropolitana
            mondo musica musicale napoletana nazionale nostra nostro notizie notte onda onde piu popolare primavera rete
            romantica sempre serenissima sicilia siciliana tutta tutti tutto unica universitaria verita vita voce | al alla
            antenna banda che con da dal dei di il jesus la le lo luna maria nel non nota nuova planeta punto roma santa si
            sole solo stella sul un una viva zona
        Javanese: campursari jawa suara swara | musik
        Kurdish: dengi kurdi radyo | kurdistan
        Latvian: kristigais latvija latvijas muzika | un
        Lithuanian: lietus lietuva lietuvos muzika radijas | ir
        Low German: plattdeutsch und | dat de musik welle
        Luxembourgish: letzebuerg letzebuerger und | de musik
        Macedonian: domaca domace domaci glas krajina lepa ljubav makedonija makedonski makedonsko muzicki muzika narodna
            narodne narodni nase otvorena otvoreni pesma pjesma sevdah slovo starogradska zabavna | je na nas nasa sa za
        Malay: cinta dakwah gema hati indah lagu melayu merdeka nasional rakyat sinar suara | dan di kita musik yang
        Montenegrin: domaca domace domaci glas krajina lepa ljubav muzicki muzika narodna narodne narodni nase otvorena
            otvoreni pesma pjesma sevdah slovo starogradska zabavna | je na nas nasa sa za
        Norwegian: alltid kristen kvalitet lokalradio musikk naerradio naerradioen norsk norske og radioen stad | den det en
            er med pa
        Polish: akademickie biesiada biesiadne dla glos katolicki katolickie muzyczne muzyka najlepsza najlepsze nasze naszych
            piosenki polska polski polskich polskie polskiego przeboje przebojow studenckie szlagiery twoja twoje wiara zlote
            zycie | jest moje na nie po
        Portuguese: adoracao alegre alegria amigos amizade amor ao aos avivamento azul bencao brasil brasileira brasileiras
            brasileiro busca caipira caminho cancao catolica catolico celeste cidade classica clube comunidade comunitaria
            conexao coracao criativa cristo difusora educativa eldorado emissora esperanca espirito estacao evangelho
            evangelica evangelico familia favorita feliz festa fiel forro gaucha gaucho gloria graca igreja internacional
            jornal jovem jovens justica juventude latina latino liberdade libertacao louvor maxima melodia mensagem
            metropolitana milagres mineira minha missao morena mundial mundo musica nacional nossa nosso noticias novas novo
            novos onda ondas paixao palavra paraiso paz portugues portuguesa presenca primavera primeira profecia promessa
            rainha rede romantica sao saudade saudades sempre serra sertaneja sertanejas sertanejo sintonia sucesso sucessos
            unica universidade universitaria verdade vida vivos voce voz | banda boa bom casa da das de deus dos em era fe
            gospel jesus lobo mais maranata maria na norte nota nova os ouro para pela pelo planeta por que rei roca santa
            santo sem ser seu sol som sua sul terra um uma vale verde vitoria viva vivo zona
        Romanian: comunitara crestin crestina doina dragoste folclor inima iubire manele melodia muzica populara romaneasca
            romanesc romaneste romanesti sfanta statia vestea viata vocea | cu de din fara la mai nota nova pe romania si un
        Russian: dorozhnoe muzyka narodnoe nashe russkaya russkie russkiy russkoe shanson
        Scottish Gaelic: gaidheal gaidhlig | nan
        Serbian: domaca domace domaci glas gradski juzni krajina lepa ljubav muzicki muzika narodna narodne narodni nase
            otvorena otvoreni pesma pjesma sevdah slovo srbija srpska srpske srpski starogradska zabavna | je na nas nasa sa
            za
        Serbo-Croatian: domaca domace domaci glas krajina lepa ljubav muzicki muzika narodna narodne narodni nase otvorena
            otvoreni pesma pjesma sevdah slovo starogradska zabavna | je na nas nasa sa za
        Slovak: hudba ludova najlepsie rozhlas slovenska slovenske slovensko slovensky | je na nasa pre
        Slovenian: domaca domace domaci glas gorenc krajina lepa ljubav muzicki muzika narodna narodne narodni nase ognjisce
            otvorena otvoreni pesma pjesma sevdah slovenija slovenije slovenska slovenski slovo starogradska zabavna | je na
            nas nasa sa za
        Spanish: activa adictiva adora adorador adoradores adventista agosto alabanza alabanzas alegre alegria aliento alma
            amanecer amigos amistad amor anuncios apocalipsis asambleas audiolibros avivamiento azteca azul bachata baladas
            bandas bella bendicion bendiciones biblica bilingue bohemio boleros bonita bonitas buena buenas bueno buenos
            cadena calentana caliente calle caminando camino campesina campesino candela canela cantando cantico caribe
            catedral catolica catolicas catolico celeste celestial charla cielo ciencia ciudad clasica clasicas clasicos
            comadre compadre compasion comunicaciones comunidad comunitaria conguero consentida contigo corazon corazonadas
            corazones corrido corridos cotidiana criolla criollo cristianos cristo cumbia cumbiamberos cumbias deportes
            deportiva deportivo desierto difusora digitales dinamica dios discipulos divina doctrina domingo dominicana
            dominicano durisima elegidos emisora enlace enterate escucha espanol espanola esperanza espiritu estacion
            estaciones estereo estrella eterna evangelica evangelico evangelio evangelizadora evangelizar exitos exitosa
            explosiva exploxiva fabulosa familia fantastica fantastico favorita feliz fiebre fiel fiesta frecuencia frontera
            fronteras fuego fuerte futbol gemelas gloriosa gracia grupera grupero grupo guapachosa hermosa hermosas hispana
            hispanas hispano hispanohablante hispanos hoy huasteco iglesia impacto infantil informativa inmaculada inolvidable
            inolvidables internacional invasora jefa jehova jerusalen jesucristo jibaro justicia juvenil juventud kaliente
            kandela kebuena latinoamerica levantate leyenda leyendas libertad liga llamada llaneras lobos luz magica manana
            manantial manera maravilla mariachi marti maxima mejor mejores melodia merengue metropolitana mexicana mexicanas
            mexicanita mexicano mexicanos milagro milagros milenio ministerio ministerios mision misionero morena morenita
            multinacional mundial mundo musica nacional navidad noche noches nortena nortenas norteno nortenos noticias
            nuestra nuestro nueva nuevas nuevo nuevos ochentas onda ondas oracion orgullo pacto palabra palabras paraiso
            parranda pasion patria patrona paz pegadera peligrosa pentecostes pequena perrona poblanita poder poderosa
            poderoso preciosa preferida presencia primavera primera principe profecia profeta profetica promesa pura puro
            querubin radiodifusora radiofonica radiolatino raices ranchero rancheros raza razita recuerdo recuerdos redencion
            redes reggaeton regueton reino remanente renacer rescate resplandece reyno rinconcito ritmo romantica romanticas
            romantico romantiko rumba rumbera rumbo rumbon sabor sabrosa sabrosita sabroso salsa salvadorena sanidad santidad
            sembrador sembrando senal senda senor serranita siempre sintonia solitaria sonidera sonidero sonideros sonido
            sonrisa spanish suavecita suerte supermercado telemundo tiempo tiempos tierra tricolor tropicalisima tuya unica
            unida unidas unidos unika universidad universitaria universitario univision vacilon vallenata vallenato vallenatos
            variada vencedora vencedores verdad victoriosa vida vieja viejita viejitas viejito viejitos vinilo vivos voces voz
            zeta zocalo | al banda casa centro con de en es fe gran jesus lo lobo luna maria mas mi norte nos nota nova oro
            para pero por que reina rey roca santa santo se si sin sol solo su sur te tu un una valle viva vive vivo y zona
        Swahili: habari imani injili maisha sauti upendo | kwa na redio wa ya za
        Swedish: alltid dansband guldkanalen kristen lugna musikhits narradio narradion och radion stad stads stockholms
            studentradion svensk svenska sveriges | ar den det en ett kanalen lokalradio med musik pa schlager
        Turkish: anadolu arabesk askin bizim dini gonul haber haberler ilahi karadeniz kuran radyo radyosu sanat sesi sevda
            turk turkce turkiye turkiyenin turku turkuler yildiz | bir en muzik ve
        Ukrainian: muzyka narodne nashe shanson ukrainske ukrayina
        Vietnamese: nhac tieng viet | nam
        Welsh: cymru | y yr
        """;

    // The alphabets that only some languages are written in
    private static readonly (char From, char To, string[] Languages)[] Alphabets =
    [
        ('\u0370', '\u03FF', ["Greek"]), ('\u1F00', '\u1FFF', ["Greek"]),
        ('\u0400', '\u052F', ["Russian", "Ukrainian", "Bulgarian", "Serbian", "Macedonian", "Belarusian", "Kazakh", "Kyrgyz", "Tajik", "Tatar", "Mongolian", "Uzbek", "Montenegrin", "Bosnian", "Serbo-Croatian", "Rusyn"]),
        ('\u0530', '\u058F', ["Armenian"]),
        ('\u0590', '\u05FF', ["Hebrew", "Yiddish", "Ladino"]),
        ('\u0600', '\u077F', ["Arabic", "Persian", "Urdu", "Pashto", "Kurdish", "Sindhi", "Uyghur", "Punjabi", "Saraiki"]),
        ('\u0780', '\u07BF', ["Dhivehi"]),
        ('\u0900', '\u097F', ["Hindi", "Marathi", "Nepali", "Sanskrit", "Bhojpuri", "Chhattisgarhi", "Haryanvi"]),
        ('\u0980', '\u09FF', ["Bengali", "Assamese"]),
        ('\u0A00', '\u0A7F', ["Punjabi"]), ('\u0A80', '\u0AFF', ["Gujarati"]), ('\u0B00', '\u0B7F', ["Odia"]), ('\u0B80', '\u0BFF', ["Tamil"]),
        ('\u0C00', '\u0C7F', ["Telugu"]), ('\u0C80', '\u0CFF', ["Kannada"]), ('\u0D00', '\u0D7F', ["Malayalam"]), ('\u0D80', '\u0DFF', ["Sinhala"]),
        ('\u0E00', '\u0E7F', ["Thai"]), ('\u0E80', '\u0EFF', ["Lao"]), ('\u0F00', '\u0FFF', ["Tibetan"]), ('\u1000', '\u109F', ["Burmese"]),
        ('\u10A0', '\u10FF', ["Georgian"]), ('\u1200', '\u137F', ["Amharic", "Tigrinya"]), ('\u1780', '\u17FF', ["Khmer"]),
        ('\u3040', '\u30FF', ["Japanese"]),
        ('\u3400', '\u9FFF', ["Chinese", "Cantonese", "Hokkien", "Japanese"]),
        ('\uAC00', '\uD7AF', ["Korean"]),
    ];

    // Letters that only some languages have
    private static readonly (string Letters, string[] Languages)[] Letters =
    [
        ("ñ¡¿", ["Spanish", "Galician", "Filipino", "Basque", "Quechua", "Guarani", "Aymara"]), ("ãõ", ["Portuguese", "Guarani", "Estonian"]), ("ß", ["German"]),
        ("ğı", ["Turkish", "Azerbaijani"]), ("ł", ["Polish"]), ("řů", ["Czech"]), ("őű", ["Hungarian"]), ("ățșţ", ["Romanian"]), ("å", ["Swedish", "Norwegian", "Danish"]),
    ];

    // "Radio", as only some languages write it
    private static readonly (string Radio, string[] Languages)[] Radios =
    [
        ("rádió", ["Hungarian"]), ("rádio", ["Portuguese", "Czech", "Slovak"]), ("ràdio", ["Catalan"]), ("raidió", ["Irish"]),
    ];

    // The articles, with a word after them: "La Movida", "El Zol", "Los 40"
    private static readonly Dictionary<string, string[]> Articles = new()
    {
        ["la"] = ["Spanish", "French", "Italian", "Catalan", "Galician", "Romanian", "Occitan", "Haitian Creole"],
        ["el"] = ["Spanish", "Catalan", "Arabic"], ["los"] = ["Spanish"], ["las"] = ["Spanish"], ["del"] = ["Spanish", "Italian", "Catalan"],
    };

    // Beginnings and ends of Spanish words, for the names run together too ("Salsarengue", "Estereorevelacion"), and words that
    // only say it after "Radio" ("Radio Lobo")
    [GeneratedRegex(@"\b(salsa|salser|bachat|bacharengue|cumbia|cristian[oa]s?\b|tejan[oa]|latin[oa]s?\b|latino|reggaeton|regueton|norten[oa]|ranchera|rancherit|[ck]on[sz]entid|radio (banda|eco|fe|lobo|luna|mambo|maranata|planeta|rey|sol|vallarta)\b)|cristo|estereo|radiolatin[oa]|[a-z]{2}cion(es)?\b")]
    private static partial Regex Spanish();

    // Places in the US and Canada, and words of the Bible, with names in other languages
    [GeneratedRegex(@"\b(los (angeles|alamos|gatos|banos|altos|osos|lunas|fresnos)|las (vegas|cruces|animas)|el (paso|dorado|cajon|centro|monte|segundo|campo|reno|cerrito|granada|sobrante|mirage|shadd?ai|elohe|elyon|elohim|bethel)|" +
        @"la (canada|center|conner|crescenta|crosse|farge|fayette|feria|follette|grande(?! de\b)|grange|habra|jara|jolla|joya|junta|marque|mesa|mirada|moure|palma|pine|place|plata|porte|prairie|pryor|puente|quinta|salle|vergne|verne|vernia|verkin|vista)|" +
        @"san (angelo|antonio|benito|bernardino|bruno|carlos|clemente|diego|felipe|fernando|francisco|gabriel|jacinto|joaquin|jose|juan|leandro|luis( obispo)?|marcos|mateo|pablo|pedro|rafael|ramon|saba|ysidro)|" +
        @"santa (ana|barbara|clara|clarita|claus|cruz|fe|maria|monica|paula|rosa|ynez)|del (city|mar|norte|rio|valle)|de soto|corpus christi|monte cristo|puerto rico|new mexico|spanish (fork|fort|lake|springs|town)|espanola (on|nm)|ave maria|" +
        @"rio (grande|rancho|vista)|(arroyo|casa) grande|palo alto|costa mesa|buena (park|vista)|punta gorda|boca (grande|raton)|sierra (madre|nevada|vista)|" +
        @"des (moines|plaines|peres|allemands)|fond du lac|prairie du chien|du (bois|page|quoin|pont)|le (mars|roy|sueur)|terre haute|eau claire|bella vista|van (buren|wert|nuys|horn|halen))\b")]
    private static partial Regex Places();

    // "Los Angeles" in short, or Louisiana, and not the article: "Midnight LA Radio"
    [GeneratedRegex(@"\bLA\b")]
    private static partial Regex CapitalLa();

    [GeneratedRegex(@"\bLA(?=\s*\d)")]
    private static partial Regex CapitalLaNumber();

    [GeneratedRegex(@"(?<=\p{Ll})(?=\p{Lu})")]
    private static partial Regex RunTogether();

    /// <summary>The languages a name can be in, and those that only a short word in it hints at.</summary>
    private sealed record Reading(string[] Languages, string[] Hints);

    private static readonly Reading NoSign = new([], []);
    private static readonly Dictionary<string, List<(string Language, int Weight)>> ByWord = Build();
    private static readonly ConcurrentDictionary<string, Reading> Known = new(StringComparer.Ordinal);

    private static Dictionary<string, List<(string, int)>> Build()
    {
        var words = new Dictionary<string, List<(string, int)>>(StringComparer.Ordinal);
        string language = "";
        int weight = 2;
        foreach (var part in Words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            // "Haitian", "Creole:": a language's name starts with a capital and ends with a colon
            if (part == "|") weight = 1;
            else if (char.IsUpper(part[0]) || part.EndsWith(':'))
            {
                language = weight == 0 ? $"{language} {part.TrimEnd(':')}" : part.TrimEnd(':');
                weight = part.EndsWith(':') ? 2 : 0;
            }
            else
            {
                if (!words.TryGetValue(part, out var languages)) words[part] = languages = new();
                languages.Add((language, weight));
            }
        }
        return words;
    }

    /// <summary>Every language it can tell.</summary>
    internal static IEnumerable<string> All => ByWord.Values.SelectMany(w => w.Select(l => l.Language))
        .Concat(Alphabets.SelectMany(a => a.Languages)).Concat(Letters.SelectMany(l => l.Languages))
        .Concat(Radios.SelectMany(r => r.Languages)).Concat(Articles.Values.SelectMany(a => a)).Distinct();

    /// <summary>The languages the name can be in; none when it gives no sign.</summary>
    public static IReadOnlyList<string> Of(string? name) => Read(name).Languages;

    /// <summary>
    /// The name is in another language than all of these. Not when it gives no sign of a language, or has a word of one of
    /// these as well.
    /// </summary>
    public static bool IsOther(string? name, IReadOnlySet<string> languages)
    {
        var reading = Read(name);
        return reading.Languages.Length > 0 && !reading.Languages.Any(languages.Contains) && !reading.Hints.Any(languages.Contains);
    }

    private static Reading Read(string? name) => string.IsNullOrWhiteSpace(name) ? NoSign : Known.GetOrAdd(name, ReadNew);

    private static Reading ReadNew(string name)
    {
        var points = new Dictionary<string, int>();
        void Add(IEnumerable<string> languages, int weight)
        {
            foreach (var l in languages) points[l] = points.GetValueOrDefault(l) + weight;
        }

        if (name.Any(c => c > 127))
        {
            string small = name.Normalize(NormalizationForm.FormC).ToLowerInvariant();
            foreach (var (letters, languages) in Letters)
                if (small.AsSpan().IndexOfAny(letters) >= 0) Add(languages, 2);
            foreach (var (radio, languages) in Radios)
                if (small.Contains(radio, StringComparison.Ordinal)) Add(languages, 2);
            if (small.Any(c => c >= '\u0370'))
                foreach (var (from, to, languages) in Alphabets)
                    if (small.Count(c => c >= from && c <= to && char.IsLetter(c)) >= 2) Add(languages, 2);
        }

        // In a name all in capitals, "LA" is the article unless a number follows it ("LA 405")
        bool capitals = !name.Any(char.IsLower);
        string text = (capitals ? CapitalLaNumber() : CapitalLa()).Replace(name, " ");
        string plain = Places().Replace(StationLanguages.Plain(text), " · ");
        var words = plain.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // "TuVidaFM" and "LaOndaTejana" as well
        string[] parts = !capitals && RunTogether().IsMatch(text)
            ? Places().Replace(StationLanguages.Plain(RunTogether().Replace(text, " ")), " · ").Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
        foreach (var word in words.Union(parts))
            if (ByWord.TryGetValue(word, out var languages))
                foreach (var (language, weight) in languages)
                    if (weight == 2 || words.Contains(word)) Add([language], weight);
        // The language itself: "BBN Radio Japanese" is in it, and "Greek Radio Station" may be
        for (int i = 0; i < words.Length; i++)
            if (StationLanguages.Named(words[i]) is { } named) Add([named], i > 0 && i == words.Length - 1 ? 2 : 1);
        for (int i = 0; i < words.Length - 1; i++)
            if (words[i + 1] != "·" && Articles.TryGetValue(words[i], out var languages)) Add(languages, 2);
        if (Spanish().IsMatch(plain)) Add(["Spanish"], 2);

        // One short English word is no hint: they're in names in any language ("Radio Fiesta Online")
        return points.Count == 0 ? NoSign : new Reading(points.Where(p => p.Value >= 2).Select(p => p.Key).ToArray(),
            points.Where(p => p.Value < 2 && p.Key != "English").Select(p => p.Key).ToArray());
    }
}
