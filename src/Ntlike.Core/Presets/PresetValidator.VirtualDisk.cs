using Ntlike.Core.Media;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    private sealed partial class Checker
    {
        /// <summary>Disque virtuel (<c>output.virtualDisk</c>).</summary>
        private void CheckVirtualDisk()
        {
            if (P.Output?.VirtualDisk is not { Enabled: true } disk)
            {
                return;
            }

            const string root = "output.virtualDisk";
            var path = disk.Path?.Trim().Trim('"').Trim() ?? string.Empty;
            var name = path.TrimEnd('\\', '/');
            if (path.Length > 0 && VirtualDiskPlanner.FindPathProblem(WinPath.Normalize(name.Length == 0 ? path : name)) is { } problem)
            {
                Error("NTL-VHD-101", root + ".path", $"Chemin du disque virtuel non valide : {problem}.");
            }

            var maximum = WinPath.GetExtension(path).Equals(".vhd", StringComparison.OrdinalIgnoreCase) ? VirtualDiskPlanner.MaximumVhdSizeGb : VirtualDiskPlanner.MaximumSizeGb;
            CheckDiskSize(disk.SizeGb, maximum, root + ".sizeGb", "NTL-VHD-102", "NTL-VHD-103");
            if (disk.EditionIndex is < 1)
            {
                Error("NTL-VHD-104", root + ".editionIndex", $"Index d'édition {Number(disk.EditionIndex.Value)} : 1 ou plus attendu.");
            }
        }

        private void CheckDiskSize(int size, int maximum, string path, string impossible, string small)
        {
            if (size < 1 || size > maximum)
            {
                Error(impossible, path, $"Disque de {Number(size)} Go : 1 à {Number(maximum)} Go attendus.");
            }
            else if (size < 20)
            {
                Warning(small, path, $"Windows ne tiendra sans doute pas sur {Number(size)} Go.");
            }
        }
    }
}
