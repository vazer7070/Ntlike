using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Linux.Install;

/// <summary>Clé <c>storage</c> d'un autoinstall : disposition toute faite de Subiquity, sinon liste d'actions de curtin.</summary>
internal static partial class AutoinstallStorage
{
    /// <summary>Clé lue par <c>storage.py</c>, sur le poste : disques à trouver, partitions existantes gardées ou reprises. Subiquity l'ignore.</summary>
    internal const string HelperKey = "ntlike";

    /// <summary>
    /// En UEFI, Subiquity veut « grub_device » sur la partition EFI ; en BIOS, curtin poserait alors GRUB dans cette partition.
    /// Le micrologiciel n'est connu que sur le poste : la clé y est ajoutée avant que Subiquity relise le fichier.
    /// </summary>
    internal const string FirmwareCommand = @"[ ! -d /sys/firmware/efi ] || sed -i 's/^\( *\)flag: boot$/&\n\1grub_device: true/' /autoinstall.yaml";

    /// <summary>
    /// Liste des volumes ZFS que systemd lit au démarrage. Sans elle, ils sont montés les derniers, par-dessus <c>/boot/efi</c> et le journal du système.
    /// Écrite par le programme de ZFS du système installé, dont la racine est encore <c>/target</c>.
    /// </summary>
    internal const string ZfsListCommand = "curtin in-target -- sh -c 'd=/etc/zfs; mkdir -p $d/zfs-list.cache; for p in $(zpool list -H -o name); do "
        + ": >$d/zfs-list.cache/$p; ZEVENT_POOL=$p ZED_ZEDLET_DIR=$d/zed.d ZEVENT_SUBCLASS=history_event ZEVENT_HISTORY_INTERNAL_NAME=create ZFS=zfs "
        + "$d/zed.d/history_event-zfs-list-cacher.sh; sed -i \"s|\\t/target/\\{0,1\\}|\\t/|\" $d/zfs-list.cache/$p; done' || true";

    /// <summary>Les partitions existantes ne se connaissent que sur le poste : <c>storage.py</c> complète la liste avant l'installation.</summary>
    /// <remarks>
    /// Subiquity sait seul prendre une place libre, mais pas sur un disque dont les partitions de démarrage sont celles de l'autre micrologiciel ;
    /// il garde ZFS, qu'une liste d'actions ne sait pas décrire.
    /// </remarks>
    private static bool KeepsPartitions(LinuxStorage storage) => storage is { IsAsked: false, KeepsExisting: true } && !(storage.IsPlain && storage.Volumes.Any(v => v.FileSystem == "zfs"));

    /// <summary>
    /// <c>storage.py</c> trouve aussi les disques : Subiquity les trie par WWN et peut prendre le support d'installation. Un chemin exact lui suffit,
    /// sauf un lien, qu'il ne suit pas.
    /// </summary>
    public static bool NeedsHelper(LinuxStorage storage) => !storage.IsAsked
        && (KeepsPartitions(storage) || storage.Disks.Any(d => !d.IsExact || d.Value.StartsWith("/dev/disk/", StringComparison.Ordinal)));

    /// <summary>La place de GRUB dépend du micrologiciel du poste (<see cref="FirmwareCommand"/>) ; <c>storage.py</c> s'en charge parmi des partitions gardées.</summary>
    public static bool NeedsFirmware(LinuxAnswers answers) => answers is { Storage: { IsAsked: false, IsPlain: false }, Install.Firmware: LinuxFirmware.Automatic }
        && !UsesTpmLayout(answers) && !KeepsPartitions(answers.Storage) && answers.Storage.Volumes.Any(v => v.Kind == LinuxVolumeKind.Efi);

    /// <summary>Disque demandé pour le chargeur en BIOS, quand il est donné par son chemin.</summary>
    public static string? BootDevice(LinuxAnswers answers) => answers.Install.Bootloader?.Trim() is { Length: > 0 } device and not "none" ? device : null;

