using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Deployment.Wds;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    private sealed partial class Checker
    {
        /// <summary>Démarrage réseau (<c>deployment.pxe</c>).</summary>
        private void CheckPxe()
        {
            if (Deploy?.Pxe is not { Enabled: true } pxe)
            {
                return;
            }

            const string root = "deployment.pxe";
            if (pxe.DhcpServers == DhcpServerKinds.None)
            {
                Warning("NTL-PXE-101", root + ".dhcpServers", "Aucun serveur DHCP choisi : aucune configuration n'est écrite.");
            }

            if (PxeSettings.ServerOf(pxe, Fog) is not { } server)
            {
                Warning("NTL-PXE-102", root + ".serverAddress", "Serveur PXE inconnu : aucune configuration n'est écrite.");
            }
            else if (PxeNetwork.ParseIPv4(server) is null && (!WdsPlanner.HostName().IsMatch(server) || server.All(c => char.IsAsciiDigit(c) || c == '.')))
            {
                Error("NTL-PXE-103", root + ".serverAddress", $"Serveur PXE {Show(server)} : adresse IPv4 ou nom attendu.");
            }

            CheckPxeNetwork(pxe, root);
            CheckPxeWds(pxe);
            foreach (var (name, file) in new[]
            {
                (nameof(PxeOptions.BiosBootFile), pxe.BiosBootFile),
                (nameof(PxeOptions.UefiX64BootFile), pxe.UefiX64BootFile),
                (nameof(PxeOptions.UefiX86BootFile), pxe.UefiX86BootFile),
                (nameof(PxeOptions.UefiArm64BootFile), pxe.UefiArm64BootFile),
                (nameof(PxeOptions.IpxeBootFile), pxe.IpxeBootFile),
            })
            {
                if (Has(file) && !PxeSettings.IsBootFile(file))
                {
                    Error("NTL-PXE-107", root + "." + CamelCase(name), "Fichier de démarrage : 1 à 255 caractères, sans guillemet double.");
                }
            }

            if (Has(pxe.HttpBootUrl) && !PxeSettings.IsHttpUrl(pxe.HttpBootUrl))
            {
                Error("NTL-PXE-108", root + ".httpBootUrl", $"Adresse {Show(pxe.HttpBootUrl)} : http ou https attendu, sans paramètre.");
            }
        }

        /// <summary>Étendue et plage d'adresses.</summary>
        private void CheckPxeNetwork(PxeOptions pxe, string root)
        {
            bool Address(string? value, string path)
            {
                if (!Has(value) || PxeNetwork.ParseIPv4(value) is not null)
                {
                    return true;
                }

                Error("NTL-PXE-104", path, $"Adresse IPv4 attendue : {Show(value)}.");
                return false;
            }

            var valid = Address(pxe.Subnet, root + ".subnet")
                & Address(pxe.RangeStart, root + ".rangeStart")
                & Address(pxe.RangeEnd, root + ".rangeEnd")
                & Address(pxe.Gateway, root + ".gateway");
            foreach (var (i, server) in Items(pxe.DnsServers))
            {
                if (PxeNetwork.ParseIPv4(server) is null)
                {
                    Error("NTL-PXE-104", Index(root + ".dnsServers", i), $"Adresse IPv4 attendue : {Show(server)}.");
                }
            }

            if (PxeNetwork.ParseIPv4(pxe.SubnetMask) is not { } mask || !PxeNetwork.IsMask(mask))
            {
                Error("NTL-PXE-105", root + ".subnetMask", $"Masque de sous-réseau non valide : {Show(pxe.SubnetMask)}.");
                return;
            }

            if (!valid || (!Has(pxe.RangeStart) && !Has(pxe.RangeEnd)))
            {
                return;
            }

            if (PxeNetwork.Of(pxe.Subnet, pxe.SubnetMask) is not { } network || PxeNetwork.ParseIPv4(pxe.RangeStart) is not { } start || PxeNetwork.ParseIPv4(pxe.RangeEnd) is not { } end)
            {
                Warning("NTL-PXE-109", root + ".rangeStart", "La plage d'adresses est ignorée : réseau, début et fin sont nécessaires.");
            }
            else if (!network.Contains(start) || !network.Contains(end) || PxeNetwork.ToUInt32(start) > PxeNetwork.ToUInt32(end))
            {
                Error("NTL-PXE-106", root + ".rangeStart", $"Plage d'adresses hors du réseau {network.Network}/{Number(network.PrefixLength)} ou inversée.");
            }
        }
    }
}
