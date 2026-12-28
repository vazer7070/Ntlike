using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Network;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Additions;

/// <summary>Cartes réseau, proxy et lecteurs réseau.</summary>
internal static partial class AdditionChecks
{
    public static IEnumerable<ValidationIssue> Adapter(NetworkAdapterAddition item, string path)
    {
        if (NetworkAdapters.IsBadMac(item.Match) || HasControl(item.Match))
        {
            yield return Error(AdditionPresetIssues.AdapterMatch, path + ".match", $"Adresse MAC invalide : {Quote(item.Match)}.", "Forme attendue : 00-11-22-33-44-55. Un nom ou un motif (Ethernet*) convient aussi.");
        }

        foreach (var address in item.Addresses ?? [])
        {
            if (!LinuxNetworkAddress.IsPrefix(address?.Trim()))
            {
                yield return Error(AdditionPresetIssues.AdapterAddress, path + ".addresses", $"Adresse avec préfixe attendue (192.168.1.10/24) : {Quote(address)}.");
            }
        }

        foreach (var (property, what, values) in new[] { ("gateways", "Passerelle", item.Gateways), ("dnsServers", "Serveur DNS", item.DnsServers) })
        {
            foreach (var address in values ?? [])
            {
                if (!LinuxNetworkAddress.IsIp(address?.Trim()))
                {
                    yield return Error(AdditionPresetIssues.AdapterServer, path + "." + property, $"{what} : adresse IP attendue, {Quote(address)} reçu.");
                }
            }
        }

        if (Has(item.DnsSuffix) && !DnsName().IsMatch(item.DnsSuffix!.Trim()))
        {
            yield return Error(AdditionPresetIssues.AdapterText, path + ".dnsSuffix", $"Suffixe DNS invalide : {Quote(item.DnsSuffix)}.");
        }

        if (Has(item.NewName) && (item.NewName!.Trim().Length > 255 || item.NewName.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0 || HasControl(item.NewName)))
        {
            yield return Error(AdditionPresetIssues.AdapterText, path + ".newName", $"Nom de carte invalide : {Quote(item.NewName)}.", "Caractères interdits : \\ / : * ? \" < > |");
        }

        if ((item.Computers ?? []).Any(c => !Has(c) || HasControl(c)))
        {
            yield return Error(AdditionPresetIssues.AdapterText, path + ".computers", "Poste sans nom.");
        }

        foreach (var (property, what, value, from, to) in new[] { ("metric", "Métrique", item.Metric, 1, 9999), ("mtu", "MTU", item.Mtu, 576, 65535), ("vlan", "VLAN", item.Vlan, 1, 4094) })
        {
            if (value is { } number && (number < from || number > to))
            {
                yield return Error(AdditionPresetIssues.AdapterNumber, path + "." + property, string.Create(CultureInfo.InvariantCulture, $"{what} de {from} à {to} attendu : {number}."));
            }
        }

        var subnets = (item.Addresses ?? []).Where(a => LinuxNetworkAddress.IsPrefix(a?.Trim())).Select(NetworkAdapters.Split).ToList();
        foreach (var gateway in (item.Gateways ?? []).Where(g => LinuxNetworkAddress.IsIp(g?.Trim())))
        {
            var address = IPAddress.Parse(gateway.Trim());
            var sameFamily = subnets.Where(s => s.Address.AddressFamily == address.AddressFamily).ToList();
            if (!address.IsIPv6LinkLocal && sameFamily.Count > 0 && !(item.Dhcp && NetworkAdapters.IsIpv4(address)) && !sameFamily.Any(s => NetworkAdapters.Contains(s, address)))
            {
                yield return Warning(AdditionPresetIssues.AdapterGateway, path + ".gateways", $"Passerelle hors du réseau de la carte : {Quote(gateway)}.");
            }
        }

        var ignored = item.DisableIpv6 ? new[] { ("addresses", item.Addresses), ("gateways", item.Gateways), ("dnsServers", item.DnsServers) } : [];
        foreach (var (property, values) in ignored)
        {
            if ((values ?? []).FirstOrDefault(LinuxNetworkAddress.IsIpv6) is { } address)
            {
                yield return Warning(AdditionPresetIssues.AdapterIpv6Disabled, path + "." + property, $"Adresse ignorée, IPv6 est désactivé sur la carte : {Quote(address)}.");
            }
        }

        // Un seul poste : son adresse MAC, ou un nom ou un numéro de série sans motif.
        var single = NetworkAdapters.Mac(item.Match) is not null || (item.Computers is { Count: 1 } && Has(item.Computers[0]) && !NetworkAdapters.IsPattern(item.Computers[0]));
        if (subnets.Count > 0 && !single)
        {
            yield return Warning(
                AdditionPresetIssues.AdapterSharedAddress,
                path + ".addresses",
                item.Computers is { Count: > 0 } ? "La même adresse fixe sera donnée à plusieurs postes." : "La même adresse fixe sera donnée à tous les postes.",
                "Désignez la carte par son adresse MAC, ou faites une ligne par poste.");
        }
    }

