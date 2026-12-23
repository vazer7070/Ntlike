using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Hosts;

namespace Ntlike.Core.Linux.Install;

/// <summary>
/// Partitionnement d'un kickstart. Le poste choisit ses disques dans <c>%pre</c>, qui écrit les commandes dans <see cref="IncludeFile"/> :
/// <c>@1@</c>, <c>@2@</c>… y sont remplacés par leur nom, <c>@BOOT@</c> par le disque du chargeur de démarrage, <c>@ESP@</c> par celui de la
/// partition EFI gardée. Les lignes d'un autre micrologiciel (<c>@EFI@</c>, <c>@BIOS@</c>) sont retirées, comme celles qui ne valent que si le disque du
/// chargeur est parmi les disques choisis (<c>@IN@</c>) ou à part (<c>@OUT@</c>).
/// </summary>
internal static partial class KickstartStorage
{
    /// <summary>Fichier écrit par <c>%pre</c> et inclus par le kickstart.</summary>
    public const string IncludeFile = "/tmp/ntlike-storage.ks";

    [GeneratedRegex(@"^([0-9A-Fa-f]{8}-([0-9A-Fa-f]{4}-){3}[0-9A-Fa-f]{12}|[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4})$", RegexOptions.CultureInvariant)]
    private static partial Regex Uuid();

    /// <summary>Corps de <c>%pre</c> : choix des disques, commandes de partitionnement.</summary>
    /// <param name="answers">Installation ; ses disques ne sont pas demandés par l'installeur.</param>
    /// <param name="passphrase">Phrase de passe, ou null.</param>
    /// <param name="waits">L'installeur attend un accord avant de commencer.</param>
    public static string Script(LinuxAnswers answers, string? passphrase, bool waits)
    {
        var storage = answers.Storage;
        var count = storage.Disks.Count.ToString(CultureInfo.InvariantCulture);
        var text = new StringBuilder(LinuxDiskShell.Choose(storage, answers.Install.EraseDisk && storage.IsEncrypted)).Append(BootDisk);
        text.Append(CultureInfo.InvariantCulture, $"file={IncludeFile}\n: >$file\n");
        var place = Place(answers.Install);
        text.Append(CultureInfo.InvariantCulture, $"boot={(place is null ? "$1" : $"$(ntl_boot_disk {LinuxShell.Quote(place)})")}\n");
        text.Append("if [ -z \"$boot\" ]; then echo 'NTLike : disque du chargeur de démarrage introuvable.'; fi\n");
        text.Append(CultureInfo.InvariantCulture, $"if [ $# = {count} ] && [ -n \"$boot\" ]; then\ncat >$file <<'NTLIKE'\n");
        text.AppendJoin('\n', Commands(answers, passphrase)).Append("\nNTLIKE\n");
        text.Append("""
            if [ -d /sys/firmware/efi ]; then other=BIOS; else other=EFI; fi
            case " $* " in *" $boot "*) apart='' away=OUT ;; *) apart=,${boot#/dev/} away=IN ;; esac
            sed -i -E -e "/^(@[A-Z]+@)*@($other|$away)@/d" -e 's/^(@(EFI|BIOS|IN|OUT)@)+//' $file
            """).Append('\n');
        var efi = storage.Volumes.FirstOrDefault(v => v.Kind == LinuxVolumeKind.Efi);
        if (storage.KeepsExisting || place is not null)
        {
            // La partition EFI et celle de GRUB du disque servent encore, sans être formatées ; un disque « msdos » n'en a pas pour GRUB.
            text.Append(CultureInfo.InvariantCulture, $$"""
                if [ {{(storage.KeepsExisting ? "1" : "$away")}} != OUT ]; then
                esp=$(ntl_disk_type "{{(place is not null || efi is null ? "$boot" : $"${{{efi.Disk}}}")}}" c12a7328-f81f-11d2-ba4b-00a0c93ec93b 0xef)
                if [ -n "$esp" ]; then sed -i "s|^part /boot/efi .*--ondisk=.*|part /boot/efi --onpart=${esp#/dev/} --noformat|" $file; fi
                if [ -n "$(ntl_disk_type "$boot" 21686148-6449-6e6f-744e-656564454649)" ] || [ "$(lsblk -dn -o PTTYPE "$boot")" = dos ]; then sed -i '/^part biosboot /d' $file; fi
                fi
                """).Append('\n');
        }

        if (place is not null)
        {
            // Le disque du chargeur n'est jamais effacé : « zerombr » viderait un contenu qu'Anaconda ne connaît pas.
            text.Append("""
                if [ -n "$apart" ] && [ -z "$(lsblk -nr -o PTTYPE,FSTYPE "$boot" | tr -d ' \n')" ] && ! cmp -s -n 1048576 "$boot" /dev/zero; then sed -i /^zerombr/d $file; fi
                sed -i -e "s|@BOOT@|${boot#/dev/}|g" -e "s|@APART@|$apart|" $file
                """).Append('\n');
        }

        if (efi is not null && IsNamed(efi))
        {
            var device = efi.Partition!.Device!.Trim();
            var found = device.StartsWith("/dev/", StringComparison.Ordinal) ? LinuxShell.Quote(device) : $"\"$(blkid -U {LinuxShell.Quote(device)} || blkid -L {LinuxShell.Quote(device)})\"";
            text.Append(CultureInfo.InvariantCulture, $"esp=$(ntl_boot_disk {found}); esp=${{esp:-$boot}}; sed -i \"s|@ESP@|${{esp#/dev/}}|g\" $file\n");
        }

        foreach (var number in storage.Volumes.Select(v => (v.Disk, Number(v.Partition))).Where(p => p.Item2 is not null).Distinct())
        {
            text.Append(CultureInfo.InvariantCulture, $"part=$(ntl_disk_part \"${{{number.Disk}}}\" {number.Item2}); sed -i \"s|@{number.Disk}:{number.Item2}@|${{part#/dev/}}|\" $file\n");
        }

        text.Append("i=0; for disk in \"$@\"; do i=$((i + 1)); sed -i \"s|@$i@|${disk#/dev/}|g\" $file; done\n");
        if (waits)
        {
            // Un installeur sans « inst.pauseatsummary » commencerait seul : sans partitions, il montre son écran et attend.
            text.Append("""
                if ! grep -qs pauseatsummary /usr/lib*/python3*/site-packages/pyanaconda/argument_parsing.py; then sed -i -E '/^(part|raid|volgroup|logvol|btrfs|clearpart|zerombr|bootloader)/d' $file; fi
                """).Append('\n');
        }

        return text.Append("fi\n").ToString();
    }