    public static JsonObject Write(LinuxAnswers answers)
    {
        var (storage, result) = (answers.Storage, Plan(answers));
        if (NeedsHelper(storage))
        {
            var helper = new JsonObject { ["disks"] = new JsonArray([.. storage.Disks.Select(d => new JsonArray([.. LinuxDiskShell.Words(d).Select(w => JsonValue.Create(w))]))]) };
            if (KeepsPartitions(storage))
            {
                helper["existing"] = true;
            }

            result[HelperKey] = helper;
        }

        return result;
    }

    private static JsonObject Plan(LinuxAnswers answers)
    {
        var storage = answers.Storage;
        var install = answers.Install;
        if (UsesTpmLayout(answers))
        {
            return new JsonObject { ["layout"] = new JsonObject { ["name"] = "hybrid", ["encrypted"] = true, ["match"] = Match(storage.Disks[0]) } };
        }

        if (storage.IsPlain && !KeepsPartitions(storage))
        {
            var isLvm = storage.HasGroup && install.FileSystem != "zfs";
            var layout = new JsonObject { ["name"] = install.FileSystem == "zfs" ? "zfs" : isLvm ? "lvm" : "direct" };
            if (storage.KeepsExisting)
            {
                layout["mode"] = "use_gap";
                if (storage.Disks[0].Choice is LinuxDiskChoice.Path or LinuxDiskChoice.Name or LinuxDiskChoice.Ssd or LinuxDiskChoice.HardDisk)
                {
                    layout["match"] = Match(storage.Disks[0]);
                }
            }
            else
            {
                layout["match"] = Match(storage.Disks[0]);
            }

            if (isLvm)
            {
                layout["sizing-policy"] = "all";
            }

            if (answers.Passphrase() is { } passphrase)
            {
                layout["password"] = passphrase;
            }

            var plain = new JsonObject { ["layout"] = layout };
            if (install.SwapMegabytes is { } swap)
            {
                plain["swap"] = new JsonObject { ["size"] = swap == 0 ? 0 : Size(swap) };
            }

            return plain;
        }

        var result = new JsonObject { ["config"] = new Builder(answers).Build() };
        if (storage.Volumes.Any(v => v.Kind == LinuxVolumeKind.Swap) || install.SwapMegabytes == 0)
        {
            result["swap"] = new JsonObject { ["size"] = 0 };
        }
        else if (install.SwapMegabytes is { } swap)
        {
            result["swap"] = new JsonObject { ["size"] = Size(swap) };
        }

        return result;
    }

    /// <summary>Chiffrement ouvert par le TPM sans phrase de passe : seulement la variante de l'image prévue pour cela.</summary>
    internal static bool UsesTpmLayout(LinuxAnswers answers) => answers.Install.Tpm && !answers.Storage.IsEncrypted && !answers.Storage.IsAsked
        && answers.Image.Variants.FirstOrDefault(v => v.Id == answers.Install.Variant || (answers.Install.Variant is null && v.IsDefault)) is { Alternates.Count: > 0 };

    /// <summary>Ce que Subiquity comprend de la règle ; <c>storage.py</c> met à la place le chemin trouvé.</summary>
    private static JsonObject Match(LinuxDiskRule rule) => rule.Choice switch
    {
        LinuxDiskChoice.Smallest => new JsonObject { ["size"] = "smallest" },
        LinuxDiskChoice.Ssd => new JsonObject { ["ssd"] = true, ["size"] = "largest" },
        LinuxDiskChoice.HardDisk => new JsonObject { ["ssd"] = false, ["size"] = "largest" },
        LinuxDiskChoice.First => [],
        LinuxDiskChoice.Path => new JsonObject { ["path"] = rule.Value },

        // Le numéro de série que lit Subiquity commence par le modèle.
        LinuxDiskChoice.Name => new JsonObject { ["serial"] = rule.Pattern },
        _ => new JsonObject { ["size"] = "largest" },
    };

    private static JsonNode Size(int? megabytes) => megabytes is { } value ? value.ToString(CultureInfo.InvariantCulture) + "M" : -1;

