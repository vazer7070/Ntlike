using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Network;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Registration;

namespace Ntlike.Core.Linux.Install;

/// <summary>AutoYaST : openSUSE Leap 15 et SLES 15.</summary>
/// <remarks>Les disques sont choisis sur le poste par un script <c>pre-scripts</c>, qui écrit le profil modifié là où AutoYaST le cherche.</remarks>
public sealed class AutoYastWriter : LinuxAnswerWriter
{
    private static readonly XNamespace Y = "http://www.suse.com/1.0/yast2ns";

    private static readonly XNamespace C = "http://www.suse.com/1.0/configns";

    /// <summary>Sections qu'AutoYaST lit dans SLE 15 et Leap 15.</summary>
    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        "add-on", "audit-laf", "auth-client", "auth-server", "bootloader", "configuration_management", "deploy_image", "dhcp-server", "dns-server", "fcoe-client", "files", "firewall", "firstboot",
        "fs", "ftp-server", "general", "groups", "host", "http-server", "init", "iscsi-client", "kdump", "keyboard", "language", "login_settings", "mail", "networking", "nfs", "nfs_server", "nis", "nis_server",
        "ntp-client", "partitioning", "partitioning_advanced", "printer", "proxy", "report", "rmt", "samba-client", "samba-server", "scripts", "security", "services-manager", "software", "sound", "squid", "ssh_import",
        "sysconfig", "tftp-server", "timezone", "upgrade", "user_defaults", "users", "zfcp", "dasd", "cio_ignore", "storage", "suse_register", "ca_mgm", "ldap", "kerberos", "cluster", "drbd",
    };

    public override IReadOnlyList<LinuxInstaller> Installers { get; } = [LinuxInstaller.Yast];

    public override string Name => "AutoYaST";

    public override string Extension => ".xml";

    public override string Write(LinuxAnswers answers)
    {
        ArgumentNullException.ThrowIfNull(answers);
        var root = new XElement(Y + "profile", new XAttribute(XNamespace.Xmlns + "config", C.NamespaceName));
        root.Add(General(answers), Report(answers));
        root.Add(Region(answers));
        root.Add(LinuxRegistrationAnswers.Section(answers, Y, C, WantedModules(answers)), Software(answers), AddOns(answers), Networking(answers), Users(answers));
        if (answers.Install.Bootloader?.Trim() == "none")
        {
            root.Add(E("bootloader", E("loader_type", "none")));
        }
        else if (KickstartStorage.Place(answers.Install) is { } place)
        {
            root.Add(Map("bootloader", Map("global", E("boot_custom", place.StartsWith('/') ? place : "/dev/" + place))));
        }

        if (!answers.Storage.IsAsked)
        {
            root.Add(Partitioning(answers, answers.Passphrase()));
        }

        root.Add(Scripts(answers));
        foreach (var element in Extra(answers.Install.Extra) ?? [])
        {
            if (element.Name == Y + "scripts" && root.Element(element.Name) is { } scripts)
            {
                // Remplacée, cette section emporterait les étapes de NTLike.
                AddScripts(scripts, element);
                continue;
            }

            // Une section donnée à la main remplace celle de NTLike.
            root.Elements(element.Name).Remove();
            root.Add(element);
        }

        var text = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE profile>\n");
        using (var writer = XmlWriter.Create(text, new XmlWriterSettings { Indent = true, NewLineChars = "\n", OmitXmlDeclaration = true, NewLineHandling = NewLineHandling.None }))
        {
            root.WriteTo(writer);
        }

        return text.Append('\n').ToString();
    }

    public override void AddTo(LinuxMediaContent content, LinuxAnswers answers, LinuxFile file)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(answers);
        ArgumentNullException.ThrowIfNull(file);
        var path = $"{LinuxMedia.PayloadFolder}/{answers.Id}{Extension}";
        content.Files.Add(Place(file, path));
        // Adresse relative à la source d'installation : la même sur le support et par le réseau.
        List<string> parameters = ["autoyast=relurl://" + path];
        if (answers.Proxy is { } proxy)
        {
            parameters.Add("proxy=" + proxy);
        }

        if (answers.Install.Offline != true && !string.IsNullOrWhiteSpace(answers.Install.Mirror))
        {
            parameters.Add("install=" + answers.Install.Mirror.Trim());
            // La source n'est plus le support : le profil y reste.
            parameters[0] = $"autoyast=label://{MediaLabel.Escape(MediaLabel.Of(answers.Image, answers.Options))}/{path}";
        }

        content.Entries.Add(new LinuxBootEntry(answers.Id, answers.Title)
        {
            Parameters = parameters,
            Without = ["autoyast=*", "autoyast2=*", "mediacheck=*"],
            IsDefault = answers is { IsMain: true, Install.Unattended: true },
        });
    }

    public override void Check(LinuxCheckContext context, LinuxInstallOptions install)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(install);
        AgamaWriter.CheckCommon(context, install, ["zfs", "f2fs", "jfs"]);
        if (install.Firmware != LinuxFirmware.Bios && KickstartStorage.Place(install) is not null)
        {
            context.Warn("NTL-LINS-124", "linux.install.bootloader", "En UEFI, le chargeur de démarrage reste sur le disque du système.", "En BIOS, un disque GPT doit avoir une partition de démarrage pour GRUB.");
        }

        if (!string.IsNullOrWhiteSpace(install.Extra) && Extra(install.Extra) is null)
        {
            context.Error("NTL-LINS-152", "linux.install.extra", "Ajout illisible : AutoYaST attend des sections XML.");
        }
    }

    public override bool Recognizes(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Contains("<profile", StringComparison.Ordinal) && text.Contains("yast2ns", StringComparison.Ordinal);
    }

    public override IReadOnlyList<LinuxAnswerProblem> Validate(string text, LinuxImageInfo? image = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        XDocument document;
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            document = XDocument.Load(reader, LoadOptions.SetLineInfo);
        }
        catch (XmlException error)
        {
            return [new(error.LineNumber, "XML illisible.")];
        }

        var root = document.Root!;
        if (root.Name != Y + "profile")
        {
            return [new(1, "Profil AutoYaST attendu : <profile xmlns=\"http://www.suse.com/1.0/yast2ns\">.")];
        }

        var problems = new List<LinuxAnswerProblem>();
        foreach (var section in root.Elements().Where(e => !Known.Contains(e.Name.LocalName)))
        {
            problems.Add(new(Line(section), $"Section « {section.Name.LocalName} » inconnue d'AutoYaST : ignorée.") { IsError = false });
        }

        foreach (var section in root.Elements().GroupBy(e => e.Name).Where(g => g.Count() > 1))
        {
            problems.Add(new(Line(section.Last()), $"Section « {section.Key.LocalName} » donnée deux fois."));
        }

        foreach (var element in root.Descendants())
        {
            var type = ((string?)element.Attribute(C + "type") ?? (string?)element.Attribute("t") ?? (string?)element.Attribute("type"))?.Trim();
            if (type == "list" && element.Elements().Select(e => e.Name).Distinct().Count() > 1)
            {
                problems.Add(new(Line(element), $"Liste « {element.Name.LocalName} » : tous ses éléments portent le même nom."));
            }
            else if (type is null && element.Elements().GroupBy(e => e.Name).Any(g => g.Count() > 1) && element != root)
            {
                problems.Add(new(Line(element), $"« {element.Name.LocalName} » : type « list » manquant."));
            }
            else if (type == "boolean" && element.Value.Trim() is not ("true" or "false") || (type == "integer" && !long.TryParse(element.Value.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)
                && !(element.Value.StartsWith("@PART", StringComparison.Ordinal) && element.Value.EndsWith("#@", StringComparison.Ordinal))))
            {
                problems.Add(new(Line(element), $"« {element.Name.LocalName} » : valeur « {element.Value.Trim()} » impossible."));
            }
        }

        if (root.Element(Y + "users") is null)
        {
            problems.Add(new(0, "Aucun compte : personne ne pourra ouvrir de session.") { IsError = false });
        }

        return problems;

        static int Line(XElement element) => ((IXmlLineInfo)element).LineNumber;
    }

    private static bool Waits(LinuxAnswers answers) => !answers.Install.Unattended || answers.Questions.Count > 0 || answers.Storage.IsAsked;

    private static XElement General(LinuxAnswers answers)
    {
        var mode = Map(
            "mode",
            Flag("confirm", Waits(answers)),

            // Tout est fait avant le redémarrage : les étapes de NTLike règlent le reste.
            Flag("second_stage", false),
            Flag("final_reboot", false),
            answers.Install.End == LinuxInstallEnd.ShutDown ? Flag("halt", true) : null);
        var asksDisks = answers.Storage.IsAsked || answers.Questions.Any(q => q is "storage" or "partitioning");
        return Map(
            "general", mode, Map("signature-handling", Flag("accept_unsigned_file", true), Flag("accept_file_without_checksum", true), Flag("accept_unknown_gpg_key", true)),
            asksDisks ? List("semi-automatic", [E("semi-automatic_entry", "partitioning")]) : null);
    }

    private static XElement Report(LinuxAnswers answers)
    {
        var isAlone = !Waits(answers);
        return Map("report", [.. new[] { ("errors", false), ("warnings", isAlone), ("messages", isAlone), ("yesno_messages", isAlone) }.Select(p => Map(
            p.Item1, Flag("log", true), Flag("show", true), Number("timeout", p.Item2 ? 10 : 0)))]);
    }

    private static IEnumerable<XElement> Region(LinuxAnswers answers)
    {
        var identity = answers.Options.Identity;
        // AutoYaST attend « fr_FR », sans le codage.
        yield return Map("language", E("language", Or(identity.Language, "en_US.UTF-8").Split('.')[0]), E("languages", string.Join(',', identity.Locales.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim().Split('.')[0]).Distinct(StringComparer.Ordinal))));
        yield return Map("keyboard", E("keymap", Keymap(identity.KeyboardLayout, identity.KeyboardVariant)));
        yield return Map("timezone", E("hwclock", "UTC"), E("timezone", Or(identity.TimeZone, "Etc/UTC")));
        var servers = Values(identity.TimeServers);
        if (servers.Count > 0)
        {
            yield return Map(
                "ntp-client", E("ntp_policy", "auto"), E("ntp_sync", "systemd"),
                List("ntp_servers", servers.Select(s => Map("ntp_server", E("address", s), Flag("iburst", true), Flag("offline", false)))));
        }
    }

    /// <summary>Clavier de YaST pour une disposition de X.</summary>
    internal static string Keymap(string? layout, string? variant) => (Or(layout, "us"), variant?.Trim()) switch
    {
        ("us", null or "") => "english-us",
        ("us", "dvorak") => "dvorak",
        ("us", _) => "us-acentos",
        ("gb" or "uk", _) => "english-uk",
        ("fr", _) => "french",
        ("ca", _) => "canadian",
        ("be", _) => "belgian",
        ("ch", "fr") => "french-ch",
        ("ch", _) => "german-ch",
        ("de", "nodeadkeys") => "german-deadkey",
        ("de" or "at", _) => "german",
        ("es", _) => "spanish",
        ("latam", _) => "spanish-lat",
        ("it", _) => "italian",
        ("pt", _) => "portugese",
        ("br", _) => "portugese-br",
        ("nl", _) => "dutch",
        ("dk", _) => "danish",
        ("no", _) => "norwegian",
        ("se", _) => "swedish",
        ("fi", _) => "finnish",
        ("pl", _) => "polish",
        ("cz", "qwerty") => "czech-qwerty",
        ("cz", _) => "czech",
        ("sk", _) => "slovak",
        ("hu", _) => "hungarian",
        ("ro", _) => "romanian",
        ("si", _) => "slovene",
        ("hr", _) => "croatian",
        ("rs", _) => "serbian",
        ("gr", _) => "greek",
        ("tr", _) => "turkish",
        ("ru", _) => "russian",
        ("ua", _) => "ukrainian",
        ("ara", _) => "arabic",
        ("jp", _) => "japanese",
        ("kr", _) => "korean",
        (var other, _) => other,
    };

    private static XElement Software(LinuxAnswers answers)
    {
        var product = answers.Image.Distribution switch { "sles" => "SLES", "sled" => "SLED", "sles_sap" => "SLES_SAP", "opensuse-leap" => "Leap", _ => null };
        var patterns = AgamaWriter.Patterns(answers.Install.Variant);
        return Map(
            "software",
            product is null ? null : List("products", [E("product", product)]),
            List("patterns", new[] { "base" }.Concat(patterns).Distinct(StringComparer.Ordinal).Select(p => E("pattern", p))),
            AgamaWriter.Packages(answers) is { Count: > 0 } packages ? List("packages", packages.Select(p => E("package", p))) : null,
            answers.Options.Packages.Recommended is { } recommended ? Flag("install_recommended", recommended) : null);
    }

    /// <summary>Modules de SUSE Linux Enterprise 15 pris à la source d'installation, et dépôts d'un miroir ajoutés à ceux du support.</summary>
    private static XElement? AddOns(LinuxAnswers answers)
    {
        var modules = Modules(answers).Select(m => Map("listentry", E("media_url", "relurl://"), E("product_dir", "/Module-" + m), E("product", "sle-module-" + m.ToLowerInvariant()))).ToList();
        var mirrors = answers.Install.Offline == true || !string.IsNullOrWhiteSpace(answers.Install.Mirror) ? [] : AgamaWriter.Mirrors(answers);
        return modules.Count + mirrors.Count == 0
            ? null
            : Map(
                "add-on",
                modules.Count == 0 ? null : List("add_on_products", modules),
                mirrors.Count == 0 ? null : List("add_on_others", mirrors.Select((m, i) => Map("listentry", E("alias", string.Create(CultureInfo.InvariantCulture, $"ntlike-{i + 1}")), E("media_url", m), E("product_dir", "/"), Number("priority", 90)))));
    }

    /// <summary>
    /// Le produit seul n'a ni noyau ni système de base : ils sont dans les modules, chacun dans son dossier du support « Full » ou de sa copie.
    /// Sans eux (support « Online »), l'enregistrement les donne.
    /// </summary>
    private static IEnumerable<string> Modules(LinuxAnswers answers)
    {
        // SLES 12 n'a pas de modules sur son support.
        var isCopy = PreseedWriter.Major(answers.Image) >= 15 && answers.Install.Offline != true && !string.IsNullOrWhiteSpace(answers.Install.Mirror);
        return WantedModules(answers).Where(m => isCopy || answers.Image.Folders.Contains("Module-" + m));
    }

    /// <summary>Modules sans lesquels le produit choisi ne s'installe pas ; aucun hors de SUSE Linux Enterprise.</summary>
    private static List<string> WantedModules(LinuxAnswers answers)
    {
        if (answers.Image.Distribution is not ("sles" or "sled" or "sles_sap"))
        {
            return [];
        }

        List<string> wanted = ["Basesystem"];
        if (answers.Image.Distribution != "sled")
        {
            wanted.Add("Server-Applications");
        }

        if (answers.Image.Distribution == "sled" || AgamaWriter.Patterns(answers.Install.Variant).Count > 0)
        {
            wanted.Add("Desktop-Applications");
        }

        return wanted;
    }

    private static XElement Networking(LinuxAnswers answers)
    {
        var options = answers.Options.Network;
        var interfaces = new List<XElement>();
        var routes = new List<XElement>();
        foreach (var link in options.Interfaces.Where(i => i.Match.Trim() is { Length: > 0 } m && !m.Contains('*', StringComparison.Ordinal)))
        {
            var addresses = Values(link.Addresses);
            var card = LinuxAnswers.CardOf(link.Match);
            var name = link.Vlan is null ? card : string.Create(CultureInfo.InvariantCulture, $"{card}.{link.Vlan}");
            var isStatic = !link.Dhcp && addresses.Count > 0;
            interfaces.Add(Map(
                "interface", E("name", name), E("bootproto", link.Dhcp ? "dhcp" : isStatic ? "static" : "none"), E("startmode", "auto"),
                isStatic ? E("ipaddr", addresses[0].Split('/')[0]) : null,
                isStatic ? E("prefixlen", addresses[0].Split('/') is [_, var prefix] ? prefix : LinuxNetworkAddress.IsIpv6(addresses[0]) ? "64" : "24") : null,
                addresses.Count > 1 ? Map("aliases", [.. addresses.Skip(1).Select((a, i) => Map(string.Create(CultureInfo.InvariantCulture, $"alias{i}"), E("IPADDR", a.Split('/')[0]), E("PREFIXLEN", a.Split('/') is [_, var length] ? length : "24")))]) : null,
                link.Mtu is { } mtu ? E("mtu", mtu.ToString(CultureInfo.InvariantCulture)) : null,
                link.Vlan is { } vlan ? E("etherdevice", card) : null,
                link.Vlan is { } id ? E("vlan_id", id.ToString(CultureInfo.InvariantCulture)) : null));
            routes.AddRange(Values(link.Gateways).Select(g => Map("route", E("destination", "default"), E("gateway", g), E("device", name))));
        }

        var servers = Values(options.DnsServers.Concat(options.Interfaces.SelectMany(i => i.DnsServers))).Distinct(StringComparer.Ordinal).ToList();
        return Map(
            "networking",
            Flag("keep_install_network", true),
            options.DisableIpv6 ? Flag("ipv6", false) : null,
            Map("dns", answers.HostName is { } host ? E("hostname", host.Split('.')[0]) : null, answers.HostName?.Split('.', 2) is [_, var domain] ? E("domain", domain) : null, servers.Count > 0 ? List("nameservers", servers.Select(s => E("nameserver", s))) : null),
            interfaces.Count > 0 ? List("interfaces", interfaces) : null,
            routes.Count > 0 ? Map("routing", List("routes", routes)) : null);
    }

    private static XElement Users(LinuxAnswers answers)
    {
        var users = new List<XElement> { User("root", answers.Options.Identity.LockRoot == true ? null : answers.RootHash()) };
        if (answers.Account is { } account)
        {
            var user = User(account.Name.Trim(), answers.AccountHash());
            Add("fullname", account.FullName);
            Add("uid", account.Uid?.ToString(CultureInfo.InvariantCulture));
            Add("shell", account.Shell);
            Add("home", account.Home);

            // Les groupes, qui peuvent manquer, viennent de l'étape « Compte de l'installation ».
            users.Add(user);

            void Add(string name, string? value)
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    user.Add(E(name, value.Trim()));
                }
            }
        }

        return List("users", users);

        static XElement User(string name, string? hash) => Map("user", E("username", name), Flag("encrypted", true), E("user_password", hash ?? "!"));
    }

    private static XElement Partitioning(LinuxAnswers answers, string? passphrase)
    {
        var (storage, install) = (answers.Storage, answers.Install);
        var disks = Enumerable.Range(1, storage.Disks.Count).ToList();
        var level = storage.Raid switch { LinuxRaid.None => null, LinuxRaid.Raid0 => "raid0", LinuxRaid.Raid5 => "raid5", LinuxRaid.Raid6 => "raid6", LinuxRaid.Raid10 => "raid10", _ => "raid1" };
        var group = storage.Group ?? "system";
        var (lists, array) = (disks.ToDictionary(d => d, _ => new List<XElement>()), new List<XElement>());
        foreach (var (volume, disk) in storage.EachBoot.SelectMany(v => disks.Select(d => (Volume: v, Disk: d))).Where(b => b.Volume.Kind == LinuxVolumeKind.BiosBoot || b.Disk != b.Volume.Disk))
        {
            // La fin de l'installation remplit celles des autres disques.
            var isEfi = volume.Kind == LinuxVolumeKind.Efi;
            lists[disk].Add(Map("partition", Flag("create", true), Flag("format", false), Number("partition_id", isEfi ? 259 : 263), E("size", AgamaWriter.BootSize(volume) + "MiB")));
        }

        // YaST ajoute les partitions de démarrage que le poste exige ; sans RAID, elles ne sont écrites que si le preset en donne la taille.
        foreach (var volume in storage.Volumes.Where(v => !v.IsLogical && v.Kind != LinuxVolumeKind.BiosBoot && (v.Kind != LinuxVolumeKind.Efi || v.Partition is not null || install.EfiMegabytes is not null || storage.IsRedundant)))
        {
            (level is null || volume.Kind == LinuxVolumeKind.Efi ? lists[volume.Disk] : array).Add(Volume(volume, volume.IsEncrypted ? passphrase : null, null));
        }

        if (storage.HasGroup)
        {
            foreach (var list in level is null ? disks.Select(d => lists[d]) : [array])
            {
                list.Add(Lock(Map("partition", Flag("create", true), Number("partition_id", 142), E("size", "max"), E("lvm_group", group)), passphrase));
            }
        }

        var drives = new List<XElement>();
        foreach (var disk in disks)
        {
            if (level is not null)
            {
                lists[disk].Add(Map("partition", Flag("create", true), Number("partition_id", 253), E("size", "max"), E("raid_name", "/dev/md/system")));
            }

            drives.Add(Map(
                "drive", E("device", AgamaWriter.Disk(disk)), Symbol("type", "CT_DISK"), storage.KeepsExisting ? null : E("disklabel", "gpt"),
                Flag("initialize", !storage.KeepsExisting), E("use", storage.KeepsExisting ? "free" : "all"), List("partitions", lists[disk])));
        }

        if (level is not null)
        {
            drives.Add(Map("drive", E("device", "/dev/md/system"), Symbol("type", "CT_MD"), E("disklabel", "gpt"), Map("raid_options", E("raid_type", level)), E("use", "all"), List("partitions", array)));
        }

        if (storage.HasGroup)
        {
            drives.Add(Map(
                "drive", E("device", "/dev/" + group), Symbol("type", "CT_LVM"), E("use", "all"),
                List("partitions", storage.Volumes.Where(v => v.IsLogical).Select(v => Volume(v, null, v.Name)))));
        }

        return List("partitioning", drives);
    }

    private static XElement Volume(LinuxVolume volume, string? passphrase, string? logical)
    {
        var partition = volume.Partition;
        var isExisting = !string.IsNullOrWhiteSpace(partition?.Device);
        var element = Map(
            "partition", Flag("create", !isExisting), isExisting ? Number("partition_nr", $"@{AgamaWriter.Mark(volume)}#@") : null,
            logical is null ? null : E("lv_name", logical),
            Symbol("filesystem", volume.FileSystem), Flag("format", partition?.Keep != true),
            E("mount", volume.Kind == LinuxVolumeKind.Swap ? "swap" : volume.Mount), Symbol("mountby", "uuid"),
            isExisting || logical is not null ? null : Number("partition_id", volume.Kind switch { LinuxVolumeKind.Efi => 259, LinuxVolumeKind.Swap => 130, _ => 131 }),
            isExisting ? null : E("size", volume.Megabytes is { } size ? string.Create(CultureInfo.InvariantCulture, $"{size}MiB") : "max"));
        if (volume.Label is { } label)
        {
            element.Add(E("label", label));
        }

        if (partition?.Options?.Trim() is { Length: > 0 } options)
        {
            element.Add(E("fstopt", options));
        }

        return Lock(element, passphrase);
    }

    private static XElement Lock(XElement element, string? passphrase)
    {
        if (passphrase is not null)
        {
            element.Add(Symbol("crypt_method", "luks1"), E("crypt_key", passphrase));
        }

        return element;
    }

    private static XElement Scripts(LinuxAnswers answers)
    {
        var install = answers.Install;
        var before = new StringBuilder();
        if (answers.OwnHostName is { } name)
        {
            before.Append(CultureInfo.InvariantCulture, $"echo {LinuxShell.Quote(name)} >/tmp/ntlike-host\n");
        }

        before.Append(AgamaWriter.Lines(install.CommandsBefore));
        var hasCard = AgamaWriter.HasMarkedCard(answers);
        if (!answers.Storage.IsAsked || hasCard)
        {
            before.Append(LinuxShell.Template("install/suse.sh")).Append("ntl_profile=/tmp/profile/autoinst.xml\n").Append(hasCard ? "ntl_profile_cards\n" : null).Append(answers.Storage.IsAsked ? null : AgamaWriter.Disks(answers));
            before.Append("ntl_profile_write /tmp/profile/modified.xml\n");
        }

        var chroot = new List<XElement> { Script("ntlike.sh", AgamaWriter.Hook, false) };
        if (install.Updates == true)
        {
            // « do_online_update » ne servirait qu'à la seconde étape de YaST, qui n'a pas lieu.
            chroot.Add(Script("ntlike-updates.sh", Repositories(answers) + AgamaWriter.Update, true));
        }

        if (answers.AccountScript() is { } account)
        {
            chroot.Add(Script("ntlike-account.sh", account, true));
        }

        if (LinuxBootScripts.For(answers) is { } boot)
        {
            // YaST lance /bin/sh : le bash de SUSE 15 y refuse « <( ».
            chroot.Add(Script("ntlike-boot.sh", $"bash -s <<'NTLIKE_BOOT'\n{boot}NTLIKE_BOOT\n", true));
        }

        if (install.Oem)
        {
            chroot.Add(Script("ntlike-oem.sh", AgamaWriter.OemScript, true));
        }

        if (AgamaWriter.Lines(install.CommandsAfter) is { Length: > 0 } after)
        {
            chroot.Add(Script("ntlike-after.sh", after, false));
        }

        chroot.Add(Script(End, install.End == LinuxInstallEnd.Wait ? Clean + Wait : Clean, false));

        return Map("scripts", before.Length > 0 ? List("pre-scripts", [Script("ntlike-pre.sh", before.ToString(), null)]) : null, List("chroot-scripts", chroot));

        static XElement Script(string name, string text, bool? isInside) => Map(
            "script", isInside is { } inside ? Flag("chrooted", inside) : null, E("filename", name), E("interpreter", "shell"), E("source", new XCData("#!/bin/bash\n" + text)));
    }

    private const string End = "ntlike-end.sh";

    /// <summary>Copies du profil que YaST garde pour sa seconde étape : mots de passe et phrase secrète y sont.</summary>
    private const string Clean = "rm -f -- /mnt/var/adm/autoinstall/cache/*.xml /mnt/var/lib/autoinstall/autoconf/*.xml\n";

    /// <summary>YaST redémarre sans attendre : une touche est attendue sur une console à part, si elle s'ouvre.</summary>
    private const string Wait = """
        if command -v openvt >/dev/null && command -v chvt >/dev/null; then
            openvt -s -w -- bash -c 'printf "\n%s\n" "$1"; read -rsn 1 _' wait 'Installation terminée. Appuyez sur une touche pour redémarrer.' || true
        fi

        """;

    /// <summary>Dépôts de mises à jour d'openSUSE, quand le poste n'en a pas : le support seul n'en porte pas.</summary>
    private static string Repositories(LinuxAnswers answers)
    {
        var known = answers.Install.Offline == true ? [] : RpmMediaPool.Repositories(answers.Image, new LinuxOptions()).ToList();
        var updates = known.Where(r => r.Address.Contains("/update/", StringComparison.Ordinal)).ToList();
        updates = updates.Count > 0 ? updates : known;
        return updates.Count == 0
            ? string.Empty
            : $"if ! grep -qs '^baseurl *=.*{(updates[0].Address.Contains("/update/", StringComparison.Ordinal) ? "/update/" : "://.*/oss")}' /etc/zypp/repos.d/*.repo; then\n"
                + string.Concat(updates.Select(r => $"    zypper --non-interactive addrepo --refresh {LinuxShell.Quote(r.Address)} {LinuxShell.Quote("ntlike-" + r.Name)} || true\n")) + "fi\n";
    }

    /// <summary>Ajoute à chaque liste de scripts ceux de l'utilisateur, après ceux de NTLike ; la fin reste la dernière.</summary>
    private static void AddScripts(XElement scripts, XElement added)
    {
        foreach (var list in added.Elements())
        {
            if (scripts.Element(list.Name) is { } present)
            {
                var end = present.Elements().LastOrDefault(s => s.Element(Y + "filename")?.Value == End);
                end?.Remove();
                present.Add(list.Elements(), end);
            }
            else
            {
                scripts.Add(list);
            }
        }
    }

    /// <summary>Sections ajoutées : un profil complet, ou ses seules sections ; null si le texte est illisible.</summary>
    private static List<XElement>? Extra(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        try
        {
            var start = text.TrimStart();
            using var reader = XmlReader.Create(
                new StringReader(start.StartsWith("<?xml", StringComparison.Ordinal) || start.StartsWith("<profile", StringComparison.Ordinal) ? start : $"<profile xmlns=\"{Y}\" xmlns:config=\"{C}\">{text}</profile>"),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            return XDocument.Load(reader).Root!.Elements().Select(e => new XElement(e)).ToList();
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static XElement E(string name, object value) => new(Y + name, value);

    private static XElement Typed(string name, string type, object? value) => new(Y + name, new XAttribute(C + "type", type), value);

    private static XElement Flag(string name, bool value) => Typed(name, "boolean", value ? "true" : "false");

    private static XElement Number(string name, object value) => Typed(name, "integer", Convert.ToString(value, CultureInfo.InvariantCulture));

    private static XElement Symbol(string name, string value) => Typed(name, "symbol", value);

    private static XElement Map(string name, params XElement?[] children) => new(Y + name, children.OfType<XElement>().Where(c => c.HasElements || c.Value.Length > 0 || c.HasAttributes));

    private static XElement List(string name, IEnumerable<XElement> children) => Typed(name, "list", children);

    private static List<string> Values(IEnumerable<string> values) => values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).ToList();

    private static string Or(string? value, string other) => string.IsNullOrWhiteSpace(value) ? other : value.Trim();
}
