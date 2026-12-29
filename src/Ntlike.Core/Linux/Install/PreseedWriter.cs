using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Network;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Linux.Install;

/// <summary>Preseed de l'installeur Debian : Debian, et Ubuntu Server « legacy » jusqu'à 20.04.</summary>
/// <remarks>
/// Le fichier voyage dans un petit initrd ajouté à celui de l'installeur (<c>/preseed.cfg</c>) : il est lu avant la première question, sur un
/// support comme par le réseau. <see cref="DebianInstallerMedia"/> en fait l'archive.
/// </remarks>
public sealed class PreseedWriter : LinuxAnswerWriter
{
    public override IReadOnlyList<LinuxInstaller> Installers { get; } = [LinuxInstaller.DebianInstaller];

    public override string Name => "preseed";

    public override string Extension => ".cfg";

    public override string Write(LinuxAnswers answers)
    {
        ArgumentNullException.ThrowIfNull(answers);
        var isUbuntu = answers.Image.Distribution == "ubuntu";
        var version = Major(answers.Image);
        var text = new PreseedText(answers.Questions, answers.Install.Extra);

        // « high » : les questions gardées sont posées ; celles qui ont une réponse ne le sont jamais.
        text.Line("debconf/priority", "select", answers is { Questions.Count: 0, Install.Unattended: true } ? "critical" : "high");
        Region(text, answers, isUbuntu);
        Network(text, answers);
        Mirror(text, answers, isUbuntu, version);
        Accounts(text, answers, isUbuntu);
        Storage(text, answers, isUbuntu, version);
        Packages(text, answers, isUbuntu, version);
        Bootloader(text, answers);
        End(text, answers);
        text.Extra();
        return text.ToString();
    }

    public override void AddTo(LinuxMediaContent content, LinuxAnswers answers, LinuxFile file)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(answers);
        ArgumentNullException.ThrowIfNull(file);
        var path = $"{LinuxMedia.PayloadFolder}/{answers.Id}";
        content.Files.Add(Place(file, path + Extension));
        if (answers.OwnHostName is { } name)
        {
            // Lu par le crochet de fin : les étapes sont communes à toutes les installations.
            content.Files.Add(new LinuxFile { Path = path + ".host", Content = name + "\n" });
        }

