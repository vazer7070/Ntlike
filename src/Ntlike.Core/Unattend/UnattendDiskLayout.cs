using System.Xml.Linq;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Presets;
using static Ntlike.Core.Unattend.UnattendXml;

namespace Ntlike.Core.Unattend;

/// <summary>Partition créée par le programme d'installation.</summary>
/// <param name="Type">Primary, EFI ou MSR.</param>
/// <param name="SizeMb">Taille ; null avec <paramref name="Extend"/> (reste du disque).</param>
internal sealed record PartitionSpec(
    string Type,
    int? SizeMb,
    bool Extend = false,
    string? Format = null,
    string? Label = null,
    string? Letter = null,
    string? TypeId = null,
    bool Active = false);

/// <summary>Disposition de disque : partitions dans l'ordre de création et partition de Windows (1 = première).</summary>
internal sealed record DiskLayoutSpec(IReadOnlyList<PartitionSpec> Partitions, int WindowsPartitionId);

/// <summary>
/// Dispositions de disque de <see cref="DiskLayoutKind"/>. La partition de Windows est toujours la dernière
/// (<c>Extend</c> prend le reste du disque) ; la partition de récupération est donc placée en tête, comme dans l'exemple
/// UEFI/GPT de la documentation Microsoft.
/// </summary>
internal static class UnattendDiskLayout
{
    /// <summary>Type GPT d'une partition d'outils Windows RE.</summary>
    public const string RecoveryGptTypeId = "DE94BBA4-06D1-4D40-A16A-BFD50179D6AC";

    /// <summary>Même type GPT en minuscules (forme renvoyée par <c>Get-Partition</c>).</summary>
    public const string RecoveryGptTypeIdLower = "de94bba4-06d1-4d40-a16a-bfd50179d6ac";

    /// <summary>Type MBR d'une partition d'outils Windows RE.</summary>
    public const string RecoveryMbrTypeId = "0x27";

    /// <summary>Taille de la partition MSR (Mo).</summary>
    public const int MsrSizeMb = 16;

    /// <summary>Première build du nouveau programme d'installation (Windows 11 24H2, Windows Server 2025).</summary>
    public const int RecentSetupBuild = 26100;

