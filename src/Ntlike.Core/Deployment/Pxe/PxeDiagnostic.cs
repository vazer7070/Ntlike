using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Deployment.Pxe;

public enum PxeCheckStatus
{
    Ok,
    Warning,
    Error,
}

/// <summary>Verdict d'un point vérifié : une ligne, et son remède s'il en faut un.</summary>
/// <param name="Status">Résultat.</param>
/// <param name="Subject">Point vérifié (DHCP, BIOS, TFTP…).</param>
/// <param name="Message">Constat.</param>
/// <param name="Remedy">Remède, ou null.</param>
public sealed record PxeCheck(PxeCheckStatus Status, string Subject, string Message, string? Remedy = null);

/// <summary>Fichier qu'un poste chargerait, d'après l'ensemble des réponses reçues.</summary>
/// <param name="Client">Poste.</param>
/// <param name="Server">Serveur du fichier.</param>
/// <param name="File">Fichier, ou null si aucun n'est annoncé.</param>
/// <param name="Source">Serveur DHCP ou proxyDHCP qui l'annonce.</param>
/// <param name="Answered">Le poste a reçu au moins une réponse.</param>
public sealed record PxeBootTarget(PxeProbeClient Client, string? Server, string? File, string? Source, bool Answered)
{
    /// <summary>Adresse web du fichier, si ce n'est pas un fichier TFTP.</summary>
    public Uri? HttpAddress =>
        Uri.TryCreate(File, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? uri : null;

    /// <summary>Choix du firmware : un proxyDHCP l'emporte sur le serveur DHCP, puis la première réponse l'emporte.</summary>
    public static PxeBootTarget Select(PxeProbeClient client, IEnumerable<PxeOffer> offers)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(offers);
        var own = offers.Where(o => o.Client == client).ToList();
        var chosen = own.FirstOrDefault(o => o.Packet is { IsProxyOffer: true, BootFile: not null })
            ?? own.FirstOrDefault(o => o.Packet.BootFile is not null && (!client.Http || o.Packet.VendorClass?.StartsWith("HTTPClient", StringComparison.Ordinal) == true));
        return new PxeBootTarget(client, chosen?.Packet.BootServer, chosen?.Packet.BootFile, chosen?.Server, own.Count > 0);
    }
}

/// <summary>Décisions du diagnostic, sans réseau.</summary>
public static partial class PxeDiagnostic
{
    /// <summary>Fichiers de FOG non signés pour Secure Boot.</summary>
    private static readonly string[] UnsignedFiles = ["snponly.efi", "ipxe.efi", "snp.efi", "intel.efi", "realtek.efi", "ncm--ecm--axge.efi"];

    /// <summary>Ce fichier de FOG n'est pas signé : Secure Boot le refuse.</summary>
    internal static bool IsUnsigned(string file) =>
        UnsignedFiles.Contains(file.Replace('\\', '/').Split('/')[^1], StringComparer.OrdinalIgnoreCase) && !file.StartsWith("secureboot", StringComparison.OrdinalIgnoreCase);

    public static PxeCheck Unresolved(string server) =>
        new(PxeCheckStatus.Error, "Serveur", $"Nom introuvable : {server}.", "Corrigez le DNS, ou indiquez l'adresse IP du serveur.");

    public static PxeCheck PortUnavailable(string reason) =>
        new(PxeCheckStatus.Error, "DHCP", "Port UDP 68 indisponible : " + reason, "Lancez NTLike en administrateur.");

    internal static PxeCheck InterfacesUnavailable(string reason) =>
        new(PxeCheckStatus.Error, "Carte réseau", $"Lecture des interfaces réseau impossible. {reason}",
            "Vérifiez que la carte est toujours disponible et que le système autorise la lecture des interfaces.");

    internal static PxeCheck ProxyUnavailable(System.Net.IPAddress server, string reason) =>
        new(PxeCheckStatus.Error, "proxyDHCP", $"Impossible d’interroger le serveur de démarrage {server}. {reason}",
            "Vérifiez la liaison avec le serveur proxyDHCP et son port UDP 4011.");

    /// <summary>Aucune carte n'a pu envoyer la demande.</summary>
    public static PxeCheck NetworkUnavailable(string reason) =>
        new(PxeCheckStatus.Error, "DHCP", "Demande non envoyée : " + reason, "Vérifiez la carte réseau et la route par défaut de ce poste.");

