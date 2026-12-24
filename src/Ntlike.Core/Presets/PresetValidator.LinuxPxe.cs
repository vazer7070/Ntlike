using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Deployment.Wds;
using Ntlike.Core.Linux.Deployment.Network;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Scripts;
using Ntlike.Core.Linux.Software;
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

            if (P.Linux?.Output?.Iso is { Enabled: true } && ServedSecrets().Distinct(StringComparer.Ordinal).ToList() is { Count: > 0 } secrets)
            {
                Warning("NTL-PXE-131", root, "Tout le réseau pourra lire l'image et ses secrets.", string.Join(Environment.NewLine, secrets));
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

        /// <summary>Libellés des secrets du preset qui restent dans l'image, en clair ou en empreinte.</summary>
        private IEnumerable<string> ServedSecrets()
        {
            const string software = "linux.software.items", scripts = "linux.scripts.items";
            var linux = P.Linux!;

            // Ce qui ne sert qu'à la construction, ou à rien.
            var unused = new List<string> { "linux.image." };
            unused.AddRange(Items(linux.Software?.Items)
                .Where(s => !s.Item.Enabled || (s.Item is { Moment: LinuxMoment.Image, Kind: not LinuxSoftwareKind.Snap } && Context.LinuxImage?.HasRoot != false)).Select(s => Index(software, s.Index) + "."));
            unused.AddRange(Items(linux.Scripts?.Items)
                .Where(s => !s.Item.Enabled || s.Item.Moment == LinuxScriptMoment.Build || (s.Item.Moment is LinuxScriptMoment.Image or LinuxScriptMoment.ImageStart && Context.LinuxImage?.HasRoot != false)).Select(s => Index(scripts, s.Index) + "."));
            if (linux.Install is not { Enabled: true })
            {
                unused.Add("linux.install.");
            }

            if (linux.Domain is not { Enabled: true })
            {
                unused.Add("linux.domain.");
            }

            var hasAgent = Fog is { Enabled: true, InstallClient: true };
            foreach (var secret in PresetSecrets.Find(P).Where(s => DeploymentSupport.HasSecret(s.Secret)))
            {
                if (secret.Path.StartsWith("linux.", StringComparison.Ordinal) ? !unused.Any(u => secret.Path.StartsWith(u, StringComparison.Ordinal)) : hasAgent && secret.Path == "deployment.fog.agentEnrollmentToken")
                {
                    yield return secret.Purpose;
                }
            }

            if (HasCredentials(linux.Network?.Proxy?.Url) || (linux.Install is { Enabled: true } install && HasCredentials(install.Proxy)))
            {
                yield return "Mot de passe du proxy";
            }
        }

        /// <summary>Vrai si une adresse contient un compte (<c>http://compte:motdepasse@proxy:3128</c>).</summary>
        private static bool HasCredentials(string? address) =>
            Has(address) && Uri.TryCreate(address.Contains("://", StringComparison.Ordinal) ? address.Trim() : "http://" + address.Trim(), UriKind.Absolute, out var uri) && uri.UserInfo.Length > 0;

        private static bool IsNfsPath(string value) =>
            value.IndexOf(":/", StringComparison.Ordinal) is > 0 and var at && value.All(c => c is > ' ' and <= '~') && WdsPlanner.HostName().IsMatch(value[..at]);
    }
}
