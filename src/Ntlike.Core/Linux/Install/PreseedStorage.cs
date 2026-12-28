using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Hosts;

namespace Ntlike.Core.Linux.Install;

/// <summary>Partitionnement d'un preseed : recettes de partman-auto, choix du disque sur le poste.</summary>
internal static class PreseedStorage
{
    /// <summary>
    /// partman-auto ne sait ni garder une partition choisie, ni se loger dans une place libre avec LVM, le chiffrement ou un RAID :
    /// l'installeur pose alors la question, plutôt que d'effacer.
    /// </summary>
    public static bool MustAsk(LinuxStorage storage) =>
        storage.KeepsExisting && (storage.HasGroup || storage.Raid != LinuxRaid.None || storage.Volumes.Any(v => v.Partition is { } p && (p.Keep || !string.IsNullOrWhiteSpace(p.Device))));

    /// <summary>Taille en Mo de 10⁶ octets, l'unité de partman.</summary>
    private static long Decimal(int megabytes) => (long)Math.Ceiling(megabytes * 1.048576);

    /// <summary>Recette, ou null si celle de l'installeur suffit.</summary>
    /// <param name="storage">Volumes demandés.</param>
    /// <param name="swapMegabytes">Espace d'échange demandé hors de la liste ; null = choix de l'installeur.</param>
    /// <param name="hasSwapFile">L'installeur d'Ubuntu crée un fichier d'échange.</param>
    public static string? Recipe(LinuxStorage storage, int? swapMegabytes, bool hasSwapFile)
    {
        if (storage.IsPlain && swapMegabytes is null)
        {
            return null;
        }

        var repeated = RepeatedLabels(storage);
        var volumes = storage.Volumes.Where(v => v.Disk == 1 || v.IsLogical).ToList();
        var parts = volumes.Select(v => Part(v, hasLabel: !repeated.Contains(v))).ToList();
        if (swapMegabytes is null && !hasSwapFile && volumes.All(v => v.Kind != LinuxVolumeKind.Swap) && volumes.All(v => v.Partition is null))
        {
            parts.Insert(parts.Count - 1, "512 1024 1024 linux-swap " + (storage.HasGroup ? "$lvmok{ } " : string.Empty) + "$reusemethod{ } method{ swap } format{ } .");
        }

        return "ntlike :: " + string.Join(' ', parts);
    }

    /// <summary>Plus petite partition EFI que partman accepte sans question, en Mo (« partman-efi/too_small_efi »).</summary>
    internal const int MinimumEfi = 35;

    /// <summary>Partitions dont l'étiquette est déjà celle d'une autre : partman s'arrêterait (« partman-target/same_label »). Il compare par disque : ni les volumes LVM, ni les RAID.</summary>
    internal static IReadOnlyList<LinuxVolume> RepeatedLabels(LinuxStorage storage) => storage.Raid != LinuxRaid.None ? [] : storage.Volumes
        .Where(v => v is { Disk: 1, IsLogical: false, Kind: LinuxVolumeKind.Data or LinuxVolumeKind.Boot, Label: not null }).GroupBy(v => v.Label, StringComparer.Ordinal).SelectMany(g => g.Skip(1)).ToList();