    /// <summary>Serveurs qui ont répondu, tous postes confondus.</summary>
    public static IEnumerable<PxeCheck> Servers(IReadOnlyList<PxeOffer> offers, IReadOnlyList<PxeProbeClient> clients)
    {
        ArgumentNullException.ThrowIfNull(offers);
        ArgumentNullException.ThrowIfNull(clients);
        if (offers.Count == 0)
        {
            yield return new PxeCheck(PxeCheckStatus.Error, "DHCP", "Aucune réponse.", "Vérifiez le serveur DHCP, le relais du VLAN et le pare-feu de ce poste (UDP 68).");
            yield break;
        }

        var addresses = offers.Where(o => !o.Packet.YourAddress.Equals(System.Net.IPAddress.Any)).Select(o => o.Server).Distinct().ToList();
        var proxies = offers.Where(o => o.Packet.IsProxyOffer).Select(o => o.Server).Distinct().ToList();
        if (addresses.Count == 0)
        {
            yield return new PxeCheck(PxeCheckStatus.Error, "DHCP", "Aucune adresse proposée, seulement un proxyDHCP.", "Vérifiez le serveur DHCP ou le relais du VLAN.");
        }
        else if (addresses.Count > 1)
        {
            yield return new PxeCheck(PxeCheckStatus.Warning, "DHCP", $"{addresses.Count} serveurs répondent : {string.Join(", ", addresses)}.", "Hors basculement voulu, n'en gardez qu'un ; tous doivent annoncer le même fichier.");
        }
        else
        {
            yield return new PxeCheck(PxeCheckStatus.Ok, "DHCP", $"Réponse de {addresses[0]}.");
        }

        if (proxies.Count > 1)
        {
            yield return new PxeCheck(PxeCheckStatus.Warning, "proxyDHCP", $"{proxies.Count} serveurs répondent : {string.Join(", ", proxies)}.", "N'en gardez qu'un : le poste prend le premier.");
        }
        else if (proxies.Count == 1)
        {
            yield return new PxeCheck(PxeCheckStatus.Ok, "proxyDHCP", $"Réponse de {proxies[0]}.");
        }

        // Des serveurs qui se contredisent : le résultat change d'un démarrage à l'autre.
        foreach (var client in clients)
        {
            var choices = offers.Where(o => o.Client == client && o.Packet.BootFile is not null)
                .GroupBy(o => o.Packet.IsProxyOffer)
                .OrderByDescending(g => g.Key)
                .FirstOrDefault()?
                .GroupBy(o => $"{o.Packet.BootServer}/{o.Packet.BootFile}")
                .Select(g => $"{g.Key} ({g.First().Server})")
                .ToList();
            if (choices is { Count: > 1 })
            {
                yield return new PxeCheck(PxeCheckStatus.Warning, client.Name, "Réponses contradictoires : " + string.Join(", ", choices) + ".", "Donnez les mêmes options 66 et 67 sur chaque serveur.");
            }
        }

        foreach (var server in offers.Where(o => o.Packet is { AnnouncesBootServer: true, IsProxyOffer: false, BootFile: null } && !offers.Any(a => a.Client == o.Client && a.Packet.IsProxyOffer && a.Packet.BootFile is not null))
            .Select(o => o.Server).Distinct())
        {
            yield return new PxeCheck(PxeCheckStatus.Error, "Option 60", $"{server} se dit serveur PXE, mais son port 4011 ne répond pas.", "Retirez l'option 60 (PXEClient) du serveur DHCP.");
        }
    }

    /// <summary>Fichier annoncé à chaque poste.</summary>
    public static IEnumerable<PxeCheck> Targets(IReadOnlyList<PxeBootTarget> targets, IReadOnlyList<string> expectedServers, string? expectedName)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(expectedServers);
        if (targets.All(t => !t.Answered))
        {
            yield break;
        }