    /// <summary>Fonctions de ZFS que GRUB sait lire (« zfs_boot_features » de Subiquity).</summary>
    private static readonly string[] BootFeatures =
    [
        "async_destroy", "bookmarks", "embedded_data", "empty_bpobj", "enabled_txg", "extensible_dataset", "filesystem_limits", "hole_birth", "large_blocks", "lz4_compress",
        "spacemap_histogram",
    ];

    /// <summary>Volumes du système que l'installeur d'Ubuntu sépare de la racine (« guided_zfs »).</summary>
    private static readonly string[] SystemSets =
    [
        "/var", "/var/lib", "/var/lib/AccountsService", "/var/lib/apt", "/var/lib/dpkg", "/var/lib/NetworkManager", "/srv", "/usr", "/usr/local", "/var/games", "/var/log", "/var/mail",
        "/var/snap", "/var/spool", "/var/www",
    ];

    [GeneratedRegex("[^A-Za-z0-9_.-]", RegexOptions.CultureInvariant)]
    private static partial Regex PoolLetters();

    private sealed class Builder(LinuxAnswers answers)
    {
        private readonly LinuxStorage _storage = answers.Storage;
        private readonly JsonArray _actions = [];
        private readonly List<JsonObject> _mounts = [];
        private readonly List<JsonObject> _pools = [];
        private readonly string? _passphrase = answers.Passphrase();
        private int _containers;

        public JsonArray Build()
        {
            var isBios = answers.Install.Firmware != LinuxFirmware.Uefi;
            var count = _storage.Raid != LinuxRaid.None || _storage.IsPool || (_storage.HasGroup && _storage.Disks.Count > 1) ? _storage.Disks.Count : Math.Max(1, _storage.Volumes.Max(v => v.Disk));
            for (var i = 1; i <= count; i++)
            {
                _actions.Add(new JsonObject
                {
                    ["type"] = "disk",
                    ["id"] = Disk(i),
                    ["match"] = Match(_storage.Disks[i - 1]),
                    ["ptable"] = "gpt",
                    ["preserve"] = _storage.KeepsExisting,

                    // Subiquity refuse une liste sans place pour GRUB : ce disque en BIOS, la partition EFI en UEFI.
                    ["grub_device"] = isBios && (i == 1 || _storage.Raid != LinuxRaid.None),
                });
                if (!_storage.KeepsExisting)
                {
                    _actions[^1]!["wipe"] = "superblock-recursive";
                }
            }

            var groups = new List<string>();
            var others = _storage.IsPool ? Enumerable.Range(2, count - 1).Select(i => Disk(i) + "-1").ToList() : [];
            foreach (var id in others)
            {
                _actions.Add(new JsonObject { ["type"] = "partition", ["id"] = id, ["device"] = id[..^2], ["size"] = -1 });
            }

            if (_storage.Raid == LinuxRaid.None)
            {
                for (var i = 1; i <= count; i++)
                {
                    var disk = i;
                    var mine = _storage.Volumes.Where(v => !v.IsLogical && v.Disk == disk).ToList();
                    Fill(Disk(i), mine, _storage.HasGroup && (i == 1 || count == _storage.Disks.Count) ? groups : null);
                }
            }
            else if (_storage.Raid == LinuxRaid.Raid1 && _storage.Volumes.Any(IsOwnMirror))
            {
                Mirror(count, groups);
            }
            else
            {
                var members = new JsonArray();
                for (var i = 1; i <= count; i++)
                {
                    BootPartitions(i);
                    var member = $"{Disk(i)}-raid";
                    _actions.Add(new JsonObject { ["type"] = "partition", ["id"] = member, ["device"] = Disk(i), ["size"] = -1 });
                    members.Add(member);
                }

                var inside = _storage.Volumes.Where(v => !v.IsLogical && !IsBootPartition(v)).ToList();

                // Un volume ZFS se pose sur une partition, jamais sur le RAID entier.
                var isWhole = inside.Count + (_storage.HasGroup ? 1 : 0) == 1 && inside.All(v => v.FileSystem != "zfs");
                Raid("raid", 0, members, isWhole);
                if (!isWhole)
                {
                    Fill("raid", inside, _storage.HasGroup ? groups : null);
                }
                else if (_storage.HasGroup)
                {
                    groups.Add(Container("raid"));
                }
                else
                {
                    Format(inside[0].IsEncrypted ? Container("raid") : "raid", inside[0]);
                }
            }

            if (groups.Count > 0)
            {
                _actions.Add(new JsonObject { ["type"] = "lvm_volgroup", ["id"] = "group", ["name"] = _storage.Group ?? "ubuntu-vg", ["devices"] = new JsonArray([.. groups.Select(g => JsonValue.Create(g))]) });
                foreach (var volume in _storage.Volumes.Where(v => v.IsLogical))
                {
                    var id = "volume-" + volume.Name;
                    _actions.Add(new JsonObject { ["type"] = "lvm_partition", ["id"] = id, ["volgroup"] = "group", ["name"] = volume.Name, ["size"] = Size(volume.Megabytes) });
                    Format(id, volume);
                }
            }

            foreach (var action in _pools)
            {
                if (action["vdevs"] is JsonArray vdevs && (string?)action["pool"] == "rpool")
                {
                    others.ForEach(o => vdevs.Add(o));
                }

                _actions.Add(action);
            }

            foreach (var mount in _mounts.OrderBy(m => (string?)m["path"], StringComparer.Ordinal))
            {
                _actions.Add(mount);
            }

            return _actions;
        }