    /// <summary><c>ntl_boot_disk CHEMIN</c> : ce disque, ou celui de la partition ; rien s'il manque.</summary>
    internal const string BootDisk = """
        ntl_boot_disk() {
            local device=$1 type parent
            case $device in '') return ;; /dev/*) ;; *) device=/dev/$device ;; esac
            device=$(readlink -f "$device")
            read -r type parent <<<"$(lsblk -dnr -o TYPE,PKNAME "$device" 2>/dev/null)"
            case $type in '') ;; part) echo "/dev/$parent" ;; *) echo "$device" ;; esac
        }

        """;

    /// <summary>Disque ou partition donné pour le chargeur de démarrage ; null sans choix, ou sans chargeur.</summary>
    internal static string? Place(LinuxInstallOptions install) => install.Bootloader?.Trim() is { Length: > 0 } place && place != "none" ? place : null;

    /// <summary>Partition, et non disque : Anaconda et Agama n'acceptent qu'un disque.</summary>
    internal static bool IsPartition(string? place) => place is not null && Partition().IsMatch(place);

    [GeneratedRegex(@"^(/dev/)?(([shv]|xv)d[a-z]+[0-9]+|(nvme|mmcblk|nbd)[0-9n]+p[0-9]+)$|-part[0-9]+$|/by-(uuid|label|partuuid|partlabel)/", RegexOptions.CultureInvariant)]
    private static partial Regex Partition();

    /// <summary>Partition gardée désignée par un chemin, une étiquette ou un UUID : son disque n'est connu que sur le poste.</summary>
    private static bool IsNamed(LinuxVolume volume) => Existing(volume) is not null && Number(volume.Partition) is null;

