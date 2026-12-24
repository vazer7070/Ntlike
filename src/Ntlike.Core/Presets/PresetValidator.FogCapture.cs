using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Media;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    private sealed partial class Checker
    {
        /// <summary>Capture automatique (<c>deployment.fog.capture</c>).</summary>
        private void CheckFogCapture()
        {
            if (FogHostName.IsRequested(P) && !string.IsNullOrWhiteSpace(P.Linux?.Identity?.HostName))
            {
                Report(IssueSeverity.Info, "NTL-FOG-150", "linux.identity.hostName", "Le nom demandé par le preset remplacera celui de FOG au premier démarrage.");
            }

            if (Fog is not { Enabled: true, Capture: { Enabled: true } capture })
            {
                return;
            }

            const string root = "deployment.fog.capture";
            if (P.System == PresetSystem.Linux)
            {
                CheckLinuxFogImage(capture, root);
            }

            if (FogDirectImagePlanner.Method(P) == FogCaptureMethod.Direct)
            {
                CheckDirectFogImage(capture, root);
                return;
            }

            var name = FogCapturePlanner.HostName(capture.HostName);
            if (!string.Equals(name, capture.HostName?.Trim(), StringComparison.Ordinal))
            {
                Report(IssueSeverity.Warning, "NTL-FOG-130", root + ".hostName", $"L'hôte de la capture s'appellera « {name} ».", "FOG : 15 caractères au plus, lettres sans accent, chiffres et tirets.");
            }

            // Hyper-V : 32 Mo à 12 To ; FOS charge son noyau et son image en mémoire.
            if (capture.MemoryMb is < 32 or > 12 * 1024 * 1024)
            {
                Error("NTL-FOG-131", root + ".memoryMb", $"Mémoire de {Number(capture.MemoryMb)} Mo : 32 Mo à 12 To attendus.");
            }
            else if (capture.MemoryMb < 1024)
            {
                Warning("NTL-FOG-132", root + ".memoryMb", $"FOG ne démarrera sans doute pas avec {Number(capture.MemoryMb)} Mo de mémoire.");
            }

            CheckDiskSize(capture.DiskSizeGb, VirtualDiskPlanner.MaximumSizeGb, root + ".diskSizeGb", "NTL-FOG-133", "NTL-FOG-134");
            if (capture.EditionIndex is < 1)
            {
                Error("NTL-FOG-135", root + ".editionIndex", $"Index d'édition {Number(capture.EditionIndex.Value)} : 1 ou plus attendu.");
            }

            if (capture.TimeoutMinutes < 1)
            {
                Error("NTL-FOG-136", root + ".timeoutMinutes", $"Délai de {Number(capture.TimeoutMinutes)} min : 1 ou plus attendu.");
            }
        }

        /// <summary>Disque d'une image Linux.</summary>
        private void CheckLinuxFogImage(FogCaptureOptions capture, string root)
        {
            if (capture.FileSystem?.Trim().ToLowerInvariant() is not ("ext4" or "xfs" or "btrfs"))
            {
                Error("NTL-FOG-146", root + ".fileSystem", $"Système de fichiers {Show(capture.FileSystem)} : ext4, xfs ou btrfs attendu.");
            }

            if (capture.SwapMb is < 0 or > 1024 * 1024)
            {
                Error("NTL-FOG-147", root + ".swapMb", $"Échange de {Number(capture.SwapMb)} Mo : 0 à 1 048 576 attendus.");
            }

            var identity = P.Linux?.Identity;
            if (identity is not null && Items(identity.Accounts).All(a => a.Item.System) && !DeploymentSupport.HasSecret(identity.RootPassword)
                && identity.RootSshKeys is not { Count: > 0 } && P.Linux?.Domain?.Enabled != true)
            {
                Report(IssueSeverity.Warning, "NTL-FOG-149", "linux.identity.accounts", "Aucun compte : personne n'ouvrira de session sur un poste déployé par FOG.", "Sauf si l'image, un script ou le premier démarrage en crée un.");
            }
        }

        /// <summary>Image faite sans FOS : toujours « disque unique, redimensionnable ».</summary>
        private void CheckDirectFogImage(FogCaptureOptions capture, string root)
        {
            if (P.Deployment.Fog.ImageTypeId is { } type && type != FogImageTypes.SingleDiskResizable)
            {
                Warning("NTL-FOG-148", "deployment.fog.imageTypeId", $"Type d'image FOG {Number(type)} remplacé par 1 (disque redimensionnable), celui de l'image faite par NTLike.");
            }

            if (capture.Ssh is { Enabled: true } node)
            {
                CheckFogSsh(node, root + ".ssh", "nœud de stockage");
            }
            else if (P.Deployment.Fog.Ssh is not { Enabled: true })
            {
                Warning("NTL-FOG-151", root + ".method", "L'image FOG restera sur cet ordinateur : l'envoi par SSH n'est pas activé.");
            }

            if (P.System == PresetSystem.Windows)
            {
                CheckDiskSize(capture.DiskSizeGb, VirtualDiskPlanner.MaximumSizeGb, root + ".diskSizeGb", "NTL-FOG-133", "NTL-FOG-134");
                if (capture.EditionIndex is < 1)
                {
                    Error("NTL-FOG-135", root + ".editionIndex", $"Index d'édition {Number(capture.EditionIndex.Value)} : 1 ou plus attendu.");
                }
            }
        }
    }
}