        private static bool IsBootPartition(LinuxVolume volume) => volume.Kind is LinuxVolumeKind.BiosBoot or LinuxVolumeKind.Efi;

        /// <summary>ZFS tient lui-même ses copies, qu'il vérifie et répare ; posé sur un RAID, il ne le peut pas.</summary>
        private static bool IsOwnMirror(LinuxVolume volume) => volume is { FileSystem: "zfs", IsLogical: false, IsEncrypted: false };

        /// <summary>Partitions de démarrage d'un disque de RAID. Une seule partition EFI est montée ; curtin remplit celles des autres disques.</summary>
        private int BootPartitions(int disk)
        {
            var number = 0;
            foreach (var volume in _storage.Volumes.Where(IsBootPartition))
            {
                Add(Disk(disk), $"{Disk(disk)}-{++number}", disk == 1 ? volume : volume with { Mount = string.Empty });
            }

            return number;
        }

        private void Raid(string id, int number, JsonArray members, bool isWhole)
        {
            var raid = new JsonObject
            {
                ["type"] = "raid", ["id"] = id, ["name"] = string.Create(CultureInfo.InvariantCulture, $"md{number}"), ["raidlevel"] = Level(_storage.Raid), ["devices"] = members,
                ["spare_devices"] = new JsonArray(),
            };
            if (!isWhole)
            {
                raid["ptable"] = "gpt";
            }

            _actions.Add(raid);
        }

        /// <summary>
        /// Miroir d'un système en ZFS : chaque volume a la même partition sur tous les disques. curtin ne crée un volume ZFS que sur l'une d'elles ;
        /// <c>storage.py</c> y ajoute les autres à la fin de l'installation. Les autres volumes ont chacun leur RAID.
        /// </summary>
        private void Mirror(int count, List<string> groups)
        {
            var volumes = _storage.Volumes.Where(v => !v.IsLogical && !IsBootPartition(v)).OrderBy(v => v.Megabytes is null).ToList();
            var places = new List<List<string>>();
            for (var i = 1; i <= count; i++)
            {
                var number = BootPartitions(i);
                var mine = new List<string>();
                foreach (var size in volumes.Select(v => v.Megabytes).Concat(_storage.HasGroup ? [null] : []))
                {
                    var id = $"{Disk(i)}-{++number}";
                    _actions.Add(new JsonObject { ["type"] = "partition", ["id"] = id, ["device"] = Disk(i), ["size"] = Size(size) });
                    mine.Add(id);
                }

                places.Add(mine);
            }

            var raids = 0;
            for (var i = 0; i < places[0].Count; i++)
            {
                var (volume, members) = (i < volumes.Count ? volumes[i] : null, places.ConvertAll(p => p[i]));
                if (volume is not null && IsOwnMirror(volume))
                {
                    Pool(members[0], volume, members[1..]);
                    continue;
                }

                var id = $"raid{raids}";
                Raid(id, raids++, new JsonArray([.. members.Select(m => JsonValue.Create(m))]), isWhole: true);
                if (volume is null)
                {
                    groups.Add(Container(id));
                }
                else
                {
                    Format(volume.IsEncrypted ? Container(id) : id, volume);
                }
            }
        }