    private static string Part(LinuxVolume volume, bool hasLabel = true)
    {
        List<string> words = volume.Kind switch
        {
            LinuxVolumeKind.BiosBoot => ["1 1 1 free", "$iflabel{ gpt }", "$reusemethod{ }", "method{ biosgrub }"],
            LinuxVolumeKind.Efi => [Sizes(volume with { Megabytes = Math.Max(volume.Megabytes ?? MinimumEfi, MinimumEfi) }) + " fat32", "$iflabel{ gpt }", "$reusemethod{ }", "method{ efi }", "format{ }"],
            LinuxVolumeKind.Swap => [Sizes(volume) + " linux-swap", "$reusemethod{ }", "method{ swap }", "format{ }"],
            _ =>
            [
                // Type de la partition seulement ; le système de fichiers vient de filesystem{ }.
                $"{Sizes(volume)} {(volume.FileSystem is "ext2" or "ext3" or "xfs" or "jfs" ? volume.FileSystem : "ext4")}",
                .. volume.Mount == "/boot" ? ["$bootable{ }"] : Array.Empty<string>(),
                "method{ format }", "format{ }", "use_filesystem{ }", $"filesystem{{ {volume.FileSystem} }}", $"mountpoint{{ {volume.Mount} }}",
                .. (volume.Partition?.Options ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(o => $"options/{o}{{ {o} }}"),
                .. hasLabel && volume.Label is { } label ? [$"label{{ {label} }}"] : Array.Empty<string>(),
            ],
        };
        if (volume.IsLogical)
        {
            words.Add("$lvmok{ }");

            // Sans in_vg{ } : partman exigerait alors un volume physique nommé ; il n'y a qu'un groupe, celui de new_vg_name.
            words.Add($"lv_name{{ {volume.Name} }}");
        }

        return string.Join(' ', words) + " .";
    }

    /// <summary>« minimum priorité maximum » ; -1 : tout le reste.</summary>
    private static string Sizes(LinuxVolume volume)
    {
        if (volume.Megabytes is not { } size)
        {
            return volume.Mount == "/" ? "2500 1000000 -1" : "500 1000000 -1";
        }

        var value = Decimal(size).ToString(CultureInfo.InvariantCulture);
        return $"{value} {value} {value}";
    }

    /// <summary>Recettes d'un RAID : ce que reçoit chaque disque, puis ce que devient chaque RAID.</summary>
    /// <remarks>Les disques sont nommés sur le poste : <c>@1@</c>, <c>@2@</c>… sont remplacés par <see cref="Command"/>.</remarks>
    public static (string Disks, string Arrays) Raid(LinuxStorage storage)
    {
        var level = storage.Raid switch { LinuxRaid.Raid0 => "0", LinuxRaid.Raid5 => "5", LinuxRaid.Raid6 => "6", LinuxRaid.Raid10 => "10", _ => "1" };
        var parts = storage.Volumes.Where(v => v.Kind is LinuxVolumeKind.BiosBoot or LinuxVolumeKind.Efi).Select(v => Part(v)).ToList();
        var arrays = new List<string>();
        foreach (var volume in storage.Volumes.Where(v => !v.IsLogical && v.Kind is not (LinuxVolumeKind.BiosBoot or LinuxVolumeKind.Efi)).OrderBy(v => v.Megabytes is null))
        {
            Add(Sizes(volume), volume.Kind == LinuxVolumeKind.Swap ? "swap -" : $"{volume.FileSystem} {volume.Mount}", volume.Mount == "/boot" ? "1" : level);
        }

        if (storage.HasGroup)
        {
            Add("2500 1000000 -1", "lvm -", level);

            // defaultignore : le premier passage, qui découpe les disques, y ferait une partition de chaque volume.
            parts.AddRange(storage.Volumes.Where(v => v.IsLogical).Select(v => Part(v).Replace("$lvmok{ }", "$defaultignore{ } $lvmok{ }", StringComparison.Ordinal)));
        }

        return ("ntlike :: " + string.Join(' ', parts), string.Join(' ', arrays));

        void Add(string sizes, string content, string raidLevel)
        {
            parts.Add($"{sizes} raid $lvmignore{{ }} $primary{{ }} method{{ raid }} .");
            var number = parts.Count;
            var devices = string.Join('#', Enumerable.Range(1, storage.Disks.Count).Select(i => string.Create(CultureInfo.InvariantCulture, $"@{i}@{number}")));
            arrays.Add(string.Create(CultureInfo.InvariantCulture, $"{raidLevel} {storage.Disks.Count} 0 {content} {devices} ."));
        }
    }

    /// <summary>
    /// L'installeur ne chiffre que le premier disque de <c>partman-auto/disk</c> : ses programmes, en mémoire, reçoivent ici tous les disques.
    /// La phrase de passe reste connue jusqu'au dernier, puis elle est effacée.
    /// </summary>
    internal const string EncryptEveryDisk =
        """sed -i 's/autopartition-crypto "$id"/autopartition-crypto "$(echo $(for x in $disks; do echo $(dev_to_partman $x); done))"/' /lib/partman/display.d/10initial_auto; """
        + """sed -i -e 's/auto_lvm_prepare $dev /auto_lvm_prepare "$dev" /' -e '/found = yes \] && break/d' -e 's/^crypto_setup no.*/&; db_set partman-crypto\/passphrase ""; db_set partman-crypto\/passphrase-again ""/' /bin/autopartition-crypto; """
        + """sed -i -e '/^.\{0,1\}db_set partman-crypto/d' -e '/db_set $templ false/,/seen false/d' /bin/blockdev-keygen""";

    /// <summary>
    /// Commande qui choisit les disques juste avant le partitionnement, pour le sh de l'installeur ; vide si le preset les nomme.
    /// Mêmes règles que <c>disks.sh</c> ; elle échoue, et l'installeur le dit, si une règle ne trouve aucun disque.
    /// </summary>
    /// <param name="storage">Disques demandés.</param>
    /// <param name="setsBootloader">Donne aussi le premier disque au chargeur de démarrage.</param>
    /// <param name="raid">Recette de RAID dont les disques sont à nommer, ou null.</param>
    public static string Command(LinuxStorage storage, bool setsBootloader, string? raid)
    {
        if (raid is null && storage.Disks.All(d => d.IsExact))
        {
            return string.Empty;
        }

        // $m : disques qui portent un système de fichiers monté, donc celui du support, sous ses partitions, ses boucles et ses volumes.
        // $a : « taille rota chemin », du plus petit au plus grand ; $l : les mêmes par nom, 2 avant 10 ; $t : disques déjà pris.
        var text = new List<string>
        {
            // Lu à l'écran si la commande échoue : l'installeur la montre depuis son début.
            "n='Aucun disque pour cette installation'",
            "m=' '",
            "u() { for y in /sys/class/block/$1/slaves/*; do [ ! -e $y ] || u ${y##*/}; done; y=$(readlink -f /sys/class/block/$1); [ ! -e $y/partition ] || y=${y%/*}; m=\"$m${y##*/} \"; }",
            "while read s r; do case $s in /dev/*) s=$(readlink -f $s); u ${s##*/};; esac; done </proc/mounts",
            "a=$(for x in $(list-devices disk); do b=/sys/block/${x#/dev/}; case \"$m\" in *\" ${x#/dev/} \"*) continue;; esac; [ \"$(cat $b/size)\" != 0 ] && [ \"$(cat $b/ro)\" != 1 ] && echo \"$(cat $b/size) $(cat $b/queue/rotational) $x\"; done | sort -n)",
            "l=$(echo \"$a\" | while read s r x; do echo \"$(echo $x | sed -e 's/[0-9][0-9]*/000&/g' -e 's/0*\\([0-9]\\{4\\}\\)/\\1/g') $x\"; done | sort | sed 's/.* //')",
            "t=''",
            "p() { case \" $t \" in *\" $1 \"*) return 1;; esac; [ -n \"$1\" ]; }",
        };
        foreach (var rule in storage.Disks)
        {
            var body = rule.Choice switch
            {
                LinuxDiskChoice.Smallest => "d=$(echo \"$a\" | while read s r x; do p $x && echo $x; done | head -n 1)",
                LinuxDiskChoice.Ssd => "d=$(echo \"$a\" | while read s r x; do [ \"$r\" = 0 ] && p $x && echo $x; done | tail -n 1)",
                LinuxDiskChoice.HardDisk => "d=$(echo \"$a\" | while read s r x; do [ \"$r\" = 1 ] && p $x && echo $x; done | tail -n 1)",
                LinuxDiskChoice.First => "d=$(for x in $l; do p $x && echo $x; done | head -n 1)",
                LinuxDiskChoice.Path when rule.IsExact => "d=" + LinuxShell.Quote(rule.Value),
                LinuxDiskChoice.Path => $"d=$(for x in $l; do for y in $x $(udevadm info -q symlink -n $x | sed 's|[^ ][^ ]*|/dev/&|g'); do case $y in {Glob(rule.Value)}) p $x && echo $x;; esac; done; done | head -n 1)",
                LinuxDiskChoice.Name => "d=$(for x in $l; do b=/sys/block/${x#/dev/}/device; { udevadm info -q property -n $x | sed -n -e 's/^ID_SERIAL=//p' -e 's/^ID_SERIAL_SHORT=//p' -e 's/^ID_MODEL=//p'; cat $b/model $b/serial 2>/dev/null; }"
                    + $" | while read v; do case \"$v\" in {Glob(rule.Pattern)}) p $x && echo $x;; esac; done; done | head -n 1)",
                _ => "d=$(echo \"$a\" | while read s r x; do p $x && echo $x; done | tail -n 1)",
            };
            text.Add(body);

            // Un disque qui n'existe pas arrête partman ; sans rien, il prendrait de lui-même le seul qui reste.
            text.Add("[ -n \"$d\" ] || { debconf-set partman-auto/disk /dev/none; exit 1; }");
            text.Add("t=\"$t $d\"");
        }

        text.Add("set -- $t");
        text.Add("debconf-set partman-auto/disk \"$*\"" + (setsBootloader ? "; debconf-set grub-installer/bootdev \"" + (storage.Raid == LinuxRaid.None ? "$1" : "$*") + "\"" : string.Empty));
        if (raid is not null)
        {
            // Les partitions d'un disque dont le nom finit par un chiffre ont un « p » de plus.
            text.Add($"r={LinuxShell.Quote(raid)}");
            text.Add("i=0");
            text.Add("for d in \"$@\"; do i=$((i+1)); case $d in *[0-9]) d=${d}p;; esac; r=$(echo \"$r\" | sed \"s|@$i@|$d|g\"); done");
            text.Add("debconf-set partman-auto-raid/recipe \"$r\"");
        }

        return string.Join("; ", text);
    }

    /// <summary>
    /// Commande qui met dans le fstab du système installé les options de montage du preset : partman n'écrit que celles de ses listes, sans
    /// « nofail » ni « compress= ». Le sous-volume Btrfs qu'il a créé reste.
    /// </summary>
    /// <returns>Une commande, ou rien.</returns>
    public static IEnumerable<string> MountOptions(LinuxStorage storage)
    {
        var script = new List<string>();
        foreach (var volume in storage.Volumes)
        {
            var options = string.Join(',', (volume.Partition?.Options ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
            if (options.Length == 0)
            {
                continue;
            }

            var mount = Regex.Replace(volume.Kind == LinuxVolumeKind.Swap ? "none" : volume.Mount, @"[][\\.*^$+?(){}|~]", @"\$0", RegexOptions.CultureInvariant);
            var text = Regex.Replace(options, @"[\\&~]", @"\$0", RegexOptions.CultureInvariant);
            var line = $"s~^([^[:space:]#][^[:space:]]*[[:space:]]+{mount}[[:space:]]+[^[:space:]]+[[:space:]]+)[^[:space:]]*";
            if (!options.Contains("subvol", StringComparison.Ordinal))
            {
                script.AddRange([$"{line}(subvol=[^,[:space:]]*)[^[:space:]]*~\\1{text},\\2~", "t"]);
            }

            script.Add($"{line}~\\1{text}~");
        }

        return script.Count == 0 ? [] : [$"sed -r -i {string.Join(' ', script.Select(s => "-e " + (s == "t" ? s : LinuxShell.Quote(s))))} /target/etc/fstab"];
    }

    /// <summary>Motif de <c>case</c> : seul <c>*</c> et <c>?</c> agissent, le reste est pris tel quel.</summary>
    internal static string Glob(string pattern) => string.Concat(pattern.Select(c => c is '*' or '?' ? c.ToString() : char.IsAsciiLetterOrDigit(c) || c is '/' or '_' or '-' or '.' ? c.ToString() : LinuxShell.Quote(c.ToString())));
}
