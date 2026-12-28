using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Text;
using Ntlike.Core.Presets;

namespace Ntlike.App.Services.Desktop;

/// <summary>Tableau des adresses d'un parc : un fichier .csv, une ligne par poste, le nom des colonnes en première ligne.</summary>
public static class NetworkTable
{
    /// <summary>Colonnes reconnues, sans accent, espace ni majuscule.</summary>
    private static readonly Dictionary<string, string> Columns = new(StringComparer.Ordinal)
    {
        ["poste"] = "computer", ["postes"] = "computer", ["ordinateur"] = "computer", ["nom"] = "computer", ["computer"] = "computer", ["computername"] = "computer", ["hostname"] = "computer", ["name"] = "computer",
        ["serie"] = "computer", ["numerodeserie"] = "computer", ["serial"] = "computer", ["serialnumber"] = "computer",
        ["mac"] = "card", ["adressemac"] = "card", ["macaddress"] = "card", ["carte"] = "card", ["match"] = "card",
        ["adresse"] = "address", ["adresses"] = "address", ["adresseip"] = "address", ["adressefixe"] = "address", ["ip"] = "address", ["ipv4"] = "address", ["address"] = "address", ["ipaddress"] = "address",
        ["masque"] = "mask", ["masquedesousreseau"] = "mask", ["prefixe"] = "mask", ["mask"] = "mask", ["netmask"] = "mask", ["subnetmask"] = "mask", ["prefix"] = "mask",
        ["passerelle"] = "gateway", ["passerelles"] = "gateway", ["gateway"] = "gateway",
        ["dns"] = "dns", ["serveurdns"] = "dns", ["serveursdns"] = "dns", ["dnsservers"] = "dns",
        ["suffixe"] = "suffix", ["suffixedns"] = "suffix", ["domaine"] = "suffix", ["dnssuffix"] = "suffix",
        ["vlan"] = "vlan",
    };

    /// <summary>Une carte par ligne ; vide quand la première ligne ne nomme ni les adresses ni les postes.</summary>
    /// <remarks>Une adresse MAC suffit à désigner le poste : son nom n'est alors pas exigé, un poste ne le connaît pas toujours à temps.</remarks>
    public static IReadOnlyList<NetworkAdapterAddition> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = text.TrimStart('\uFEFF').Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        if (lines.Count < 2)
        {
            return [];
        }

        var separator = new[] { ';', '\t', ',' }.MaxBy(s => lines[0].Count(c => c == s));
        var columns = Cells(lines[0], separator).Select(c => Columns.GetValueOrDefault(Simple(c))).ToList();
        if (!columns.Contains("address") || !(columns.Contains("computer") || columns.Contains("card")))
        {
            return [];
        }

        var cards = new List<NetworkAdapterAddition>();
        foreach (var line in lines.Skip(1))
        {
            var cells = Cells(line, separator);
            List<string> Values(string column) => columns
                .Select((name, i) => name == column && i < cells.Count ? cells[i] : string.Empty)
                .Where(v => v.Length > 0)
                .ToList();
            List<string> Words(string column) => Values(column).SelectMany(v => v.Split([' ', ',', ';', '|'], StringSplitOptions.RemoveEmptyEntries)).ToList();
            var card = Values("card").FirstOrDefault();
            var computers = card is null ? Values("computer") : [];
            var length = Length(Words("mask").FirstOrDefault());
            var addresses = Words("address").Select(a => a.Contains('/', StringComparison.Ordinal) || a.Contains(':', StringComparison.Ordinal) ? a : a + length).ToList();
            if (card is null && computers.Count == 0)
            {
                continue;
            }

            cards.Add(new NetworkAdapterAddition
            {
                Match = card,
                Computers = computers.Take(1).ToList(),
                Dhcp = addresses.Count == 0,
                Addresses = addresses,
                Gateways = Words("gateway"),
                DnsServers = Words("dns"),
                DnsSuffix = Values("suffix").FirstOrDefault(),
                Vlan = int.TryParse(Values("vlan").FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var vlan) ? vlan : null,
            });
        }

        return cards;
    }

    /// <summary><c>/24</c> pour <c>255.255.255.0</c>, <c>24</c> ou <c>/24</c> ; vide sans masque.</summary>
    private static string Length(string? mask)
    {
        var text = mask?.TrimStart('/');
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        if (!text.Contains('.', StringComparison.Ordinal) || !IPAddress.TryParse(text, out var address) || address.AddressFamily != AddressFamily.InterNetwork)
        {
            return "/" + text;
        }

        // Un masque dont les bits ne se suivent pas est rendu tel quel : la remarque du champ le montrera.
        var bits = address.GetAddressBytes().Aggregate(0u, (value, b) => (value << 8) | b);
        var length = BitOperations.LeadingZeroCount(~bits);
        return "/" + (length == BitOperations.PopCount(bits) ? length.ToString(CultureInfo.InvariantCulture) : text);
    }

    private static List<string> Cells(string line, char separator)
    {
        var cells = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        foreach (var c in line)
        {
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (c == separator && !quoted)
            {
                cells.Add(cell.ToString().Trim());
                cell.Clear();
            }
            else
            {
                cell.Append(c);
            }
        }

        cells.Add(cell.ToString().Trim());
        return cells;
    }

    private static string Simple(string text) => string.Concat(text.Normalize(NormalizationForm.FormD).Where(char.IsAsciiLetterOrDigit)).ToLowerInvariant();
}