    private static IEnumerable<string> Commands(LinuxAnswers answers, string? passphrase)
    {
        var (storage, install) = (answers.Storage, answers.Install);
        var place = Place(install);
        // Une partition désignée par son nom peut être sur un autre disque, que rien d'autre ne doit toucher.
        var all = string.Join(',', Enumerable.Range(1, storage.Disks.Count).Select(Disk));
        if (storage.Volumes.All(v => Existing(v) is null || Number(v.Partition) is not null))
        {
            yield return "ignoredisk --only-use=" + all + (place is null ? null : "@APART@");
            yield return "zerombr";
        }

        yield return storage.KeepsExisting ? "clearpart --none" : "clearpart --all --initlabel --disklabel=gpt --drives=" + all;
        foreach (var line in Bootloader(answers))
        {
            yield return line;
        }

        var secret = passphrase is null ? null : "--encrypted --luks-version=luks2 --passphrase=" + KickstartText.Quote(passphrase);
        var level = storage.Raid switch { LinuxRaid.None => null, LinuxRaid.Raid0 => "RAID0", LinuxRaid.Raid5 => "RAID5", LinuxRaid.Raid6 => "RAID6", LinuxRaid.Raid10 => "RAID10", _ => "RAID1" };
        var disks = Enumerable.Range(1, storage.Disks.Count).ToList();
        var (member, tree) = (0, 0);
        foreach (var volume in storage.Volumes.Where(v => !v.IsLogical))
        {
            var tag = install.Firmware == LinuxFirmware.Automatic ? volume.Kind switch { LinuxVolumeKind.Efi => "@EFI@", LinuxVolumeKind.BiosBoot => "@BIOS@", _ => null } : null;
            if (volume.Kind == LinuxVolumeKind.BiosBoot)
            {
                foreach (var disk in level is null ? [place is null ? Disk(1) : Boot] : disks.Select(Disk))
                {
                    yield return $"{tag}{(level is null || place is null ? null : "@IN@")}part biosboot --fstype=biosboot --size=1 --ondisk={disk}";
                }

                if (level is not null && place is not null)
                {
                    yield return $"{tag}@OUT@part biosboot --fstype=biosboot --size=1 --ondisk={Boot}";
                }

                continue;
            }

            // Le chargeur de démarrage lit la partition EFI et /boot : un miroir, toujours.
            var isEncrypted = volume.IsEncrypted;
            var isEfiMoved = volume.Kind == LinuxVolumeKind.Efi && place is not null;
            var lines = level is null
                ? Volume(volume, "part", $"--ondisk={(isEfiMoved ? Boot : Disk(volume.Disk))}", isEncrypted ? secret : null)
                : Raid(volume, volume.Kind is LinuxVolumeKind.Efi or LinuxVolumeKind.Boot ? "RAID1" : level, isEncrypted ? secret : null);
            foreach (var line in lines)
            {
                yield return tag + (level is not null && isEfiMoved ? "@IN@" : null) + line;
            }

            foreach (var line in level is not null && isEfiMoved ? Volume(volume, "part", "--ondisk=" + Boot, null) : [])
            {
                yield return tag + "@OUT@" + line;
            }
        }

        if (storage.HasGroup)
        {
            var group = storage.Group ?? answers.Image.Distribution ?? "linux";
            var volumes = new List<string>();
            if (level is null)
            {
                foreach (var disk in disks)
                {
                    volumes.Add(string.Create(CultureInfo.InvariantCulture, $"pv.{disk}"));
                    yield return Join($"part {volumes[^1]} --size=1024 --grow --ondisk={Disk(disk)}", secret);
                }
            }
            else
            {
                member++;
                foreach (var disk in disks)
                {
                    yield return $"part {Member(member, disk)} --size=1024 --grow --ondisk={Disk(disk)}";
                }

                volumes.Add("pv.1");
                yield return Join($"raid pv.1 --level={level} --device=pv", secret, string.Join(' ', disks.Select(d => Member(member, d))));
            }

            yield return $"volgroup {KickstartText.Quote(group)} {string.Join(' ', volumes)}";
            foreach (var line in storage.Volumes.Where(v => v.IsLogical).SelectMany(v => Volume(v, "logvol", $"--vgname={KickstartText.Quote(group)} --name={KickstartText.Quote(v.Name)}", null)))
            {
                yield return line;
            }
        }

        // Fedora échange en mémoire compressée ; les autres créent un espace sur le disque.
        if (install.SwapMegabytes is null && answers.Image.Distribution != "fedora" && storage.Volumes.All(v => v.Kind != LinuxVolumeKind.Swap && v.Partition is null) && level is null)
        {
            yield return storage.HasGroup
                ? $"logvol swap --recommended --fstype=swap --vgname={KickstartText.Quote(storage.Group ?? answers.Image.Distribution ?? "linux")} --name=swap"
                : Join($"part swap --recommended --fstype=swap --ondisk={Disk(1)}", secret);
        }

        IEnumerable<string> Volume(LinuxVolume volume, string command, string place, string? encryption)
        {
            var partition = volume.Partition;
            var mount = volume.Kind == LinuxVolumeKind.Swap ? "swap" : volume.Mount;
            var type = volume.Kind == LinuxVolumeKind.Efi ? "efi" : volume.FileSystem;
            var size = volume.Megabytes is { } megabytes ? string.Create(CultureInfo.InvariantCulture, $"--size={megabytes}") : "--size=1024 --grow";
            string?[] options = [KickstartText.Option("label", partition?.Label), KickstartText.Option("fsoptions", partition?.Options)];
            if (Existing(volume) is { } device)
            {
                // Une partition gardée se retrouve par son numéro, son étiquette ou son UUID.
                return [Join($"part {mount} --onpart={device}", partition!.Keep ? "--noformat" : $"--fstype={type}", partition.Keep ? null : encryption, partition.Keep ? options[1] : Join(options))];
            }

            if (type == "btrfs" && command == "part")
            {
                var name = string.Create(CultureInfo.InvariantCulture, $"btrfs.{++tree}");
                var label = partition?.Label is { Length: > 0 } own ? own : volume.Name;
                return
                [
                    Join($"part {name} {size} {place}", encryption),
                    $"btrfs none --label={KickstartText.Quote(label)} {name}",
                    Join($"btrfs {mount} --subvol --name={KickstartText.Quote(volume.Name)}", $"LABEL={KickstartText.Quote(label)}"),
                ];
            }

            return [Join($"{command} {mount} --fstype={type} {size} {place}", encryption, Join(options))];
        }

        IEnumerable<string> Raid(LinuxVolume volume, string raidLevel, string? encryption)
        {
            member++;
            var size = volume.Megabytes is { } megabytes ? string.Create(CultureInfo.InvariantCulture, $"--size={megabytes}") : "--size=1024 --grow";
            foreach (var disk in disks)
            {
                yield return $"part {Member(member, disk)} {size} --ondisk={Disk(disk)}";
            }

            var type = volume.Kind == LinuxVolumeKind.Efi ? "efi" : volume.FileSystem;
            yield return Join(
                $"raid {(volume.Kind == LinuxVolumeKind.Swap ? "swap" : volume.Mount)} --level={raidLevel} --device={KickstartText.Quote(volume.Name)} --fstype={type}",
                encryption, KickstartText.Option("label", volume.Partition?.Label), KickstartText.Option("fsoptions", volume.Partition?.Options), string.Join(' ', disks.Select(d => Member(member, d))));
        }
    }