        /// <summary>Partitions d'un disque ou d'un RAID ; ce qui prend le reste passe à la fin.</summary>
        private void Fill(string device, List<LinuxVolume> volumes, List<string>? groups)
        {
            var number = 0;
            foreach (var volume in volumes.OrderBy(v => v.Megabytes is null))
            {
                Add(device, string.Create(CultureInfo.InvariantCulture, $"{device}-{++number}"), volume);
            }

            if (groups is not null)
            {
                var id = $"{device}-lvm";
                _actions.Add(new JsonObject { ["type"] = "partition", ["id"] = id, ["device"] = device, ["size"] = -1 });
                groups.Add(Container(id));
            }
        }

        private void Add(string device, string id, LinuxVolume volume)
        {
            var action = new JsonObject { ["type"] = "partition", ["id"] = id, ["device"] = device, ["size"] = Size(volume.Megabytes) };
            if (volume.Kind is LinuxVolumeKind.BiosBoot or LinuxVolumeKind.Efi)
            {
                action["flag"] = volume.Kind == LinuxVolumeKind.Efi ? "boot" : "bios_grub";
                if (volume.Kind == LinuxVolumeKind.Efi && answers.Install.Firmware == LinuxFirmware.Uefi)
                {
                    action["grub_device"] = true;
                }
            }
            else if (volume is { Kind: LinuxVolumeKind.Swap, IsEncrypted: false })
            {
                action["flag"] = "swap";
            }

            if (volume.Partition is { } partition && !string.IsNullOrWhiteSpace(partition.Device))
            {
                action[HelperKey] = new JsonObject { ["device"] = partition.Device.Trim(), ["keep"] = partition.Keep };
            }

            _actions.Add(action);
            if (volume.Kind != LinuxVolumeKind.BiosBoot)
            {
                Format(volume.IsEncrypted ? Container(id) : id, volume);
            }
        }

        /// <summary>Conteneur chiffré posé sur une partition ou un RAID ; lui-même si l'installation ne chiffre rien.</summary>
        private string Container(string volume)
        {
            if (_passphrase is null)
            {
                return volume;
            }

            var name = string.Create(CultureInfo.InvariantCulture, $"dm_crypt-{_containers++}");
            _actions.Add(new JsonObject { ["type"] = "dm_crypt", ["id"] = name, ["dm_name"] = name, ["volume"] = volume, ["key"] = _passphrase });
            return name;
        }

        private void Format(string volume, LinuxVolume item)
        {
            if (item.FileSystem == "zfs")
            {
                Pool(volume, item);
                return;
            }

            var format = new JsonObject { ["type"] = "format", ["id"] = "format-" + volume, ["volume"] = volume, ["fstype"] = item.Kind == LinuxVolumeKind.Efi ? "fat32" : item.FileSystem };
            if (item.Label is { } label)
            {
                format["label"] = label;
            }

            if (item.Partition is { Keep: true })
            {
                format["preserve"] = true;
            }

            _actions.Add(format);
            if (item.Mount.Length > 0 || item.Kind == LinuxVolumeKind.Swap)
            {
                var mount = new JsonObject { ["type"] = "mount", ["id"] = "mount-" + volume, ["device"] = "format-" + volume, ["path"] = item.Mount };
                if (_storage.MountOptions(item) is { Length: > 0 } options)
                {
                    mount["options"] = options;
                }
                else if (item.Kind == LinuxVolumeKind.Efi && _storage.IsRedundant)
                {
                    // Le système démarre aussi quand le disque de cette partition manque.
                    mount["options"] = "defaults,nofail";
                }

                _mounts.Add(mount);
            }
        }

