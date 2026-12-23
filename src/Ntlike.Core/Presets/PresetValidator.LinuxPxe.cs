using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Deployment.Wds;
using Ntlike.Core.Linux.Deployment.Network;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    private sealed partial class Checker
    {
        /// <summary>Installation par le réseau de l'image Linux (<c>deployment.pxe.linux</c>).</summary>
        private void CheckLinuxPxe()
        {
            if (!LinuxNetworkSettings.IsRequested(P))
            {
                return;
            }

            const string root = "deployment.pxe.linux";
            var options = Deploy!.Pxe.Linux;
            if (!Has(options.Url) && PxeSettings.ServerOf(Deploy.Pxe, Fog) is null)
            {
                Warning("NTL-PXE-121", root + ".url", "Serveur inconnu : aucun fichier d'installation n'est écrit.");
            }

            if (Has(options.Url) && !PxeSettings.IsHttpUrl(options.Url))
            {
                Error("NTL-PXE-122", root + ".url", $"Adresse {Show(options.Url)} : http ou https attendu, sans paramètre.");
            }

            if (Has(options.NfsPath) && !IsNfsPath(options.NfsPath.Trim()))
            {
                Error("NTL-PXE-123", root + ".nfsPath", $"Partage {Show(options.NfsPath)} : « serveur:/dossier » attendu.");
            }

            var known = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (i, machine) in Items(options.Machines))
            {
                var path = Index(root + ".machines", i);
                if (LinuxNetworkScript.Mac(machine.Mac) is not { } mac)
                {
                    Error("NTL-PXE-124", path + ".mac", $"Adresse MAC invalide : {Show(machine.Mac)}.");
                }
                else if (!known.Add(mac))
                {
                    Warning("NTL-PXE-126", path + ".mac", $"Adresse MAC donnée deux fois : {mac}.");
                }

                if (Has(machine.Name) && (machine.Name.Trim().Length > 253 || !WdsPlanner.HostName().IsMatch(machine.Name.Trim())))
                {
                    Error("NTL-PXE-125", path + ".name", $"Nom de poste impossible : {Show(machine.Name)}.");
                }
            }

            if (options.MenuSeconds is < 0)
            {
                Error("NTL-PXE-130", root + ".menuSeconds", "Durée négative.");
            }

            var identity = P.Linux?.Identity;
            if (DeploymentSupport.HasSecret(identity?.RootPassword) || Items(identity?.Accounts).Any(a => DeploymentSupport.HasSecret(a.Item.Password))
                || DeploymentSupport.HasSecret(P.Linux?.Install?.DiskPassphrase) || DeploymentSupport.HasSecret(P.Linux?.Domain?.Password)
                || (Fog is { Enabled: true, InstallClient: true } && DeploymentSupport.HasSecret(Fog.AgentEnrollmentToken)))
            {
                Warning("NTL-PXE-131", root, "Tout le réseau pourra lire l'image, ses mots de passe chiffrés et ses jetons.");
            }

            if (Fog is { Enabled: true, GenerateIpxeMenu: true })
            {
                var (name, description) = LinuxNetworkSettings.FogEntry(P);
                if (new FogPxeMenuEntryDefinition { Name = name, Description = description, Params = LinuxNetworkScript.FogEntry("http://fog") }.Validate().FirstOrDefault() is { } problem)
                {
                    Error("NTL-FOG-128", "deployment.fog.ipxeMenuEntryName", problem);
                }
            }

            if (Context.LinuxImage is not { } image)
            {
                return;
            }

            if (!LinuxNetworkBoot.IsSupported(image))
            {
                Warning("NTL-PXE-128", root, "Cette image n'a pas d'installeur : elle ne se déploie qu'en image FOG.");
                return;
            }

            if (P.Linux?.Output?.Iso is not { Enabled: true })
            {
                Warning("NTL-PXE-127", "linux.output.iso.enabled", "ISO non refaite : les postes installeront l'image d'origine.");
            }

            if (options.Source == LinuxNetworkSource.Nfs && !LinuxNetworkBoot.UsesNfs(image, options.Source))
            {
                Warning("NTL-PXE-129", root + ".source", "Cet installeur ne lit pas de partage NFS : les fichiers passent par le web.");
            }
        }

        private static bool IsNfsPath(string value) =>
            value.IndexOf(":/", StringComparison.Ordinal) is > 0 and var at && value.All(c => c is > ' ' and <= '~') && WdsPlanner.HostName().IsMatch(value[..at]);
    }
}
