using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Additions;

/// <summary>Lignes du fichier <c>hosts</c>.</summary>
internal static partial class HostsFile
{
    public static bool IsAddress(string? value) =>
        value is not null
        && IPAddress.TryParse(value.Trim(), out var address)
        && (address.AddressFamily == AddressFamily.InterNetworkV6 || value.Count(c => c == '.') == 3);

    /// <summary>Nom sans espace ni commentaire, 255 caractères au plus.</summary>
    public static bool IsName(string? value) => value is not null && NamePattern().IsMatch(value.Trim());

    /// <summary>Couples adresse et nom, dans l'ordre, sans doublon.</summary>
    public static IReadOnlyList<(string Address, string Name)> Pairs(IEnumerable<HostsEntry> entries) =>
        entries.SelectMany(e => e.Names.Select(n => (Address: e.Address.Trim(), Name: n.Trim())))
            .DistinctBy(p => (p.Address.ToUpperInvariant(), p.Name.ToUpperInvariant()))
            .ToList();

    [GeneratedRegex(@"^[^\s#\p{C}]{1,255}$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}