        content.Entries.Add(new LinuxBootEntry(answers.Id, answers.Title)
        {
            Initrds = [$"/{path}.gz"],

            // Le preseed de l'image serait lu après celui-ci et rétablirait ses questions.
            Without = ["file=*", "preseed/file=*", "auto=*", "priority=*"],
            IsDefault = answers is { IsMain: true, Install.Unattended: true },
        });
    }

    public override void Check(LinuxCheckContext context, LinuxInstallOptions install)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(install);
        var storage = CheckStorage(context, install);
        if (storage is { IsEncrypted: true } && storage.Raid != LinuxRaid.None)
        {
            context.Error("NTL-LINS-134", "linux.install.raid", "L'installeur Debian ne sait pas chiffrer un RAID.", "Sans RAID, tous les disques sont chiffrés et réunis par LVM.");
        }

        if (install.Oem)
        {
            context.Warn("NTL-LINS-131", "linux.install.oem", "Compte au premier démarrage : images de bureau seulement.", "L'installeur Debian n'a pas d'assistant : créez un compte dans le preset.");
        }
    }

    /// <summary>Contrôles de partman, que l'installeur Debian et ubiquity emploient tous deux.</summary>
    internal static LinuxStorage CheckStorage(LinuxCheckContext context, LinuxInstallOptions install)
    {
        var storage = LinuxStorage.Of(install, context.Image!.Installer);
        if (PreseedStorage.MustAsk(storage))
        {
            context.Warn("NTL-LINS-120", "linux.install.keepExisting", "L'installeur demandera où s'installer.", "Il ne garde des partitions sans question que pour une installation simple : sans LVM, RAID, chiffrement ni partition choisie.");
        }

        if (storage.Raid == LinuxRaid.None && storage.Volumes.Any(v => v is { IsLogical: false, Disk: > 1 }))
        {
            context.Warn("NTL-LINS-121", "linux.install.partitions", "Cet installeur ne partitionne que le premier disque.", "Les partitions des autres disques sont ignorées ; un RAID ou LVM emploie tous les disques.");
        }

        if (FileSystems(install).Contains("zfs"))
        {
            context.Error("NTL-LINS-122", "linux.install.fileSystem", "Cet installeur ne sait pas créer de volume ZFS.");
        }

        if (storage.Volumes.FirstOrDefault(v => v is { Kind: LinuxVolumeKind.Efi, Megabytes: < PreseedStorage.MinimumEfi }) is { } efi)
        {
            context.Warn("NTL-LINS-136", efi.Partition is { } partition ? Place(partition) + ".megabytes" : "linux.install.efiMegabytes", "Partition EFI : 35 Mo au moins avec cet installeur.");
        }

        foreach (var volume in PreseedStorage.RepeatedLabels(storage))
        {
            context.Warn("NTL-LINS-137", Place(volume.Partition!) + ".label", $"Étiquette « {volume.Label} » donnée deux fois : une seule partition la portera.");
        }

        string Place(LinuxPartition partition) => PresetPath.Index("linux.install.partitions", install.Partitions.IndexOf(partition));

        return storage;
    }

    public override bool Recognizes(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Split('\n').Any(l => l.StartsWith("d-i ", StringComparison.Ordinal) || l.StartsWith("d-i\t", StringComparison.Ordinal));
    }

    public override IReadOnlyList<LinuxAnswerProblem> Validate(string text, LinuxImageInfo? image = null) => PreseedValidator.Validate(text);

    /// <summary>L'installeur prend les paquets sur un miroir : support sans dépôt, ou choix du preset.</summary>
    internal static bool UsesMirror(LinuxAnswers answers) => answers.Install.Offline is { } offline
        ? !offline
        : answers.Image.Edition is "netinst" or "netboot" || answers.Mirror is not null;

    internal static int Major(LinuxImageInfo image) => int.TryParse((image.Version ?? string.Empty).Split('.')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 99;

    /// <summary>Langue, clavier et heure, lus de la même façon par ubiquity.</summary>
    internal static void Region(PreseedText text, LinuxAnswers answers, bool isUbuntu)
    {
        var identity = answers.Options.Identity;
        text.Title("Langue, clavier, heure");
        var locale = string.IsNullOrWhiteSpace(identity.Language) ? "en_US.UTF-8" : identity.Language.Trim();
        var parts = locale.Split('.', '@')[0].Split('_');
        text.Line("debian-installer/language", "string", parts[0]);
        text.Line("debian-installer/country", "string", parts.Length > 1 ? parts[1] : "US");
        text.Line("debian-installer/locale", isUbuntu ? "select" : "string", locale);
        if (identity.Locales.Where(l => !string.IsNullOrWhiteSpace(l)).ToList() is { Count: > 0 } locales)
        {
            text.Line("localechooser/supported-locales", "multiselect", string.Join(", ", locales.Select(l => l.Trim())));
        }

        var layout = string.IsNullOrWhiteSpace(identity.KeyboardLayout) ? "us" : identity.KeyboardLayout.Trim();
        var variant = identity.KeyboardVariant?.Trim() ?? string.Empty;
        text.Line("console-setup/ask_detect", false);
        text.Line("keyboard-configuration/xkb-keymap", "select", Keymap(layout, variant));
        foreach (var owner in new[] { "d-i", "keyboard-configuration" })
        {
            text.Line("keyboard-configuration/modelcode", "string", "pc105", owner);
            text.Line("keyboard-configuration/layoutcode", "string", layout, owner);
            text.Line("keyboard-configuration/variantcode", "string", variant, owner);
            if (!string.IsNullOrWhiteSpace(identity.KeyboardOptions))
            {
                text.Line("keyboard-configuration/optionscode", "string", identity.KeyboardOptions.Trim(), owner);
            }

            // Deux claviers, ou une variante absente de sa liste : l'installeur demanderait s'il faut les garder.
            foreach (var kept in new[] { "unsupported_layout", "unsupported_config_layout", "unsupported_options", "unsupported_config_options" })
            {
                text.Line("keyboard-configuration/" + kept, "boolean", "true", owner);
            }
        }

        text.Line("time/zone", isUbuntu ? "select" : "string", string.IsNullOrWhiteSpace(identity.TimeZone) ? "Etc/UTC" : LinuxTimeZoneNames.ForPreseed(identity.TimeZone, answers.Image));
        text.Line("clock-setup/utc", true);

        // Sans réseau, l'installeur attendrait des minutes un serveur de temps.
        text.Line("clock-setup/ntp", answers.Install.Offline != true);
        if (identity.TimeServers.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) is { } server)
        {
            text.Line("clock-setup/ntp-server", "string", server.Trim());
        }
    }

    /// <summary>Clavier de l'installeur, qui n'a qu'une partie des variantes : la même, sinon la disposition, sinon sa première variante.</summary>
    internal static string Keymap(string layout, string variant)
    {
        var full = variant.Length > 0 ? $"{layout}({variant})" : layout;
        return Keymaps.Contains(full) ? full
            : Keymaps.Contains(layout) ? layout
            : Keymaps.FirstOrDefault(k => k.StartsWith(layout + "(", StringComparison.Ordinal)) ?? full;
    }

    /// <summary>Choix de <c>keyboard-configuration/xkb-keymap</c> (console-setup 1.194).</summary>
    private static readonly string[] Keymaps = ("us al ara es(ast) bd by in(ben) be ba br gb bg bg(phonetic) mm ca ca(multi) es(cat) cn hr cz dk nl us(dvorak) bt epo ee et fi fr(latin9) ge de gr in(guj) in(jhelum) il in hu is ie it jp "
        + "in(kan) kz kh kg kr(kr104) tr(ku_f) tr(ku) la latam lv lt mk in(mal) np no(smi) no ir ph pl pt in(guru) ro ru rs pk(snd) lk sk si es se ch(fr) ch tj in(tam) in(tel) th cn(tib) tr(f) tr ua cn(ug) vn").Split(' ');

    private static void Network(PreseedText text, LinuxAnswers answers)
    {
        var options = answers.Options.Network;
        text.Title("Réseau et nom de l'ordinateur");
        var link = options.Interfaces.FirstOrDefault(i => i.Match.Trim().Length > 0);
        var name = link?.Match.Trim() ?? string.Empty;
        text.Line("netcfg/choose_interface", "select", name.Length > 0 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-') ? name : "auto");
        if (link?.Vlan is { } vlan)
        {
            text.Line("netcfg/use_vlan", true);
            text.Line("netcfg/vlan_id", vlan);
        }

        if (link is { Dhcp: false } && link.Addresses.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a))?.Trim() is { } address)
        {
            text.Line("netcfg/disable_autoconfig", true);
            text.Line("netcfg/get_ipaddress", "string", address.Split('/')[0]);
            text.Line("netcfg/get_netmask", "string", Mask(address));
            text.Line("netcfg/get_gateway", "string", link.Gateways.FirstOrDefault(g => !string.IsNullOrWhiteSpace(g))?.Trim() ?? "none");
            text.Line("netcfg/confirm_static", true);
        }
        else if (options.Wifi.FirstOrDefault(w => !string.IsNullOrWhiteSpace(w.Ssid)) is { } wifi && options.Interfaces.Count == 0)
        {
            var key = wifi.Security is LinuxWifiSecurity.Open or LinuxWifiSecurity.Enterprise ? null
                : answers.Secret(wifi.Key, $"Clé du Wi-Fi « {wifi.Ssid} »", string.Create(CultureInfo.InvariantCulture, $"linux.network.wifi[{options.Wifi.IndexOf(wifi)}].key"));
            text.Line("netcfg/wireless_show_essids", "select", "manual");
            text.Line("netcfg/wireless_essid", "string", wifi.Ssid);
            text.Line("netcfg/wireless_essid_again", "string", wifi.Ssid);
            text.Line("netcfg/wireless_security_type", "select", key is null ? "wep/open" : "wpa");
            text.Line(key is null ? "netcfg/wireless_wep" : "netcfg/wireless_wpa", "string", key);
        }

        if (options.Interfaces.Count > 0 || options.Wifi.Count > 0)
        {
            // Sinon l'installeur recopie son propre réseau par-dessus celui du preset, après les étapes de fin d'installation.
            text.Line("netcfg/target_network_config", "select", "ifupdown");
        }

        // Demandés aussi quand le serveur DHCP n'en donne pas : même vides, la question n'est plus posée.
        var dns = link is { DnsServers.Count: > 0 } ? link.DnsServers : options.DnsServers;
        text.Line("netcfg/get_nameservers", "string", string.Join(' ', dns.Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => d.Trim())));

        // Réseau absent, sans serveur DHCP ou sans routeur : l'installation continue avec ce que porte le support.
        text.Line("netcfg/no_default_route", true);
        text.Line("netcfg/no_interfaces", "error", null);
        text.Line("netcfg/dhcp_failed", "note", null);
        text.Line("netcfg/dhcp_options", "select", "Do not configure the network at this time");

        // get_hostname : si le réseau ne donne pas de nom ; hostname : imposé.
        text.Line("netcfg/get_hostname", "string", answers.HostName ?? answers.Image.Distribution ?? "debian");
        text.Line("netcfg/get_domain", "string", options.SearchDomains.FirstOrDefault(d => !string.IsNullOrWhiteSpace(d))?.Trim());
        if (answers.HostName is { } host)
        {
            text.Line("netcfg/hostname", "string", host);
        }
    }

    internal static string Mask(string address)
    {
        var parts = address.Split('/');
        if (parts.Length < 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var length))
        {
            return "255.255.255.0";
        }

        var bits = LinuxNetworkAddress.IsIpv6(address) ? 128 : 32;
        var bytes = new byte[bits / 8];
        for (var i = 0; i < Math.Min(length, bits); i++)
        {
            bytes[i / 8] |= (byte)(0x80 >> (i % 8));
        }

        return new IPAddress(bytes).ToString();
    }

    private static void Mirror(PreseedText text, LinuxAnswers answers, bool isUbuntu, int version)
    {
        text.Title("Paquets : support et miroir");
        var (usesMirror, options) = (UsesMirror(answers), answers.Options.Repositories);
        text.Line("apt-setup/use_mirror", usesMirror);
        List<string> services = [];
        if (usesMirror)
        {
            var scheme = MirrorAddress(text, LinuxInstallSources.Mirror(answers.Image, answers.Mirror), isUbuntu);
            text.Line($"mirror/{scheme}/proxy", "string", answers.Proxy);
            var hasBackports = options.Suites.Any(s => s.Trim().EndsWith("backports", StringComparison.Ordinal));
            var components = options.Components.Select(c => c.Trim()).ToList();
            foreach (var component in isUbuntu ? new[] { "universe", "restricted", "multiverse" } : ["contrib", "non-free"])
            {
                // Sections habituelles d'Ubuntu ; chez Debian, le libre seulement. Le preset en ajoute.
                text.Line("apt-setup/" + component, isUbuntu || answers.Install.ThirdParty || components.Contains(component));
            }

            if (!isUbuntu && version >= 12)
            {
                text.Line("apt-setup/non-free-firmware", true);
            }

            if (isUbuntu)
            {
                text.Line("apt-setup/backports", hasBackports);
            }

            // Un miroir d'Ubuntu porte aussi la suite de sécurité ; celle de Debian est une autre archive.
            var own = LinuxAnswers.MachineMirrors(answers.Options).Security ?? (isUbuntu ? answers.Mirror : null);
            if (Uri.TryCreate(own, UriKind.Absolute, out var security))
            {
                text.Line("apt-setup/security_host", "string", security.Authority);
                text.Line("apt-setup/security_path", "string", security.AbsolutePath.TrimEnd('/'));
            }

            services = ["security", "updates", .. hasBackports ? ["backports"] : Array.Empty<string>()];
            text.Line("apt-setup/disable-cdrom-entries", true);
        }
        else
        {
            text.Line("apt-setup/no_mirror", true);
            if (answers.Proxy is { } proxy)
            {
                // Démarré par le réseau, l'installeur prend quand même un miroir (LinuxNetworkBoot).
                text.Line($"mirror/{LinuxInstallSources.Mirror(answers.Image, answers.Mirror).Scheme}/proxy", "string", proxy);
            }
        }

        // Vide sans miroir : l'installeur chercherait le serveur de sécurité et s'arrêterait sur son absence.
        text.Line(isUbuntu ? "apt-setup/services-select-ubuntu" : "apt-setup/services-select", "multiselect", string.Join(", ", isUbuntu ? services.Where(s => s == "security") : services));
        text.Line("apt-setup/enable-source-repositories", false);
        text.Line("apt-setup/cdrom/set-first", false);
    }

    /// <summary>Adresse d'un miroir ; ubiquity la lit aussi. Rend le protocole.</summary>
    internal static string MirrorAddress(PreseedText text, Uri url, bool isUbuntu)
    {
        text.Line("mirror/country", "string", "manual");
        text.Line("mirror/protocol", isUbuntu ? "select" : "string", url.Scheme);
        text.Line($"mirror/{url.Scheme}/hostname", "string", url.Authority);
        text.Line($"mirror/{url.Scheme}/directory", "string", url.AbsolutePath);
        return url.Scheme;
    }

    private static void Accounts(PreseedText text, LinuxAnswers answers, bool isUbuntu)
    {
        text.Title("Comptes");
        var root = answers.RootHash();
        var isRootOpen = root is not null && answers.Options.Identity.LockRoot != true;
        if (answers.Account is not { } account)
        {
            NoAccount(text, answers, isRootOpen ? root : null);
            return;
        }

        text.Line("passwd/root-login", isRootOpen);
        if (isRootOpen)
        {
            text.Line("passwd/root-password-crypted", "password", root);
        }

        text.Line("passwd/make-user", true);
        text.Line("passwd/user-fullname", "string", string.IsNullOrWhiteSpace(account.FullName) ? account.Name : account.FullName);
        text.Line("passwd/username", "string", account.Name);
        text.Line("passwd/user-password-crypted", "password", answers.AccountHash() ?? "!");
        if (account.Uid is { } uid)
        {
            text.Line("passwd/user-uid", uid);
        }

        text.Line("user-setup/allow-password-weak", true);
        if (isUbuntu)
        {
            text.Line("user-setup/encrypt-home", false);
        }
    }

    /// <summary>
    /// Aucun compte à créer : sans mot de passe de root, l'installeur en exigerait un et poserait la question. « * » n'ouvre aucune session, et les étapes
    /// verrouillent ensuite root si le preset le demande. ubiquity lit les mêmes questions.
    /// </summary>
    /// <param name="text">Réponses.</param>
    /// <param name="answers">Installation.</param>
    /// <param name="root">Empreinte du mot de passe de root, ou null.</param>
    internal static void NoAccount(PreseedText text, LinuxAnswers answers, string? root)
    {
        var isAsked = answers.AsksAccount;
        text.Line("passwd/root-login", root is not null || !isAsked);
        if (root is not null || !isAsked)
        {
            text.Line("passwd/root-password-crypted", "password", root ?? "*");
        }

        text.Line("passwd/make-user", isAsked);
    }

    /// <summary>Disques ; ubiquity lit les mêmes questions.</summary>
    internal static void Storage(PreseedText text, LinuxAnswers answers, bool isUbuntu, int version)
    {
        var (storage, install) = (answers.Storage, answers.Install);
        text.Title("Disques");
        var asks = storage.IsAsked || PreseedStorage.MustAsk(storage);
        var raid = !asks && storage.Raid != LinuxRaid.None ? PreseedStorage.Raid(storage) : default;
        List<string> before = [.. install.CommandsBefore.Where(c => !string.IsNullOrWhiteSpace(c)).Select(PreseedText.Command)];
        if (!asks && PreseedStorage.Command(storage, string.IsNullOrWhiteSpace(install.Bootloader), raid.Arrays) is { Length: > 0 } choose)
        {
            before.Add(choose);
        }

        if (!asks && storage is { IsEncrypted: true, Raid: LinuxRaid.None, Disks.Count: > 1 })
        {
            before.Add(PreseedStorage.EncryptEveryDisk);
        }

        text.Commands("partman/early_command", before);
        if (asks)
        {
            return;
        }

        if (storage.Disks.Where(d => d.Choice == LinuxDiskChoice.Path && !d.Value.Contains('*', StringComparison.Ordinal)).ToList() is { } named && named.Count == storage.Disks.Count)
        {
            text.Line("partman-auto/disk", "string", string.Join(' ', named.Select(d => d.Value)));
        }

        if (storage.KeepsExisting)
        {
            text.Line("partman-auto/init_automatically_partition", "select", "biggest_free");
        }
        else
        {
            text.Line("partman-auto/method", "string", storage.Raid != LinuxRaid.None ? "raid" : storage.IsEncrypted ? "crypto" : storage.HasGroup ? "lvm" : "regular");
        }

        if (install.Firmware != LinuxFirmware.Automatic || !storage.IsPlain || isUbuntu || version >= 11)
        {
            text.Line("partman-partitioning/choose_label", "select", "gpt");
            text.Line("partman-partitioning/default_label", "string", "gpt");
        }

        if (!string.IsNullOrWhiteSpace(install.FileSystem))
        {
            text.Line("partman/default_filesystem", "string", install.FileSystem.Trim());
        }

        text.Line("partman/mount_style", "select", "uuid");
        var recipe = raid.Disks ?? PreseedStorage.Recipe(storage, install.SwapMegabytes, isUbuntu && version >= 18);
        if (recipe is not null)
        {
            text.Line("partman-auto/expert_recipe", "string", recipe);
        }

        text.Line("partman-auto/choose_recipe", "select", recipe is null ? "atomic" : "ntlike");
        if (storage.HasGroup)
        {
            text.Line("partman-auto-lvm/guided_size", "string", "max");
            text.Line("partman-auto-lvm/no_boot", true);
            if (storage.Group is { } group)
            {
                text.Line("partman-auto-lvm/new_vg_name", "string", group);
            }
        }

        if (answers.Passphrase() is { } passphrase)
        {
            text.Line("partman-crypto/passphrase", "password", passphrase);
            text.Line("partman-crypto/passphrase-again", "password", passphrase);
            text.Line("partman-crypto/weak_passphrase", true);
            text.Line("partman-crypto/confirm", true);
            text.Line("partman-crypto/confirm_nooverwrite", true);
            text.Line("partman-auto-crypto/erase_disks", install.EraseDisk);
        }

        if (install.Unattended)
        {
            // Ce qui se trouve déjà sur le disque est effacé sans question.
            foreach (var question in new[]
            {
                "partman-lvm/device_remove_lvm", "partman-lvm/confirm", "partman-lvm/confirm_nooverwrite", "partman-md/device_remove_md", "partman-md/confirm",
                "partman-md/confirm_nooverwrite", "partman-partitioning/confirm_write_new_label", "partman/unmount_active", "partman/confirm", "partman/confirm_nooverwrite",
            })
            {
                text.Line(question, true);
            }

            text.Line("partman/choose_partition", "select", "finish");
        }

        text.Line("partman-basicfilesystems/no_swap", false);
        if (isUbuntu && version >= 18 && (install.SwapMegabytes == 0 || Root() is "btrfs" or "zfs"))
        {
            // Sinon l'installeur d'Ubuntu crée un fichier d'échange, même sur Btrfs où il ne peut pas servir.
            text.Line("partman-swapfile/percentage", "string", "0");
            text.Line("partman-swapfile/size", "string", "0");
        }

        if (!isUbuntu || version >= 18)
        {
            text.Line("partman-efi/non_efi_system", true);
        }

        string? Root() => storage.Volumes.FirstOrDefault(v => v.Mount == "/")?.FileSystem ?? install.FileSystem?.Trim();
    }

    private static void Packages(PreseedText text, LinuxAnswers answers, bool isUbuntu, int version)
    {
        text.Title("Paquets");
        if (answers.Content.InstalledKernel is { Length: > 0 } kernel)
        {
            text.Line(isUbuntu ? "base-installer/kernel/override-image" : "base-installer/kernel/image", "string", kernel);
        }

        if (answers.Options.Packages.Recommended is { } recommended)
        {
            text.Line("base-installer/install-recommends", recommended);
        }

        var variant = answers.Install.Variant?.Trim();
        var tasks = variant == "minimal" ? string.Empty : string.IsNullOrEmpty(variant) ? (isUbuntu ? "server" : "standard") : string.Join(", ", variant.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        if (isUbuntu)
        {
            // Ubuntu ajoute cette tâche sans la montrer.
            text.Line("tasksel/force-tasks", "string", tasks.Contains("server", StringComparison.Ordinal) && !tasks.Contains(',', StringComparison.Ordinal) ? tasks : null, "tasksel");
            text.Line("pkgsel/language-pack-patterns", "string", null);
            text.Line("pkgsel/install-language-support", false);
            text.Line("pkgsel/update-policy", "select", "none");
        }

        text.Line("tasksel/first", "multiselect", tasks, "tasksel");

        // Quand root a un mot de passe, l'installeur de Debian n'installe pas sudo.
        var identity = answers.Options.Identity;
        text.Line("pkgsel/include", "string", !isUbuntu && (identity.SudoRules.Count > 0 || identity.Accounts.Any(LinuxAccounts.IsAdministrator)) ? "sudo" : null);
        if (answers.Install.Updates is { } updates)
        {
            text.Line("pkgsel/upgrade", "select", updates ? "full-upgrade" : "none");
        }

        text.Line("popularity-contest/participate", "boolean", "false", "popularity-contest");
        if (isUbuntu || version < 12)
        {
            text.Line("hw-detect/load_firmware", answers.Install.ThirdParty);
        }
        else if (answers.Install.ThirdParty)
        {
            text.Line("hw-detect/firmware-lookup", "string", "always");
        }
    }

    private static void Bootloader(PreseedText text, LinuxAnswers answers)
    {
        text.Title("Chargeur de démarrage");
        var place = answers.Install.Bootloader?.Trim();
        if (place == "none")
        {
            text.Line("grub-installer/skip", true);
            text.Line("nobootloader/confirmation_common", "note", null);
            return;
        }

        text.Line("grub-installer/only_debian", true);
        text.Line("grub-installer/with_other_os", true);

        // Toujours présente : sans elle, le disque choisi au dernier moment ne serait pas suivi.
        text.Line("grub-installer/bootdev", "string", string.IsNullOrEmpty(place) ? "default" : place);

        // Le grub-install d'Ubuntu refuse l'option que cette réponse lui ajoute : l'étape « boot-removable » s'en charge partout.
        text.Line("grub-installer/force-efi-extra-removable", false);
    }

    /// <summary>Fin de l'installation : compte que l'installeur refuse, options de montage, puis commandes de l'utilisateur.</summary>
    internal static List<string> After(LinuxAnswers answers) =>
    [
        .. answers is { IsAlone: true, Refused: { } refused } ? [Create(answers, refused)] : Array.Empty<string>(),
        .. PreseedStorage.MountOptions(answers.Storage),
        .. LinuxBootScripts.For(answers) is { } boot ? [$"in-target bash -c 'eval \"$(printf %s {Packed(boot)} | base64 -d | gzip -d)\"'"] : Array.Empty<string>(),
        .. answers.Install.CommandsAfter.Where(c => !string.IsNullOrWhiteSpace(c)).Select(PreseedText.Command),
    ];

    /// <summary>Script réduit à un mot, que la ligne unique d'une commande peut porter.</summary>
    private static string Packed(string script)
    {
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(script));
        }

        return Convert.ToBase64String(packed.ToArray());
    }

    /// <summary>Crée un compte dans le système installé, s'il n'y est pas.</summary>
    private static string Create(LinuxAnswers answers, LinuxAccount account)
    {
        var name = LinuxShell.Quote(account.Name);
        List<string> options =
        [
            "-m", "-s", LinuxShell.Quote(string.IsNullOrEmpty(account.Shell) ? "/bin/bash" : account.Shell),
            "-c", LinuxShell.Quote(string.IsNullOrWhiteSpace(account.FullName) ? account.Name : account.FullName),
            .. account.Uid is { } uid ? ["-u", uid.ToString(CultureInfo.InvariantCulture)] : Array.Empty<string>(),
            .. account.Home is { Length: > 0 } home ? ["-d", LinuxShell.Quote(home)] : Array.Empty<string>(),
        ];
        List<string> groups = [.. account.Administrator || account.PasswordlessSudo ? ["adm", "cdrom", "dip", "plugdev", "sudo"] : Array.Empty<string>(), .. account.Groups];
        var script = $"id -u {name} >/dev/null 2>&1 && exit; if grep -q {LinuxShell.Quote("^" + account.Name.Replace(".", "[.]", StringComparison.Ordinal) + ":")} /etc/group; then set -- -g {name}; fi; "
            + $"set -- {string.Join(' ', options)} \"$@\" {name}; useradd \"$@\" || useradd --badname \"$@\"; usermod -p {LinuxShell.Quote(answers.HashOf(account) ?? "*")} {name}"
            + (groups.Count > 0 ? $"; for group in {string.Join(' ', groups.Distinct(StringComparer.Ordinal).Select(LinuxShell.Quote))}; do groupadd -rf \"$group\"; usermod -aG \"$group\" {name}; done" : string.Empty);
        return $"chroot /target /bin/sh -c {LinuxShell.Quote(script)}";
    }

    private static void End(PreseedText text, LinuxAnswers answers)
    {
        text.Title("Fin");
        text.Commands("preseed/late_command", After(answers));
        if (answers.Install.End != LinuxInstallEnd.Wait)
        {
            text.Line("finish-install/reboot_in_progress", "note", null);
        }

        text.Line("cdrom-detect/eject", true);
        if (answers.Install.End == LinuxInstallEnd.ShutDown)
        {
            text.Line("debian-installer/exit/poweroff", true);
        }
    }
}