        var firmware = targets.Where(t => !t.Client.IsIpxe && t.File is not null).Select(t => t.File!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var target in targets)
        {
            var subject = target.Client.Name;
            if (target.File is not { } file)
            {
                yield return new PxeCheck(
                    target.Client.Http ? PxeCheckStatus.Warning : PxeCheckStatus.Error,
                    subject,
                    target.Answered ? "Aucun fichier de démarrage annoncé." : "Aucune réponse à ce type de poste.",
                    "Appliquez la configuration DHCP du dossier PXE.");
                continue;
            }

            if (target.Client is { IsIpxe: true, Architecture: not 0 } && firmware.Contains(file))
            {
                yield return new PxeCheck(PxeCheckStatus.Error, subject, $"Reçoit encore {file} : iPXE se recharge en boucle.", "Donnez default.ipxe à la classe d'utilisateur iPXE.");
                continue;
            }

            if (WrongType(target.Client, file) is { } wrong)
            {
                yield return new PxeCheck(PxeCheckStatus.Error, subject, $"{file} : {wrong}.", "Séparez les postes par architecture (option 93).");
                continue;
            }

            if (target.HttpAddress is null && expectedServers.Count > 0 && target.Server is { } server && !expectedServers.Contains(server)
                && !string.Equals(server, expectedName, StringComparison.OrdinalIgnoreCase))
            {
                yield return new PxeCheck(PxeCheckStatus.Error, subject, $"Envoyé vers {server} au lieu de {expectedName ?? expectedServers[0]}.", $"Corrigez l'option 66 (next-server) sur {target.Source}.");
                continue;
            }

            if (target.Client.Kind is PxeClientKind.UefiX64 or PxeClientKind.UefiArm64 && IsUnsigned(file))
            {
                var signed = target.Client.Kind == PxeClientKind.UefiX64 ? PxeBootFiles.FogUefiX64 : PxeBootFiles.FogUefiArm64;
                yield return new PxeCheck(PxeCheckStatus.Warning, subject, $"{file} n'est pas signé : Secure Boot le refuse.", $"Annoncez {signed}, ou désactivez Secure Boot.");
                continue;
            }

            yield return new PxeCheck(PxeCheckStatus.Ok, subject, target.HttpAddress is null ? $"{file} sur {target.Server}." : file);
        }
    }

    /// <summary>Lecture du fichier annoncé.</summary>
    public static IEnumerable<PxeCheck> File(PxeBootTarget target, PxeFileResult result)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(result);
        var subject = target.HttpAddress is null ? "TFTP" : "HTTP";
        if (result.TimedOut)
        {
            yield return new PxeCheck(PxeCheckStatus.Error, subject, $"{result.Source} : aucune réponse.", target.HttpAddress is null
                ? "Démarrez le service TFTP, ouvrez UDP 69, et autorisez NTLike dans le pare-feu de ce poste."
                : "Vérifiez le serveur web et son pare-feu.");
            yield break;
        }

        if (result.Error is { } error)
        {
            yield return new PxeCheck(PxeCheckStatus.Error, subject, $"{result.Source} : {error}", "Vérifiez le nom du fichier et sa présence sur le serveur.");
            yield break;
        }

        if (WrongContent(target.Client, result.Head) is { } wrong)
        {
            yield return new PxeCheck(PxeCheckStatus.Error, subject, $"{result.Source} : {wrong}.", "Annoncez le fichier de cette architecture.");
            yield break;
        }

        var speed = result.Duration.TotalSeconds > 0 ? result.Size / result.Duration.TotalSeconds : double.MaxValue;
        var text = $"{result.Source} : {Size(result.Size)} en {result.Duration.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture)} ms"
            + (result.BlockSize > 0 ? $", blocs de {result.BlockSize}." : ".");
        yield return result.Size > 200_000 && speed < 200_000
            ? new PxeCheck(PxeCheckStatus.Warning, subject, text, "Transfert lent : vérifiez la duplex du port, la latence et la fragmentation.")
            : new PxeCheck(PxeCheckStatus.Ok, subject, text);
    }

    /// <summary>Page <c>boot.php</c> que charge iPXE, et son certificat.</summary>
    /// <param name="page">Lecture de la page.</param>
    /// <param name="microsoftChain">Le fichier de démarrage vient de la chaîne signée par Microsoft (<c>secureboot/</c>).</param>
    /// <param name="now">Heure courante.</param>
    public static IEnumerable<PxeCheck> Script(PxeFileResult page, bool microsoftChain, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.CertificateExpires is { } expires)
        {
            var days = (int)Math.Floor((expires - now).TotalDays);
            if (days < 0)
            {
                yield return new PxeCheck(PxeCheckStatus.Error, "Certificat", $"Expiré depuis le {expires.LocalDateTime.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}.", "Renouvelez le certificat du serveur FOG.");
            }
            else if (page.PrivateCertificate && microsoftChain)
            {
                yield return new PxeCheck(PxeCheckStatus.Error, "Certificat", "Autorité privée : l'iPXE de secureboot/ la refuse.", "Annoncez secureboot-local/snponly-shimx64.efi, ou passez le démarrage réseau en HTTP.");
            }
            else if (days <= 30)
            {
                yield return new PxeCheck(PxeCheckStatus.Warning, "Certificat", $"Expire dans {days} jours.", "Renouvelez le certificat du serveur FOG.");
            }
            else
            {
                yield return new PxeCheck(PxeCheckStatus.Ok, "Certificat", $"Valide jusqu'au {expires.LocalDateTime.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}.");
            }
        }

        if (page.TimedOut)
        {
            yield return new PxeCheck(PxeCheckStatus.Error, "FOG", $"{page.Source} : aucune réponse.", "Démarrez le serveur web de FOG et ouvrez son port.");
        }
        else if (page.Error is { } error)
        {
            yield return new PxeCheck(PxeCheckStatus.Error, "FOG", $"{page.Source} : {error}", page.PrivateCertificate ? "Renseignez l'empreinte de l'autorité de FOG." : "Vérifiez l'adresse web de FOG.");
        }
        else if (!StartsWithIpxe(page.Head))
        {
            yield return new PxeCheck(PxeCheckStatus.Error, "FOG", $"{page.Source} : la réponse n'est pas un script iPXE.", "Vérifiez l'adresse web de FOG et ses redirections.");
        }
        else
        {
            yield return new PxeCheck(PxeCheckStatus.Ok, "FOG", $"{page.Source} répond en {page.Duration.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture)} ms.");
        }
    }

    /// <summary>Adresse de <c>boot.php</c> dans un script iPXE, ou null.</summary>
    public static Uri? ScriptAddress(ReadOnlySpan<byte> script)
    {
        var match = BootScriptPattern().Match(Encoding.UTF8.GetString(script));
        return match.Success && Uri.TryCreate(match.Value, UriKind.Absolute, out var uri) ? uri : null;
    }

    /// <summary>Adresse web enchaînée par le script que NTLike donne à WDS, ou null.</summary>
    internal static Uri? ChainedAddress(ReadOnlySpan<byte> script)
    {
        var match = ChainedScriptPattern().Match(Encoding.UTF8.GetString(script));
        return match.Success && Uri.TryCreate(match.Groups[1].Value, UriKind.Absolute, out var uri) ? uri : null;
    }

    internal static bool StartsWithIpxe(ReadOnlySpan<byte> head) => Encoding.UTF8.GetString(head[..Math.Min(head.Length, 64)]).TrimStart('\uFEFF', ' ', '\r', '\n').StartsWith("#!ipxe", StringComparison.Ordinal);

    private static string? WrongType(PxeProbeClient client, string file)
    {
        var efi = file.EndsWith(".efi", StringComparison.OrdinalIgnoreCase);
        var bios = file.EndsWith(".kpxe", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".kkpxe", StringComparison.OrdinalIgnoreCase)
            || file.EndsWith(".pxe", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".0", StringComparison.Ordinal);
        return client.Kind switch
        {
            PxeClientKind.Bios when efi => "fichier UEFI pour un poste BIOS",
            PxeClientKind.UefiX64 or PxeClientKind.UefiX86 or PxeClientKind.UefiArm64 when bios => "fichier BIOS pour un poste UEFI",
            _ => null,
        };
    }

    /// <summary>Un exécutable UEFI porte son architecture dans son en-tête PE.</summary>
    private static string? WrongContent(PxeProbeClient client, ReadOnlySpan<byte> head)
    {
        if (client.IsIpxe)
        {
            return StartsWithIpxe(head) || IsExecutable(head) ? null : "ce n'est pas un script iPXE";
        }

        var machine = MachineOf(head);
        return client.Kind switch
        {
            PxeClientKind.Bios => machine is null ? null : "exécutable UEFI pour un poste BIOS",
            _ when machine is null => "ce n'est pas un exécutable UEFI",
            PxeClientKind.UefiX64 when machine != 0x8664 => "ce n'est pas un exécutable x64",
            PxeClientKind.UefiArm64 when machine != 0xAA64 => "ce n'est pas un exécutable ARM64",
            PxeClientKind.UefiX86 when machine != 0x014C => "ce n'est pas un exécutable 32 bits",
            _ => null,
        };
    }

    private static bool IsExecutable(ReadOnlySpan<byte> head) => head is [(byte)'M', (byte)'Z', ..];

    private static ushort? MachineOf(ReadOnlySpan<byte> head)
    {
        if (!IsExecutable(head) || head.Length < 64)
        {
            return null;
        }

        var offset = BinaryPrimitives.ReadInt32LittleEndian(head[60..]);
        return offset > 0 && offset <= head.Length - 6 && head.Slice(offset, 4).SequenceEqual("PE\0\0"u8)
            ? BinaryPrimitives.ReadUInt16LittleEndian(head[(offset + 4)..])
            : null;
    }

    private static string Size(long bytes) => bytes < 10_240 ? $"{bytes} octets" : $"{(bytes / 1024).ToString("N0", CultureInfo.GetCultureInfo("fr-FR"))} Ko";

    [GeneratedRegex(@"https?://[^\s#""']+/boot\.php", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex BootScriptPattern();

    [GeneratedRegex(@"^set ntl-script (https?://\S+)\s*$", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex ChainedScriptPattern();
}
