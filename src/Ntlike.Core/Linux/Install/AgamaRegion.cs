using System.Text.RegularExpressions;

namespace Ntlike.Core.Linux.Install;

/// <summary>
/// Langue, clavier et fuseau horaire qu'Agama accepte : un seul nom qu'il ignore et l'installation ne commence pas. Le système installé reçoit ensuite
/// les vraies valeurs du preset, par l'étape « Nom, langue et heure ».
/// </summary>
internal static partial class AgamaRegion
{
    /// <summary>Fuseau sans pays, qu'Agama connaît toujours.</summary>
    private const string Utc = "UTC";

    /// <summary>
    /// Fuseaux d'Agama (« agama-locale-data » et « agama-l10n ») : ceux de zone.tab, moins sa liste « DEPRECATED_TIMEZONES ».
    /// « America/Coyhaique » manque aux premières versions.
    /// </summary>
    private static readonly HashSet<string> Zones = Regions("""
        Africa Abidjan Accra Addis_Ababa Algiers Asmara Bamako Bangui Banjul Bissau Blantyre Brazzaville Bujumbura Cairo Casablanca Ceuta Conakry Dakar Dar_es_Salaam
          Djibouti Douala El_Aaiun Freetown Gaborone Harare Johannesburg Juba Kampala Khartoum Kigali Kinshasa Lagos Libreville Lome Luanda Lubumbashi Lusaka Malabo
          Maputo Maseru Mbabane Mogadishu Monrovia Nairobi Ndjamena Niamey Nouakchott Ouagadougou Porto-Novo Sao_Tome Tripoli Tunis Windhoek
        America Adak Anchorage Anguilla Antigua Araguaina Argentina/Buenos_Aires Argentina/Catamarca Argentina/Cordoba Argentina/Jujuy Argentina/La_Rioja
          Argentina/Mendoza Argentina/Rio_Gallegos Argentina/Salta Argentina/San_Juan Argentina/San_Luis Argentina/Tucuman Argentina/Ushuaia Aruba Asuncion Atikokan Bahia
          Bahia_Banderas Barbados Belem Belize Blanc-Sablon Boa_Vista Bogota Boise Cambridge_Bay Campo_Grande Cancun Caracas Cayenne Cayman Chicago Chihuahua Costa_Rica
          Creston Cuiaba Curacao Danmarkshavn Dawson Dawson_Creek Denver Detroit Dominica Edmonton Eirunepe El_Salvador Fortaleza Glace_Bay Goose_Bay Grand_Turk Grenada
          Guadeloupe Guatemala Guayaquil Guyana Halifax Havana Hermosillo Indiana/Indianapolis Indiana/Knox Indiana/Marengo Indiana/Petersburg Indiana/Tell_City
          Indiana/Vevay Indiana/Vincennes Indiana/Winamac Inuvik Iqaluit Jamaica Juneau Kentucky/Louisville Kentucky/Monticello Kralendijk La_Paz Lima Los_Angeles
          Lower_Princes Maceio Managua Manaus Marigot Martinique Matamoros Mazatlan Menominee Merida Metlakatla Mexico_City Miquelon Moncton Monterrey Montevideo
          Montserrat Nassau New_York Nome Noronha North_Dakota/Beulah North_Dakota/Center North_Dakota/New_Salem Ojinaga Panama Paramaribo Phoenix Port-au-Prince
          Port_of_Spain Porto_Velho Puerto_Rico Rankin_Inlet Recife Regina Resolute Rio_Branco Santarem Santiago Santo_Domingo Sao_Paulo Scoresbysund Sitka St_Barthelemy
          St_Johns St_Kitts St_Lucia St_Thomas St_Vincent Swift_Current Tegucigalpa Thule Tijuana Toronto Tortola Vancouver Whitehorse Winnipeg Yakutat
        Antarctica Casey Davis DumontDUrville Macquarie Mawson McMurdo Palmer Rothera South_Pole Syowa Vostok
        Arctic Longyearbyen
        Asia Aden Almaty Amman Anadyr Aqtau Aqtobe Ashgabat Baghdad Bahrain Baku Bangkok Beirut Bishkek Brunei Colombo Damascus Dhaka Dili Dubai Dushanbe Gaza Hebron
          Ho_Chi_Minh Hong_Kong Hovd Irkutsk Jakarta Jayapura Jerusalem Kabul Kamchatka Karachi Kathmandu Khandyga Kolkata Krasnoyarsk Kuala_Lumpur Kuching Kuwait Macau
          Magadan Makassar Manila Muscat Nicosia Novokuznetsk Novosibirsk Omsk Oral Phnom_Penh Pontianak Pyongyang Qatar Qyzylorda Rangoon Riyadh Sakhalin Samarkand Seoul
          Shanghai Singapore Taipei Tashkent Tbilisi Tehran Thimphu Tokyo Ulaanbaatar Urumqi Ust-Nera Vientiane Vladivostok Yakutsk Yekaterinburg Yerevan
        Atlantic Azores Bermuda Canary Cape_Verde Faroe Madeira Reykjavik South_Georgia St_Helena Stanley
        Australia Adelaide Brisbane Broken_Hill Darwin Eucla Hobart Lindeman Lord_Howe Melbourne Perth Sydney
        Europe Amsterdam Andorra Athens Belgrade Berlin Bratislava Brussels Bucharest Budapest Busingen Chisinau Copenhagen Dublin Gibraltar Guernsey Helsinki
          Isle_of_Man Istanbul Jersey Kaliningrad Kiev Lisbon Ljubljana London Luxembourg Madrid Malta Mariehamn Minsk Monaco Moscow Oslo Paris Podgorica Prague Riga Rome
          Samara San_Marino Sarajevo Simferopol Skopje Sofia Stockholm Tallinn Tirane Vaduz Vatican Vienna Vilnius Volgograd Warsaw Zagreb Zurich
        Indian Antananarivo Chagos Christmas Cocos Comoro Kerguelen Mahe Maldives Mauritius Mayotte Reunion
        Pacific Apia Auckland Chatham Chuuk Easter Efate Fakaofo Fiji Funafuti Galapagos Gambier Guadalcanal Guam Honolulu Kiritimati Kosrae Kwajalein Majuro Marquesas
          Midway Nauru Niue Norfolk Noumea Pago_Pago Palau Pitcairn Pohnpei Port_Moresby Rarotonga Saipan Tahiti Tarawa Tongatapu Wake Wallis
        """);

