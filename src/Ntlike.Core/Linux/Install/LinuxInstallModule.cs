using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Files;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Linux.Install;

/// <summary>Installation sans question (<c>linux.install</c>).</summary>
public sealed partial class LinuxInstallModule : LinuxModule
{
    /// <summary>Libellé de la phrase de passe du disque, pour sa saisie.</summary>
    public const string PassphrasePurpose = "Phrase de passe du disque";

    /// <summary>Libellé de la phrase de secours.</summary>
    public const string RecoveryPurpose = "Phrase de secours du disque";

    private const string Root = "linux.install";

    /// <summary>Nom que LVM accepte.</summary>
    [GeneratedRegex(@"^(?!-)(?!\.\.?$)[A-Za-z0-9+_.-]{1,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex VolumeName();

    private static readonly HashSet<string> FileSystems = new(StringComparer.Ordinal) { "ext2", "ext3", "ext4", "xfs", "btrfs", "zfs", "jfs", "f2fs", "vfat", "swap" };

    public override string Section => "install";

    public override IEnumerable<string> Describe(LinuxOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Install.Enabled)
        {
            yield return options.Install.Unattended ? "installation sans question" : "installation préparée";
            foreach (var text in LinuxModules.Count(options.Install.Profiles.Count, "autre installation au menu", "autres installations au menu"))
            {
                yield return text;
            }
        }
    }

    public override string? DescribeSecret(LinuxOptions options, string path) =>
        string.Equals(path, Root + ".diskPassphrase", StringComparison.OrdinalIgnoreCase) ? PassphrasePurpose
        : string.Equals(path, Root + ".recoveryPassphrase", StringComparison.OrdinalIgnoreCase) ? RecoveryPurpose
        : null;

    public override void Check(LinuxCheckContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var install = context.Options.Install;
        CheckStorage(context, install, install, Root);
        for (var i = 0; i < install.Profiles.Count; i++)
        {
            var path = PresetPath.Index(Root + ".profiles", i);
            if (string.IsNullOrWhiteSpace(install.Profiles[i].Name))
            {
                context.Error("NTL-LINS-101", path + ".name", "Installation sans nom.");
            }

            if (install.Profiles[i].HostName is { Length: > 0 } host && LinuxHostName.Problem(host) is { } problem)
            {
                context.Error("NTL-LSYS-101", path + ".hostName", $"Nom « {ShortText.Cut(host, 40)} » impossible : {problem}.");
            }

            if (install.Profiles[i].Layout is not null || install.Profiles[i].Partitions.Count > 0)
            {
                CheckStorage(context, LinuxAnswers.Merge(install, install.Profiles[i]), install, path);
            }
        }

        for (var i = 0; context.Image is { } target && i < context.Options.Identity.Accounts.Count; i++)
        {
            if (context.Options.Identity.Accounts[i].Name is { } name && InstallerNames.IsImpossible(target, name))
            {
                context.Error("NTL-LINS-125", PresetPath.Index("linux.identity.accounts", i) + ".name", $"Compte « {name} » : cette distribution refuse un nom fait de chiffres seulement.");
            }
        }

        if (!install.Enabled)
        {
            return;
        }

        var storage = LinuxStorage.Of(install);
        var written = install.Profiles.Select(p => LinuxAnswers.Merge(install, p)).Prepend(install).Where(i => string.IsNullOrEmpty(i.AnswerFile)).ToList();
        if (written.Any(i => LinuxStorage.Of(i).IsEncrypted))
        {
            context.Warn("NTL-LINS-110", Root + ".diskPassphrase", "Phrase de passe du disque lisible sur le support.", "Quiconque tient le support ou lit le dossier PXE peut la lire. Changez-la après l'installation, ou gardez l'écran « storage ».");
        }

        if (!storage.IsEncrypted && (install.RecoveryPassphrase is { IsEmpty: false } || install.EraseDisk))
        {
            context.Warn("NTL-LINS-111", Root + (install.EraseDisk ? ".eraseDisk" : ".recoveryPassphrase"), "Disque non chiffré : réglage sans effet.");
        }

        if (install.Tpm && !storage.IsEncrypted && context.Image is { } known && !known.Variants.Any(v => v.Alternates.Count > 0))
        {
            context.Warn("NTL-LINS-112", Root + ".tpm", "TPM sans phrase de passe : le disque ne sera pas chiffré.", "Seules les images d'Ubuntu qui livrent une variante « enhanced secureboot » chiffrent avec le TPM seul.");
        }

        var identity = context.Options.Identity;
        if (install.Unattended && !LinuxAnswers.IsAskedLater(context.Image, install) && written.Count > 0 && !identity.Accounts.Any(LinuxAccounts.IsOrdinary)
            && identity.RootPassword is null or { IsEmpty: true } && identity.RootSshKeys.Count == 0 && !LinuxAnswers.IsAccountAsked(install))
        {
            context.Warn("NTL-LINS-113", Root + ".enabled", "Aucun compte : personne ne pourra ouvrir de session.");
        }

        if (context.Image is { } image)
        {
            if (LinuxAnswerWriter.For(image.Installer) is not { IsAvailable: true } writer)
            {
                context.Warn("NTL-LINS-114", Root + ".enabled", "L'installeur de cette image n'accepte pas de réponses de NTLike.");
            }
            else
            {
                CheckInstaller(context, writer, image);
            }
        }
    }

    /// <summary>
    /// Ce que l'installeur ne sait pas faire, pour chaque installation dont NTLike écrit les réponses. Un profil n'a que les problèmes que la
    /// principale n'a pas.
    /// </summary>
    private static void CheckInstaller(LinuxCheckContext context, LinuxAnswerWriter writer, LinuxImageInfo image)
    {
        var install = context.Options.Install;
        var known = new HashSet<(string, string)>();
        if (string.IsNullOrEmpty(install.AnswerFile))
        {
            foreach (var issue in Of(install))
            {
                known.Add((issue.Code, issue.Message));
                context.Report(issue);
            }
        }

        for (var i = 0; i < install.Profiles.Count; i++)
        {
            if (string.IsNullOrEmpty(install.Profiles[i].AnswerFile))
            {
                foreach (var issue in Of(LinuxAnswers.Merge(install, install.Profiles[i])).Where(p => !known.Contains((p.Code, p.Message))))
                {
                    context.Report(issue with { Path = PresetPath.Index(Root + ".profiles", i) });
                }
            }
        }

        List<ValidationIssue> Of(LinuxInstallOptions options)
        {
            var issues = new List<ValidationIssue>();
            var check = new LinuxCheckContext(context.Preset, image, issues.Add);
            writer.Check(check, options);

            // YaST ajoute le chargeur des autres disques (ntl_raid_bios) ; Anaconda le met sur chacun, sauf pour un disque hors du RAID. En UEFI, les autres
            // ne suivent pas ce choix, sauf Agama ; ceux de Debian acceptent plusieurs disques.
            if (LinuxStorage.Of(options, image.Installer, image.Distribution) is { IsAsked: false, IsRedundant: true } storage && KickstartStorage.Place(options) is { } place && !place.Any(char.IsWhiteSpace)
                && image.Installer switch
                {
                    LinuxInstaller.Agama => true,
                    LinuxInstaller.Yast => false,
                    LinuxInstaller.Anaconda => !storage.Disks.Any(d => d.IsExact && d.Value == (place.StartsWith('/') ? place : "/dev/" + place)),
                    _ => options.Firmware != LinuxFirmware.Uefi,
                })
            {
                check.Warn("NTL-LINS-127", Root + ".bootloader", "Chargeur de démarrage sur un seul disque du RAID : le poste ne démarrera plus sans lui.");
            }

            return issues;
        }
    }

    /// <param name="context">Contexte du contrôle.</param>
    /// <param name="install">Réglages à contrôler.</param>
    /// <param name="main">Première installation : ses partitions ne sont signalées qu'une fois.</param>
    /// <param name="path">Chemin des problèmes.</param>
    private static void CheckStorage(LinuxCheckContext context, LinuxInstallOptions install, LinuxInstallOptions main, string path)
    {
        var isMain = ReferenceEquals(install, main);
        if (isMain)
        {
            foreach (var (name, size) in new[] { ("efiMegabytes", install.EfiMegabytes), ("bootMegabytes", install.BootMegabytes), ("swapMegabytes", install.SwapMegabytes) })
            {
                if (size < 0 || (size == 0 && name == "efiMegabytes"))
                {
                    context.Error("NTL-LINS-102", $"{path}.{name}", "Taille impossible.");
                }
            }

            if (!string.IsNullOrWhiteSpace(install.VolumeGroup) && !VolumeName().IsMatch(install.VolumeGroup.Trim()))
            {
                context.Error("NTL-LINS-103", path + ".volumeGroup", $"Nom « {install.VolumeGroup} » impossible pour LVM.");
            }

            var disks = 1 + install.MoreDisks.Count(d => !string.IsNullOrWhiteSpace(d));
            var needed = install.Raid switch { LinuxRaid.None => 1, LinuxRaid.Raid5 => 3, LinuxRaid.Raid6 => 4, _ => 2 };
            if (disks < needed)
            {
                context.Error("NTL-LINS-104", path + ".raid", $"Ce RAID demande {needed.ToString(CultureInfo.InvariantCulture)} disques.");
            }

            if (install.Raid != LinuxRaid.None && LinuxStorage.Of(install) is { KeepsExisting: true, IsAsked: false })
            {
                context.Error("NTL-LINS-105", path + ".keepExisting", "Un RAID prend des disques entiers : rien ne peut être gardé.");
            }
        }

        CheckFileSystem(context, install.FileSystem, path + ".fileSystem");
        if (install.Layout != LinuxDiskLayout.Custom)
        {
            return;
        }

        if (!isMain && ReferenceEquals(install.Partitions, main.Partitions) && main.Layout == LinuxDiskLayout.Custom)
        {
            return;
        }

        var partitions = install.Partitions;
        var list = ReferenceEquals(partitions, main.Partitions) ? Root + ".partitions" : path + ".partitions";
        if (!partitions.Any(p => p.Mount?.Trim() == "/"))
        {
            context.Error("NTL-LINS-106", list, "Aucune partition « / ».");
        }

        var mounts = new HashSet<string>(StringComparer.Ordinal);
        var storage = LinuxStorage.Of(install, context.Image?.Installer ?? LinuxInstaller.None, context.Image?.Distribution);
        var count = storage.Disks.Count;
        for (var i = 0; i < partitions.Count; i++)
        {
            var (partition, place) = (partitions[i], PresetPath.Index(list, i));
            var mount = partition.Mount?.Trim() ?? string.Empty;
            if (mount is not ("swap" or "none") && (!mount.StartsWith('/') || mount.Contains("//", StringComparison.Ordinal) || mount.Any(char.IsWhiteSpace) || (mount.Length > 1 && mount.EndsWith('/'))))
            {
                context.Error("NTL-LINS-107", place + ".mount", mount.Length == 0 ? "Point de montage vide." : $"Point de montage « {mount} » impossible.");
            }
            else if (mount.StartsWith('/') && !mounts.Add(mount))
            {
                context.Error("NTL-LINS-108", place + ".mount", $"Point de montage « {mount} » donné deux fois.");
            }

            if (partition.Megabytes < 0)
            {
                context.Error("NTL-LINS-102", place + ".megabytes", "Taille impossible.");
            }

            if (partition.Keep && string.IsNullOrWhiteSpace(partition.Device))
            {
                context.Error("NTL-LINS-109", place + ".device", "Partition à garder : donnez son numéro, son étiquette ou son UUID.");
            }

            if (!string.IsNullOrWhiteSpace(partition.Name) && !VolumeName().IsMatch(partition.Name.Trim()))
            {
                context.Error("NTL-LINS-103", place + ".name", $"Nom « {partition.Name} » impossible pour LVM.");
            }

            if (partition.Disk < 1 || partition.Disk > count)
            {
                context.Warn("NTL-LINS-115", place + ".disk", $"Disque {partition.Disk.ToString(CultureInfo.InvariantCulture)} non choisi : un autre sera employé.");
            }

            CheckFileSystem(context, partition.FileSystem, place + ".fileSystem");
        }

        foreach (var volume in storage.Volumes.Where(v => v.Partition is { Keep: false, Label: { } label } && Encoding.UTF8.GetByteCount(label.Trim()) > v.LabelLimit))
        {
            context.Warn(
                "NTL-LINS-126", PresetPath.Index(list, partitions.IndexOf(volume.Partition!)) + ".label",
                $"Étiquette « {ShortText.Cut(volume.Partition!.Label!.Trim(), 40)} » trop longue pour {volume.FileSystem} : {volume.LabelLimit!.Value.ToString(CultureInfo.InvariantCulture)} caractères au plus.");
        }

        foreach (var volume in storage.Volumes.Where(v => storage.IsEncrypted && v is { IsEncrypted: false, Kind: LinuxVolumeKind.Data or LinuxVolumeKind.Swap }))
        {
            context.Warn("NTL-LINS-118", PresetPath.Index(list, partitions.IndexOf(volume.Partition!)) + ".keep", $"Partition « {ShortText.Cut(volume.Mount.Length > 0 ? volume.Mount : "swap", 40)} » gardée : elle ne sera pas chiffrée.");
        }

        // Le groupe LVM prend aussi le reste de chacun de ses disques : le premier, ou tous s'il y en a plusieurs. Un RAID n'en fait qu'un.
        foreach (var group in storage.Volumes
            .Where(v => v.Megabytes is null && v.Partition is not null && string.IsNullOrWhiteSpace(v.Partition.Device))
            .GroupBy(v => v.IsLogical ? 0 : storage.Raid != LinuxRaid.None ? 1 : v.Disk).Where(g => g.Count() > 1 || (g.Key > 0 && storage.HasGroup)))
        {
            context.Error(
                "NTL-LINS-116", PresetPath.Index(list, partitions.IndexOf(group.Last().Partition!)) + ".megabytes", "Une seule partition peut prendre tout le reste.",
                group.Count() == 1 ? "Le groupe LVM le prend déjà sur ce disque." : null);
        }
    }

    private static void CheckFileSystem(LinuxCheckContext context, string? name, string path)
    {
        if (!string.IsNullOrWhiteSpace(name) && !FileSystems.Contains(name.Trim()))
        {
            context.Warn("NTL-LINS-117", path, $"Système de fichiers « {name.Trim()} » inconnu de NTLike.");
        }
    }

    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var install = context.Options.Install;
        if (!install.Enabled || context.Target.Kind != LinuxTargetKind.Installed)
        {
            yield break;
        }

        var isEncrypted = LinuxStorage.Of(install).IsEncrypted;
        if (isEncrypted && (install.RecoveryPassphrase is { IsEmpty: false } || install.Tpm))
        {
            var passphrase = context.Secret(install.DiskPassphrase, PassphrasePurpose, Root + ".diskPassphrase") ?? string.Empty;
            if (install.RecoveryPassphrase is { IsEmpty: false } recovery)
            {
                yield return new LinuxStep
                {
                    Name = "disk-recovery",
                    Title = RecoveryPurpose,
                    Moment = LinuxMoment.Install,
                    Stage = LinuxStage.Start,
                    Body = "ntl_disk_recovery",
                    Secrets = new Dictionary<string, string> { ["PASSPHRASE"] = passphrase, ["RECOVERY"] = context.Secret(recovery, RecoveryPurpose, Root + ".recoveryPassphrase") ?? string.Empty },
                };
            }

            if (install.Tpm)
            {
                yield return new LinuxStep
                {
                    Name = "disk-tpm",
                    Title = "Ouverture du disque par le TPM",
                    Phase = PlanPhase.PostSetup,

                    // Les mesures du TPM sont celles du système installé, pas de l'installeur.
                    Moment = LinuxMoment.FirstBoot,
                    Stage = LinuxStage.Finish,
                    Body = "ntl_disk_tpm",
                    Secrets = new Dictionary<string, string> { ["PASSPHRASE"] = passphrase },
                    NeedsNetwork = true,
                };
            }
        }

        if (context.Image.Installer == LinuxInstaller.DebianInstaller && LinuxInstallSources.Installed(context.Image, context.Options) is { Count: > 0 } sources)
        {
            yield return new LinuxStep
            {
                Name = "installed-repositories",
                Title = "Dépôts de la distribution",
                Moment = LinuxMoment.Install,

                // Après l'ajout de paquets, qui se sert du support.
                Stage = LinuxStage.Finish,
                Body = "ntl_installed_repositories \"$@\"",
                Arguments = sources,
            };
        }

        if (install.RemovableBootloader && !LinuxBootScripts.IsInAnswers(context.Image.Installer))
        {
            yield return new LinuxStep
            {
                Name = "boot-removable",
                Title = "Chargeur de démarrage de secours",
                Moment = LinuxMoment.Install,
                Stage = LinuxStage.Finish,
                Body = "ntl_boot_removable",
            };
        }

        var installations = install.Profiles.Select(p => LinuxAnswers.Merge(install, p)).Prepend(install);
        if (!LinuxBootScripts.IsInAnswers(context.Image.Installer) && installations.Any(i => LinuxBootScripts.HasRaid(context.Image.Installer, i)))
        {
            yield return new LinuxStep
            {
                Name = "boot-raid",
                Title = "Démarrage sur chaque disque du RAID",
                Moment = LinuxMoment.Install,
                Stage = LinuxStage.Finish,
                Body = LinuxBootScripts.Raid,
            };
        }
    }