    /// <summary>Contrôles entre les cartes, le domaine et les fragments du fichier de réponses.</summary>
    public static IEnumerable<ValidationIssue> AdaptersTogether(Preset preset, string path)
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var addresses = new HashSet<IPAddress>();
        var answers = preset.Unattend is { Enabled: true } unattend && !Has(unattend.CustomAnswerFile);
        AnsweredAdapters? answered = null;
        var items = preset.Additions.NetworkAdapters ?? [];
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is not { Enabled: true } item)
            {
                continue;
            }

            var property = $"{path}[{i.ToString(CultureInfo.InvariantCulture)}].match";
            var match = NetworkAdapters.Mac(item.Match) ?? item.Match?.Trim() ?? string.Empty;
            if (!known.Add(match + "|" + string.Join('|', (item.Computers ?? []).Order(StringComparer.OrdinalIgnoreCase))) && match.Length > 0 && !NetworkAdapters.IsPattern(match))
            {
                yield return Warning(AdditionPresetIssues.AdapterDuplicate, property, $"Carte déjà réglée plus haut : {Quote(match)}.", "Seule la première ligne qui désigne une carte s'applique.");
            }

            foreach (var address in (item.Addresses ?? []).Where(a => LinuxNetworkAddress.IsPrefix(a?.Trim())))
            {
                if (!addresses.Add(NetworkAdapters.Split(address).Address))
                {
                    yield return Warning(AdditionPresetIssues.AdapterSameAddress, $"{path}[{i.ToString(CultureInfo.InvariantCulture)}].addresses", $"Adresse déjà donnée plus haut : {Quote(address)}.");
                }
            }

            if (!answers)
            {
                continue;
            }

            var identifier = NetworkAdapters.Identifier(item);
            if (identifier is null && NetworkAdapters.ChangesAddress(item) && NetworkAdapters.JoinsBeforeScripts(preset.Domain is { } join ? Domain.DomainPlanner.EffectiveJoin(preset.Unattend, join) : null))
            {
                yield return Warning(
                    AdditionPresetIssues.AdapterAfterJoin,
                    property,
                    "Le fichier de réponses joint le domaine avant de régler cette carte.",
                    "Désignez la carte par son nom exact ou son adresse MAC, sans limiter les postes, ou joignez le domaine après l'installation.");
            }

            answered ??= NetworkAdapters.Answered(preset.Unattend);
            if (match.Length > 0 && new[] { answered.Addresses, answered.Dns, answered.NetBios }.Any(l => l.Contains(match, StringComparer.OrdinalIgnoreCase)))
            {
                yield return Warning(AdditionPresetIssues.AdapterFragment, property, $"Carte déjà réglée par un fragment du fichier de réponses, qui l'emporte : {Quote(match)}.");
            }
        }
    }

    public static IEnumerable<ValidationIssue> Proxy(ProxyAddition item, string path)
    {
        if (Has(item.Server) && !ProxyServers().IsMatch(item.Server!.Trim()))
        {
            yield return Error(AdditionPresetIssues.ProxyServer, path + ".server", $"Proxy invalide : {Quote(item.Server)}.", "Forme attendue : proxy:3128, ou http=proxy:3128;https=proxy:3129.");
        }

        if (Has(item.AutoConfigUrl) && !(Uri.TryCreate(item.AutoConfigUrl!.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "file"))
        {
            yield return Error(AdditionPresetIssues.ProxyAutoConfig, path + ".autoConfigUrl", $"Adresse du script de configuration invalide : {Quote(item.AutoConfigUrl)}.");
        }

        var exceptions = item.Exceptions ?? [];
        if (exceptions.FirstOrDefault(e => !Has(e) || e.Trim().Any(c => c is ';' or '"' || char.IsWhiteSpace(c) || char.IsControl(c))) is { } wrong)
        {
            yield return Error(AdditionPresetIssues.ProxyExceptions, path + ".exceptions", $"Exception invalide : {Quote(wrong)}.");
        }

        if (exceptions.Count > 0 && !Has(item.Server))
        {
            yield return Warning(AdditionPresetIssues.ProxyExceptionsUseless, path + ".exceptions", "Exceptions sans effet : aucun proxy.");
        }
    }

    public static IEnumerable<ValidationIssue> Drive(NetworkDriveAddition item, string path)
    {
        var letter = NetworkDrives.Letter(item.Letter);
        if (letter is null)
        {
            yield return Error(AdditionPresetIssues.DriveLetter, path + ".letter", $"Lettre de lecteur attendue, {Quote(item.Letter)} reçu.");
        }
        else if (letter is 'C' or 'D')
        {
            yield return Warning(AdditionPresetIssues.DriveLetterUsed, path + ".letter", $"{letter}: est d'habitude un disque du poste, qui ne sera pas remplacé.");
        }

        if (!NetworkDrives.IsPath(item.Path))
        {
            yield return Error(AdditionPresetIssues.DrivePath, path + ".path", $"Dossier partagé attendu (\\\\serveur\\partage) : {Quote(item.Path)}.");
        }

        var hasPassword = item.Password is { IsEmpty: false };
        if (Has(item.Account) != hasPassword)
        {
            yield return hasPassword
                ? Warning(AdditionPresetIssues.DriveAccount, path + ".account", "Mot de passe ignoré : aucun compte.")
                : Warning(AdditionPresetIssues.DriveAccount, path + ".password", $"Mot de passe de {Quote(item.Account)} vide.");
        }
        else if (hasPassword)
        {
            yield return Warning(
                AdditionPresetIssues.DrivePasswordReadable,
                path + ".password",
                $"Le mot de passe de {Quote(item.Account)} pourra être lu par les utilisateurs du poste.",
                "Chaque session doit pouvoir s'en servir. Laissez le compte vide pour que chacun se connecte avec le sien.");
        }

        if (Has(item.Account) && item.Mode == NetworkDriveMode.Once)
        {
            yield return Warning(AdditionPresetIssues.DriveOnceAccount, path + ".mode", "Windows redemandera ce mot de passe à la session suivante.", "Avec un compte commun, choisissez « À chaque session ».");
        }
    }

    /// <summary>Une lettre ne sert qu'une fois ; Windows n'accepte qu'un compte par serveur et par session.</summary>
    public static IEnumerable<ValidationIssue> DrivesTogether(IReadOnlyList<NetworkDriveAddition>? items, string path)
    {
        var letters = new HashSet<char>();
        var accounts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < (items?.Count ?? 0); i++)
        {
            if (items![i] is not { Enabled: true } item)
            {
                continue;
            }

            var property = $"{path}[{i.ToString(CultureInfo.InvariantCulture)}]";
            if (NetworkDrives.Letter(item.Letter) is { } letter && !letters.Add(letter))
            {
                yield return Warning(AdditionPresetIssues.DriveDuplicate, property + ".letter", $"{letter}: sert déjà plus haut, ce lecteur est ignoré.");
            }

            if (NetworkDrives.Server(item.Path) is { } server)
            {
                var account = item.Account?.Trim() ?? string.Empty;
                if (!accounts.TryAdd(server, account) && !accounts[server].Equals(account, StringComparison.OrdinalIgnoreCase))
                {
                    yield return Warning(AdditionPresetIssues.DriveServerAccounts, property + ".account", $"Windows refuse deux comptes sur le même serveur : {Quote(server)}.");
                }
            }
        }
    }

    private static bool HasControl(string? value) => value?.Any(char.IsControl) == true;

    [GeneratedRegex(@"^[\p{L}\p{N}_]([\p{L}\p{N}_-]*[\p{L}\p{N}_])?(\.[\p{L}\p{N}_]([\p{L}\p{N}_-]*[\p{L}\p{N}_])?)*$", RegexOptions.CultureInvariant)]
    private static partial Regex DnsName();

    /// <summary><c>proxy:3128</c>, <c>http://proxy:3128</c>, <c>[::1]:3128</c>, ou une adresse par protocole.</summary>
    [GeneratedRegex(@"^(([a-z]+=)?([a-z][a-z0-9]*://)?(\[[0-9A-Fa-f:]+\]|[\p{L}\p{N}._-]+)(:[0-9]{1,5})?/?)(;(([a-z]+=)([a-z][a-z0-9]*://)?(\[[0-9A-Fa-f:]+\]|[\p{L}\p{N}._-]+)(:[0-9]{1,5})?/?))*;?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProxyServers();
}