    /// <summary>Noms qu'Agama ignore, et le même fuseau sous le nom qu'il connaît.</summary>
    private static readonly Dictionary<string, string> Aliases = Words("""
        Africa/Asmera=Africa/Asmara Africa/Timbuktu=Africa/Bamako America/Argentina/ComodRivadavia=America/Argentina/Catamarca America/Atka=America/Adak
        America/Buenos_Aires=America/Argentina/Buenos_Aires America/Catamarca=America/Argentina/Catamarca America/Coral_Harbour=America/Atikokan America/Cordoba=America/Argentina/Cordoba
        America/Ensenada=America/Tijuana America/Fort_Wayne=America/Indiana/Indianapolis America/Indianapolis=America/Indiana/Indianapolis America/Jujuy=America/Argentina/Jujuy
        America/Knox_IN=America/Indiana/Knox America/Louisville=America/Kentucky/Louisville America/Mendoza=America/Argentina/Mendoza America/Montreal=America/Toronto
        America/Nipigon=America/Toronto America/Pangnirtung=America/Iqaluit America/Porto_Acre=America/Rio_Branco America/Rainy_River=America/Winnipeg America/Rosario=America/Argentina/Cordoba
        America/Santa_Isabel=America/Tijuana America/Shiprock=America/Denver America/Thunder_Bay=America/Toronto America/Virgin=America/St_Thomas America/Yellowknife=America/Edmonton
        Asia/Ashkhabad=Asia/Ashgabat Asia/Calcutta=Asia/Kolkata Asia/Choibalsan=Asia/Ulaanbaatar Asia/Chongqing=Asia/Shanghai Asia/Chungking=Asia/Shanghai Asia/Dacca=Asia/Dhaka
        Asia/Harbin=Asia/Shanghai Asia/Istanbul=Europe/Istanbul Asia/Kashgar=Asia/Urumqi Asia/Katmandu=Asia/Kathmandu Asia/Macao=Asia/Macau Asia/Saigon=Asia/Ho_Chi_Minh
        Asia/Tel_Aviv=Asia/Jerusalem Asia/Thimbu=Asia/Thimphu Asia/Ujung_Pandang=Asia/Makassar Asia/Ulan_Bator=Asia/Ulaanbaatar Asia/Yangon=Asia/Rangoon Atlantic/Faeroe=Atlantic/Faroe
        Atlantic/Jan_Mayen=Europe/Oslo Australia/ACT=Australia/Sydney Australia/Canberra=Australia/Sydney Australia/Currie=Australia/Hobart Australia/LHI=Australia/Lord_Howe
        Australia/NSW=Australia/Sydney Australia/North=Australia/Darwin Australia/Queensland=Australia/Brisbane Australia/South=Australia/Adelaide Australia/Tasmania=Australia/Hobart
        Australia/Victoria=Australia/Melbourne Australia/West=Australia/Perth Australia/Yancowinna=Australia/Broken_Hill Brazil/Acre=America/Rio_Branco Brazil/DeNoronha=America/Noronha
        Brazil/East=America/Sao_Paulo Brazil/West=America/Manaus Canada/Atlantic=America/Halifax Canada/Central=America/Winnipeg Canada/Eastern=America/Toronto Canada/Mountain=America/Edmonton
        Canada/Newfoundland=America/St_Johns Canada/Pacific=America/Vancouver Canada/Saskatchewan=America/Regina Canada/Yukon=America/Whitehorse Chile/Continental=America/Santiago
        Chile/EasterIsland=Pacific/Easter Cuba=America/Havana Egypt=Africa/Cairo Eire=Europe/Dublin EST5EDT=America/New_York CST6CDT=America/Chicago MST7MDT=America/Denver
        PST8PDT=America/Los_Angeles Europe/Belfast=Europe/London Europe/Kyiv=Europe/Kiev Europe/Nicosia=Asia/Nicosia Europe/Tiraspol=Europe/Chisinau Europe/Uzhgorod=Europe/Kiev
        Europe/Zaporozhye=Europe/Kiev GB=Europe/London GB-Eire=Europe/London Hongkong=Asia/Hong_Kong HST=Pacific/Honolulu Iceland=Atlantic/Reykjavik Iran=Asia/Tehran Israel=Asia/Jerusalem
        Jamaica=America/Jamaica Japan=Asia/Tokyo Kwajalein=Pacific/Kwajalein Libya=Africa/Tripoli Mexico/BajaNorte=America/Tijuana Mexico/BajaSur=America/Mazatlan
        Mexico/General=America/Mexico_City Navajo=America/Denver NZ=Pacific/Auckland NZ-CHAT=Pacific/Chatham Pacific/Johnston=Pacific/Honolulu Pacific/Ponape=Pacific/Pohnpei
        Pacific/Samoa=Pacific/Pago_Pago Pacific/Truk=Pacific/Chuuk Pacific/Yap=Pacific/Chuuk Poland=Europe/Warsaw Portugal=Europe/Lisbon PRC=Asia/Shanghai ROC=Asia/Taipei ROK=Asia/Seoul
        Singapore=Asia/Singapore Turkey=Europe/Istanbul US/Alaska=America/Anchorage US/Aleutian=America/Adak US/Arizona=America/Phoenix US/Central=America/Chicago
        US/East-Indiana=America/Indiana/Indianapolis US/Eastern=America/New_York US/Hawaii=Pacific/Honolulu US/Indiana-Starke=America/Indiana/Knox US/Michigan=America/Detroit
        US/Mountain=America/Denver US/Pacific=America/Los_Angeles US/Samoa=Pacific/Pago_Pago W-SU=Europe/Moscow
        """).Select(p => p.Split('=')).ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);

    [GeneratedRegex("^[a-z]{2,3}_[A-Z]{2}(?![A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex Locale();

    /// <summary>Ce fuseau, sous le nom que connaît Agama ; « UTC » s'il l'ignore.</summary>
    public static string Zone(string? zone) => zone?.Trim() is not { Length: > 0 } name ? Utc : Zones.Contains(name) ? name : Aliases.GetValueOrDefault(name, Utc);

    /// <summary>« fr_FR.UTF-8 » : Agama n'a que des langues avec un pays, en UTF-8.</summary>
    public static string Language(string? language) => (Locale().Match(language?.Trim() ?? string.Empty) is { Success: true } match ? match.Value : "en_US") + ".UTF-8";

    /// <summary>« fr(oss) » : une seule disposition, la première.</summary>
    public static string Keyboard(string? layout, string? variant)
    {
        var name = First(layout) is { Length: > 0 } first ? first : "us";
        return First(variant) is { Length: > 0 } own && !string.IsNullOrWhiteSpace(layout) ? $"{name}({own})" : name;

        static string First(string? list) => (list ?? string.Empty).Split(',')[0].Trim();
    }

    private static IEnumerable<string> Words(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Une région par ligne, puis ses villes ; une ligne en retrait continue la précédente.</summary>
    private static HashSet<string> Regions(string text)
    {
        var (names, area) = (new HashSet<string>(StringComparer.Ordinal) { Utc }, string.Empty);
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var words = Words(line).ToList();
            area = line[0] == ' ' ? area : words[0];
            names.UnionWith(words.Skip(line[0] == ' ' ? 0 : 1).Select(w => area + "/" + w));
        }

        return names;
    }
}
