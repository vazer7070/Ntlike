using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Linux.Install;

/// <summary>
/// Partitionnement d'un kickstart. Le poste choisit ses disques dans <c>%pre</c>, qui écrit les commandes dans <see cref="IncludeFile"/> :
/// <c>@1@</c>, <c>@2@</c>… y sont remplacés par leur nom, et les lignes d'un autre micrologiciel sont retirées.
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
        var text = new StringBuilder(LinuxDiskShell.Choose(storage, answers.Install.EraseDisk && storage.IsEncrypted));
        text.Append(CultureInfo.InvariantCulture, $"file={IncludeFile}\n: >$file\n");
        text.Append(CultureInfo.InvariantCulture, $"if [ $# = {count} ]; then\ncat >$file <<'NTLIKE'\n");
        text.AppendJoin('\n', Commands(answers, passphrase)).Append("\nNTLIKE\n");
        text.Append("""
            if [ -d /sys/firmware/efi ]; then other=BIOS; else other=EFI; fi
            sed -i -e "/^@$other@/d" -e 's/^@\(EFI\|BIOS\)@//' $file
            """).Append('\n');
        if (storage.KeepsExisting)
        {
            // La partition EFI et celle de GRUB du disque servent encore, sans être formatées ; un disque « msdos » n'en a pas pour GRUB.
            text.Append("""
                esp=$(ntl_disk_type "$1" c12a7328-f81f-11d2-ba4b-00a0c93ec93b 0xef)
                if [ -n "$esp" ]; then sed -i "s|^part /boot/efi .*|part /boot/efi --onpart=${esp#/dev/} --noformat|" $file; fi
                if [ -n "$(ntl_disk_type "$1" 21686148-6449-6e6f-744e-656564454649)" ] || [ "$(lsblk -dn -o PTTYPE "$1")" = dos ]; then sed -i '/^part biosboot /d' $file; fi
                """).Append('\n');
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

    private static IEnumerable<string> Commands(LinuxAnswers answers, string? passphrase)
    {
        var (storage, install) = (answers.Storage, answers.Install);
        // Une partition désignée par son nom peut être sur un autre disque, que rien d'autre ne doit toucher.
        var all = string.Join(',', Enumerable.Range(1, storage.Disks.Count).Select(Disk));
        if (storage.Volumes.All(v => Existing(v) is null || Number(v.Partition) is not null))
        {
            yield return "ignoredisk --only-use=" + all;
            yield return "zerombr";
        }

        yield return storage.KeepsExisting ? "clearpart --none" : "clearpart --all --initlabel --disklabel=gpt --drives=" + all;
        yield return Bootloader(install.Bootloader?.Trim());

        var secret = passphrase is null ? null : "--encrypted --luks-version=luks2 --passphrase=" + KickstartText.Quote(passphrase);
        var level = storage.Raid switch { LinuxRaid.None => null, LinuxRaid.Raid0 => "RAID0", LinuxRaid.Raid5 => "RAID5", LinuxRaid.Raid6 => "RAID6", LinuxRaid.Raid10 => "RAID10", _ => "RAID1" };
        var disks = Enumerable.Range(1, storage.Disks.Count).ToList();
        var (member, tree) = (0, 0);
        foreach (var volume in storage.Volumes.Where(v => !v.IsLogical))
        {
            var tag = install.Firmware == LinuxFirmware.Automatic ? volume.Kind switch { LinuxVolumeKind.Efi => "@EFI@", LinuxVolumeKind.BiosBoot => "@BIOS@", _ => null } : null;
            if (volume.Kind == LinuxVolumeKind.BiosBoot)
            {
                foreach (var disk in level is null ? [1] : disks)
                {
                    yield return $"{tag}part biosboot --fstype=biosboot --size=1 --ondisk={Disk(disk)}";
                }

                continue;
            }

            // Le chargeur de démarrage lit la partition EFI et /boot : un miroir, toujours.
            var isEncrypted = secret is not null && volume.Kind is LinuxVolumeKind.Data or LinuxVolumeKind.Swap;
            var lines = level is null
                ? Volume(volume, "part", $"--ondisk={Disk(volume.Disk)}", isEncrypted ? secret : null)
                : Raid(volume, volume.Kind is LinuxVolumeKind.Efi or LinuxVolumeKind.Boot ? "RAID1" : level, isEncrypted ? secret : null);
            foreach (var line in lines)
            {
                yield return tag + line;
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

    private static string Bootloader(string? place) => place switch
    {
        null or "" => "bootloader --boot-drive=" + Disk(1),
        "none" => "bootloader --location=none",
        _ => "bootloader --boot-drive=" + KickstartText.Quote(place.StartsWith("/dev/", StringComparison.Ordinal) ? place["/dev/".Length..] : place),
    };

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
