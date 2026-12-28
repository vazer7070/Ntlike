using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Identity;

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
    private static readonly HashSet<string> Zones = [.. LinuxTimeZoneNames.Regions("""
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
        """), Utc];

    /// <summary>Noms actuels qu'Agama ignore, et le même fuseau sous le nom qu'il connaît.</summary>
    private static readonly Dictionary<string, string> Exceptions = LinuxTimeZoneNames.Pairs("""
        Africa/Timbuktu=Africa/Bamako America/Atka=America/Adak America/Coral_Harbour=America/Atikokan America/Ensenada=America/Tijuana America/Montreal=America/Toronto
        America/Nipigon=America/Toronto America/Pangnirtung=America/Iqaluit America/Porto_Acre=America/Rio_Branco America/Rainy_River=America/Winnipeg
        America/Santa_Isabel=America/Tijuana America/Shiprock=America/Denver America/Thunder_Bay=America/Toronto America/Virgin=America/St_Thomas
        America/Yellowknife=America/Edmonton Asia/Chongqing=Asia/Shanghai Asia/Harbin=Asia/Shanghai Asia/Istanbul=Europe/Istanbul Asia/Kashgar=Asia/Urumqi
        Asia/Tel_Aviv=Asia/Jerusalem Asia/Yangon=Asia/Rangoon Atlantic/Jan_Mayen=Europe/Oslo Australia/Canberra=Australia/Sydney Australia/Currie=Australia/Hobart
        Australia/Yancowinna=Australia/Broken_Hill Europe/Belfast=Europe/London Europe/Kyiv=Europe/Kiev Europe/Nicosia=Asia/Nicosia Europe/Tiraspol=Europe/Chisinau
        Pacific/Johnston=Pacific/Honolulu Pacific/Samoa=Pacific/Pago_Pago Pacific/Yap=Pacific/Chuuk
        """);

    [GeneratedRegex("^[a-z]{2,3}_[A-Z]{2}(?![A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex Locale();

    /// <summary>Ce fuseau, sous le nom que connaît Agama ; « UTC » s'il l'ignore.</summary>
    public static string Zone(string? zone)
    {
        var name = zone?.Trim() ?? string.Empty;
        if (Zones.Contains(name))
        {
            return name;
        }

        var current = LinuxTimeZoneNames.CurrentOf(name);
        return Zones.Contains(current) ? current : Exceptions.GetValueOrDefault(current, Utc);
    }

    /// <summary>« fr_FR.UTF-8 » : Agama n'a que des langues avec un pays, en UTF-8.</summary>
    public static string Language(string? language) => (Locale().Match(language?.Trim() ?? string.Empty) is { Success: true } match ? match.Value : "en_US") + ".UTF-8";

    /// <summary>« fr(oss) » : une seule disposition, la première.</summary>
    public static string Keyboard(string? layout, string? variant)
    {
        var name = First(layout) is { Length: > 0 } first ? first : "us";
        return First(variant) is { Length: > 0 } own && !string.IsNullOrWhiteSpace(layout) ? $"{name}({own})" : name;

        static string First(string? list) => (list ?? string.Empty).Split(',')[0].Trim();
    }
}