        /// <summary>
        /// Volume ZFS sur une partition. Pour la racine et <c>/boot</c>, ceux de l'installeur d'Ubuntu : son GRUB ne trouve le noyau qu'à ces noms.
        /// </summary>
        private void Pool(string partition, LinuxVolume item, List<string>? copies = null)
        {
            const string system = "ubuntu_ntlike";
            var isRoot = item.Mount == "/";
            var isBoot = item.Kind == LinuxVolumeKind.Boot && _storage.Volumes.Any(v => v is { Mount: "/", FileSystem: "zfs" });
            var name = isRoot ? "rpool" : isBoot ? "bpool" : "data-" + PoolLetters().Replace(item.Name, "-");
            var pool = new JsonObject { ["ashift"] = 12, ["autotrim"] = "on", ["version"] = null };
            var files = new JsonObject
            {
                ["atime"] = null, ["acltype"] = "posixacl", ["canmount"] = isRoot || isBoot ? "off" : "on", ["compression"] = "lz4", ["devices"] = "off", ["normalization"] = "formD",
                ["relatime"] = "on", ["sync"] = "standard", ["xattr"] = "sa",
            };
            if (isBoot)
            {
                foreach (var feature in BootFeatures)
                {
                    pool["feature@" + feature] = "enabled";
                }
            }
            else
            {
                files["dnodesize"] = "auto";
            }

            var action = new JsonObject
            {
                ["type"] = "zpool", ["id"] = name, ["vdevs"] = new JsonArray(partition), ["pool"] = name, ["mountpoint"] = item.Mount, ["pool_properties"] = pool, ["fs_properties"] = files,
                ["default_features"] = !isBoot,
            };
            if (copies is not null)
            {
                action[HelperKey] = new JsonObject { ["mirror"] = new JsonArray([.. copies.Select(c => JsonValue.Create(c))]) };
            }

            _pools.Add(action);
            if (isBoot)
            {
                Set("BOOT", "none", isMounted: false);
                Set("BOOT/" + system, "/boot");
            }
            else if (isRoot)
            {
                Set("ROOT", "none", isMounted: false);
                Set("ROOT/" + system, "/");
                foreach (var path in SystemSets.Where(IsFree))
                {
                    Set($"ROOT/{system}{path}", null, path is not ("/var" or "/usr"));
                }

                Set("USERDATA", "none", isMounted: false);
                foreach (var path in new[] { "/root", "/home" }.Where(IsFree))
                {
                    Set($"USERDATA{path}_ntlike", path);
                }
            }

            // Une autre partition du preset y sera montée.
            bool IsFree(string path) => !_storage.Volumes.Any(v => v.Mount.Length > 1 && (path == v.Mount || path.StartsWith(v.Mount + "/", StringComparison.Ordinal)));

            void Set(string volume, string? mount, bool isMounted = true)
            {
                var properties = new JsonObject { ["canmount"] = isMounted ? "on" : "off" };
                if (mount is not null)
                {
                    properties["mountpoint"] = mount;
                }

                _pools.Add(new JsonObject { ["type"] = "zfs", ["id"] = $"{name}-{volume}", ["pool"] = name, ["volume"] = volume, ["properties"] = properties });
            }
        }

        private static string Disk(int number) => string.Create(CultureInfo.InvariantCulture, $"disk{number}");

        private static int Level(LinuxRaid raid) => raid switch
        {
            LinuxRaid.Raid0 => 0,
            LinuxRaid.Raid5 => 5,
            LinuxRaid.Raid6 => 6,
            LinuxRaid.Raid10 => 10,
            _ => 1,
        };
    }
}