    public override void PlanMedia(LinuxMediaContent content, LinuxPlanContext context)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(context);
        AddPackages(content, context);
        var install = context.Options.Install;
        if (!install.Enabled || LinuxAnswerWriter.For(context.Image.Installer) is not { IsAvailable: true } writer)
        {
            return;
        }

        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var answers in LinuxAnswers.All(context, content))
        {
            var file = answers.Install.AnswerFile is { Length: > 0 } own
                ? new LinuxFile { Path = answers.Id, Source = context.HostPath(own), Sensitive = true }
                : new LinuxFile { Path = answers.Id, Content = writer.Write(answers), Sensitive = true };
            Validate(context, writer, answers, file, known);
            writer.AddTo(content, answers, file);
        }

        if (!install.KeepManual)
        {
            content.RemovedEntries.Add("*");
        }
    }

    /// <summary>
    /// Relit un fichier de réponses comme le ferait l'installeur. Le sien est l'affaire de l'utilisateur : rien n'empêche de le joindre.
    /// </summary>
    /// <param name="context">Contexte du plan.</param>
    /// <param name="writer">Format.</param>
    /// <param name="answers">Installation.</param>
    /// <param name="file">Fichier joint.</param>
    /// <param name="known">Écarts déjà signalés pour une autre installation.</param>
    private static void Validate(LinuxPlanContext context, LinuxAnswerWriter writer, LinuxAnswers answers, LinuxFile file, HashSet<string> known)
    {
        var isOwn = file.Source is not null;
        if ((isOwn ? writer.Reads(file.Source!) ? context.Common.Inputs.TryReadText(file.Source!) : null : file.Content) is not { } text)
        {
            return;
        }

        var hasExtra = !string.IsNullOrWhiteSpace(answers.Install.Extra);
        foreach (var problem in writer.Validate(text, context.Image).Where(p => isOwn || p.IsError || (hasExtra && p.Line > 0)))
        {
            if (known.Add((isOwn ? file.Source : string.Empty) + problem.Message))
            {
                var message = "Fichier de réponses" + (problem.Line > 0 ? string.Create(CultureInfo.InvariantCulture, $", ligne {problem.Line}") : string.Empty) + " : " + problem.Message;
                var path = isOwn ? answers.Path + ".answerFile" : !hasExtra ? answers.Path : (string.IsNullOrWhiteSpace(answers.OwnExtra) ? Root : answers.Path) + ".extra";
                context.Common.AddIssue(
                    problem.IsError && !isOwn ? IssueSeverity.Error : IssueSeverity.Warning, "NTL-LINS-002", ShortText.Cut(message, ShortText.MaxMessageLength), path,
                    message.Length > ShortText.MaxMessageLength ? problem.Message : null);
            }
        }
    }

    /// <summary>Paquets que le poste téléchargerait pendant l'installation ; les autres modules ajoutent les leurs.</summary>
    private static void AddPackages(LinuxMediaContent content, LinuxPlanContext context)
    {
        if (context.Image.HasRoot)
        {
            return;
        }

        var (packages, install) = (context.Options.Packages, context.Options.Install);
        content.Packages.AddRange(packages.Install);
        content.Packages.AddRange(packages.InstallGroups.Select(Catalog.Linux.LinuxPackageCatalog.Default.InstallGroup).Where(g => g.Group is not null)
            .SelectMany(g => LinuxPackageModule.Names(g.Group!, g.IsFull, context.Image.Family, context.Image.Distribution)));
        if (content.InstalledKernel is { Length: > 0 } kernel)
        {
            content.Packages.Add(kernel);
        }

        if (install is { Enabled: true, Tpm: true, DiskPassphrase.IsEmpty: false } && context.Image.Family == LinuxFamily.Debian)
        {
            content.Packages.AddRange(["clevis-luks", "clevis-tpm2", "clevis-initramfs"]);
        }
    }
}
