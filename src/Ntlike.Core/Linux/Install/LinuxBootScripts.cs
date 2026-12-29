using System.Text;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Install;

/// <summary>
/// Chargeur de démarrage à la fin d'une installation : chemin de secours de l'UEFI, et démarrage sur chaque disque d'un RAID redondant
/// (<c>common/raid.sh</c>). Ubuntu a son propre travail (<c>storage.py --mirror</c>).
/// </summary>
internal static class LinuxBootScripts
{
    /// <summary>Les disques sont en RAID, et l'installeur ne suffit pas à démarrer avec n'importe lequel.</summary>
    /// <param name="installer">Installeur de l'image.</param>
    /// <param name="install">Réglages d'une installation.</param>
    public static bool HasRaid(LinuxInstaller installer, LinuxInstallOptions install) =>
        installer is LinuxInstaller.DebianInstaller or LinuxInstaller.Anaconda or LinuxInstaller.Yast or LinuxInstaller.Agama or LinuxInstaller.Archinstall
        && install.Bootloader?.Trim() != "none" && LinuxStorage.Of(install, installer) is { IsAsked: false } storage

        // Avec archinstall, GRUB n'écrit aucune entrée pour une partition EFI en RAID, même sous un RAID 0.
        && (storage.IsRedundant || (installer == LinuxInstaller.Archinstall && storage.Raid != LinuxRaid.None));

    /// <summary>YaST lance les étapes du support avant de configurer le chargeur de démarrage : ces commandes sont dans son profil.</summary>
    public static bool IsInAnswers(LinuxInstaller installer) => installer == LinuxInstaller.Yast;

    /// <summary>Appel de l'étape du RAID : la partition EFI devient facultative, sauf si le preset donne ses options.</summary>
    public static string Raid(LinuxStorage storage) =>
        "ntl_raid_boot" + (storage.Volumes.Any(v => v.Kind == LinuxVolumeKind.Efi && !string.IsNullOrWhiteSpace(v.Partition?.Options)) ? string.Empty : " nofail");

    /// <summary>Commandes que lancent les réponses, dans le système installé ; null si une étape du support s'en charge ou s'il n'y a rien à faire.</summary>
    public static string? For(LinuxAnswers answers)
    {
        var installer = answers.Image.Installer;
        if (!answers.IsAlone && !IsInAnswers(installer))
        {
            return null;
        }

        List<string> calls =
        [
            .. answers.Install.RemovableBootloader && IsInAnswers(installer) ? ["ntl_boot_removable"] : Array.Empty<string>(),
            .. HasRaid(installer, answers.Install) ? [Raid(answers.Storage)] : Array.Empty<string>(),
        ];
        return calls.Count == 0
            ? null
            : new StringBuilder("(\n").AppendJoin('\n', new[] { "00-base", "files", "install", "raid" }.Select(n => LinuxShell.Template($"common/{n}.sh")))
                .Append("set -euo pipefail\n").AppendJoin('\n', calls).Append("\n)\n").ToString();
    }
}