    private const string Boot = "@BOOT@";

    /// <summary>En UEFI, Anaconda s'arrête si la partition EFI n'est pas sur le disque du chargeur : elle décide alors du disque.</summary>
    private static IEnumerable<string> Bootloader(LinuxAnswers answers)
    {
        var install = answers.Install;
        if (install.Bootloader?.Trim() == "none")
        {
            return ["bootloader --location=none"];
        }

        const string Line = "bootloader --boot-drive=";
        var efi = answers.Storage.Volumes.FirstOrDefault(v => v.Kind == LinuxVolumeKind.Efi);
        var bios = Place(install) is null ? Disk(1) : Boot;
        var uefi = efi is null ? bios : IsNamed(efi) ? "@ESP@" : Existing(efi) is not null || Place(install) is null ? Disk(efi.Disk) : Boot;
        return bios == uefi || install.Firmware == LinuxFirmware.Bios ? [Line + bios]
            : install.Firmware == LinuxFirmware.Uefi ? [Line + uefi]
            : ["@EFI@" + Line + uefi, "@BIOS@" + Line + bios];
    }

    private static string Join(params IEnumerable<string?> parts) => string.Join(' ', parts.Where(p => !string.IsNullOrEmpty(p)));

    private static string Disk(int number) => string.Create(CultureInfo.InvariantCulture, $"@{number}@");

    private static string Member(int array, int disk) => string.Create(CultureInfo.InvariantCulture, $"raid.{array}{disk:00}");

    /// <summary>Numéro d'une partition existante, ou null si elle est désignée autrement.</summary>
    private static string? Number(LinuxPartition? partition) => partition?.Device?.Trim() is { Length: > 0 } device && device.All(char.IsAsciiDigit) ? device : null;

    private static string? Existing(LinuxVolume volume) => volume.Partition?.Device?.Trim() is not { Length: > 0 } device ? null
        : Number(volume.Partition) is { } number ? string.Create(CultureInfo.InvariantCulture, $"@{volume.Disk}:{number}@")
        : device.StartsWith("/dev/", StringComparison.Ordinal) ? KickstartText.Quote(device["/dev/".Length..])
        : (Uuid().IsMatch(device) ? "UUID=" : "LABEL=") + KickstartText.Quote(device);
}
