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
            if (Fog is not { Enabled: true, Capture: { Enabled: true } capture })
            {
                return;
            }

            const string root = "deployment.fog.capture";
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
    }
}