    /// <summary>Disposition demandée, ou null (aucune, ou tailles invalides : signalé). <paramref name="build"/> : build cible si connue.</summary>
    public static DiskLayoutSpec? Resolve(UnattendOptions options, IssueSink issues, int? build)
    {
        if (options.DiskLayout == DiskLayoutKind.None)
        {
            return null;
        }

        if (!Enum.IsDefined(options.DiskLayout))
        {
            issues.Error(UnattendIssueCodes.PartitionSizeInvalid, $"Disposition de disque inconnue : {options.DiskLayout}.", "unattend.diskLayout");
            return null;
        }

        var gpt = options.DiskLayout is DiskLayoutKind.UefiGpt or DiskLayoutKind.UefiGptWithRecovery;
        var recovery = options.DiskLayout is DiskLayoutKind.UefiGptWithRecovery or DiskLayoutKind.BiosMbrWithRecovery;
        var valid = true;
        if (gpt)
        {
            valid &= CheckSize(issues, options.EfiPartitionSizeMb, "unattend.efiPartitionSizeMb", "EFI");
        }
        else
        {
            valid &= CheckSize(issues, options.SystemPartitionSizeMb, "unattend.systemPartitionSizeMb", "système");
        }

        if (recovery)
        {
            valid &= CheckSize(issues, options.RecoveryPartitionSizeMb, "unattend.recoveryPartitionSizeMb", "de récupération");
        }

        if (options.DiskId < 0)
        {
            issues.Error(UnattendIssueCodes.PartitionSizeInvalid, $"Disque n° {options.DiskId} : 0 ou plus attendu.", "unattend.diskId");
            valid = false;
        }

        if (!valid)
        {
            return null;
        }

        if (gpt && options.EfiPartitionSizeMb < 200)
        {
            issues.Warn(
                UnattendIssueCodes.PartitionSizeSmall,
                $"Partition EFI de {options.EfiPartitionSizeMb} Mo : 200 Mo au moins, 300 Mo sur un disque 4Kn.",
                "unattend.efiPartitionSizeMb");
        }

        if (recovery && options.RecoveryPartitionSizeMb < 300)
        {
            issues.Warn(
                UnattendIssueCodes.PartitionSizeSmall,
                $"Partition de récupération de {options.RecoveryPartitionSizeMb} Mo : Windows RE en demande 300 au moins.",
                "unattend.recoveryPartitionSizeMb");
        }

        var rule = !options.TargetDisk.IsNumberOnly;
        if (!options.WipeDisk && !rule)
        {
            issues.Warn(
                UnattendIssueCodes.DiskNotWiped,
                "Le disque n'est pas effacé : l'installation échoue s'il contient déjà des partitions.",
                "unattend.wipeDisk");
        }

        if (build >= RecentSetupBuild && !rule)
        {
            issues.Info(
                UnattendIssueCodes.DiskConfigurationRecentSetup,
                "Depuis Windows 11 24H2, l'installation refuse parfois un partitionnement valide : essayez-le avant.",
                "unattend.diskLayout",
                detail: "Échecs de DiskConfiguration et InstallTo signalés pour des fichiers acceptés en 23H2.");
        }

        if (rule)
        {
            issues.Info(
                UnattendIssueCodes.DiskRuleScript,
                "Un script choisit le disque et installe Windows ; dans le doute, l'installation de Windows le demande.",
                "unattend.targetDisk",
                detail: "Disque : " + TargetDiskText.Describe(options.TargetDisk, options.DiskId) + ". Motif du choix : C:\\Windows\\Logs\\NTLike\\deploy.log.");
        }
        else
        {
            issues.Info(
                UnattendIssueCodes.DiskIdNotStable,
                $"Le disque n° {options.DiskId} de chaque poste sera effacé et partitionné.",
                "unattend.diskId",
                detail: "Une clé USB ou un lecteur de cartes peut décaler les numéros.");
        }

        var efi = new PartitionSpec("EFI", options.EfiPartitionSizeMb, Format: "FAT32", Label: "System");
        var msr = new PartitionSpec("MSR", MsrSizeMb);
        var system = new PartitionSpec("Primary", options.SystemPartitionSizeMb, Format: "NTFS", Label: "System", Active: true);
        var windows = new PartitionSpec("Primary", null, Extend: true, Format: "NTFS", Label: "Windows", Letter: "C");
        var gptRecovery = new PartitionSpec("Primary", options.RecoveryPartitionSizeMb, Format: "NTFS", Label: "Recovery", TypeId: RecoveryGptTypeId);
        var mbrRecovery = new PartitionSpec("Primary", options.RecoveryPartitionSizeMb, Format: "NTFS", Label: "Recovery", TypeId: RecoveryMbrTypeId);

        return options.DiskLayout switch
        {
            DiskLayoutKind.UefiGpt => new DiskLayoutSpec([efi, msr, windows], 3),
            DiskLayoutKind.UefiGptWithRecovery => new DiskLayoutSpec([gptRecovery, efi, msr, windows], 4),
            DiskLayoutKind.BiosMbr => new DiskLayoutSpec([system, windows], 2),
            _ => new DiskLayoutSpec([mbrRecovery, system, windows], 3),
        };
    }

    /// <summary>Élément <c>DiskConfiguration</c> de la disposition.</summary>
    public static XElement ToDiskConfiguration(DiskLayoutSpec layout, UnattendOptions options)
    {
        var create = El("CreatePartitions");
        var modify = El("ModifyPartitions");
        var modifyOrder = 0;
        for (var i = 0; i < layout.Partitions.Count; i++)
        {
            var partition = layout.Partitions[i];
            var id = i + 1;
            create.Add(Add(
                "CreatePartition",
                null,
                Int("Order", id),
                Text("Type", partition.Type),
                partition.Extend ? Bool("Extend", true) : Int("Size", partition.SizeMb ?? 0)));

            if (partition.Format is null)
            {
                continue;
            }

            modify.Add(Add(
                "ModifyPartition",
                null,
                Int("Order", ++modifyOrder),
                Int("PartitionID", id),
                Text("Format", partition.Format),
                partition.Label is null ? null : Text("Label", partition.Label),
                partition.Letter is null ? null : Text("Letter", partition.Letter),
                partition.TypeId is null ? null : Text("TypeID", partition.TypeId),
                partition.Active ? Bool("Active", true) : null));
        }

        return El(
            "DiskConfiguration",
            Text("WillShowUI", "OnError"),
            Add("Disk", null, Int("DiskID", options.DiskId), Bool("WillWipeDisk", options.WipeDisk), create, modify));
    }

    private static bool CheckSize(IssueSink issues, int sizeMb, string path, string label)
    {
        if (sizeMb > 0)
        {
            return true;
        }

        issues.Error(
            UnattendIssueCodes.PartitionSizeInvalid,
            $"Partition {label} de {sizeMb} Mo impossible : le disque ne sera pas partitionné automatiquement.",
            path);
        return false;
    }
}
