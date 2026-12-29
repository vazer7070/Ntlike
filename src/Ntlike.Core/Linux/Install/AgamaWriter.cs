using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Network;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Registration;

namespace Ntlike.Core.Linux.Install;

/// <summary>Profil d'Agama : openSUSE Leap 16, Tumbleweed et SLES 16, depuis la version 17 d'Agama.</summary>
/// <remarks>
/// Agama lance d'abord le script <c>inst.script</c>, qui choisit les disques sur le poste et écrit le profil définitif, puis lit ce profil
/// (<c>inst.auto</c>). Sans les disques demandés, le profil n'est pas écrit et rien n'est effacé.
/// </remarks>
public sealed class AgamaWriter : LinuxAnswerWriter
{
    /// <summary>Profil que lit Agama.</summary>
    internal const string Profile = "/run/ntlike/profile.json";

    /// <summary>Support, vu par la session live.</summary>
    internal const string Medium = "/run/initramfs/live";

    /// <summary>Clés d'un profil.</summary>
    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        "$schema", "bootloader", "hostname", "l10n", "localization", "proxy", "security", "product", "software", "network", "ntp", "questions", "access", "storage", "legacyAutoyastStorage",
        "iscsi", "files", "scripts", "user", "root", "dasd", "zfcp", "s390",
    };

    public override IReadOnlyList<LinuxInstaller> Installers { get; } = [LinuxInstaller.Agama];

    public override string Name => "Agama";

    public override string Extension => ".json";

    public override string Write(LinuxAnswers answers)
    {
        ArgumentNullException.ThrowIfNull(answers);
        var (identity, install, isFirst) = (answers.Options.Identity, answers.Install, IsFirst(answers.Image));
        var root = new JsonObject { ["product"] = new JsonObject { ["id"] = Product(answers.Image) } };
        LinuxRegistrationAnswers.AddTo((JsonObject)root["product"]!, answers);
        if (answers.HostName is { } name)
        {
            root["hostname"] = new JsonObject { ["static"] = name };
        }

        var (language, layout, zone) = (AgamaRegion.Language(identity.Language), AgamaRegion.Keyboard(identity.KeyboardLayout, identity.KeyboardVariant), AgamaRegion.Zone(identity.TimeZone));
        root[isFirst ? "localization" : "l10n"] = isFirst
            ? new JsonObject { ["language"] = language, ["keyboard"] = layout, ["timezone"] = zone }
            : new JsonObject { ["locale"] = language, ["keymap"] = layout, ["timezone"] = zone };
        root["software"] = Software(answers, isFirst);
        if (Connections(answers) is { Count: > 0 } connections)
        {
            root["network"] = new JsonObject { ["connections"] = connections };
        }

        AddAccounts(root, answers);
        if (install.Bootloader?.Trim() == "none" && !isFirst)
        {
            root["bootloader"] = new JsonObject { ["type"] = "none" };
        }

        if (!answers.Storage.IsAsked)
        {
            root["storage"] = Storage(answers, answers.Passphrase());
        }

        root["scripts"] = new JsonObject { ["post"] = Scripts(answers) };
        if (!Waits(answers))
        {
            root["questions"] = new JsonObject { ["policy"] = "auto" };
        }

        AnswerJson.Merge(root, install.Extra, "scripts/*", "software/packages");
        return AnswerJson.Text(root);
    }

    public override void AddTo(LinuxMediaContent content, LinuxAnswers answers, LinuxFile file)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(answers);
        ArgumentNullException.ThrowIfNull(file);
        var path = $"{LinuxMedia.PayloadFolder}/{answers.Id}";
        // Agama lit aussi les profils Jsonnet et AutoYaST, qu'il reconnaît à leur extension.
        var extension = Path.GetExtension(file.Source ?? string.Empty) is ".jsonnet" or ".xml" or ".erb" ? Path.GetExtension(file.Source)! : Extension;
        content.Files.Add(Place(file, path + extension));
        content.Files.Add(new LinuxFile { Path = path + ".sh", Content = Script(answers, extension), Mode = "0755", Sensitive = true });
        content.Entries.Add(new LinuxBootEntry(answers.Id, answers.Title)
        {
            Parameters = Parameters(answers, $"file://{Medium}/{path}.sh"),
            Without = ["inst.auto=*", "inst.script=*", "inst.install=*", "inst.finish=*", "rd.live.check", "mediacheck=*"],
            IsDefault = answers is { IsMain: true, Install.Unattended: true },
        });
    }

    /// <summary>Paramètres du noyau d'une installation.</summary>
    /// <param name="answers">Installation.</param>
    /// <param name="script">Adresse du script <c>auto.sh</c>.</param>
    internal static List<string> Parameters(LinuxAnswers answers, string script)
    {
        List<string> parameters = ["inst.script=" + script, "inst.auto=file://" + Profile, "inst.finish=" + answers.Install.End switch { LinuxInstallEnd.ShutDown => "poweroff", LinuxInstallEnd.Wait => "stop", _ => "reboot" }];
        if (Waits(answers))
        {
            parameters.Add("inst.install=0");
        }

        if (answers.Proxy is { } proxy)
        {
            parameters.Add("proxy=" + proxy);
        }

        if (!IsFirst(answers.Image) && answers.Install.Offline != true && Mirrors(answers) is { Count: > 0 } mirrors)
        {
            parameters.Add("inst.install_url=" + string.Join(',', mirrors));
        }

        return parameters;
    }

    public override void Check(LinuxCheckContext context, LinuxInstallOptions install)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(install);
        CheckCommon(context, install, ["zfs", "f2fs", "jfs"]);
        CheckPlace(context, install);
        if (!string.IsNullOrWhiteSpace(install.Extra) && AnswerJson.Parse(install.Extra) is null)
        {
            context.Error("NTL-LINS-152", "linux.install.extra", "Ajout illisible : Agama attend un objet JSON.");
        }
    }

    /// <summary>Contrôles des deux installeurs de SUSE.</summary>
    /// <param name="context">Contexte du contrôle.</param>
    /// <param name="install">Installation.</param>
    /// <param name="unknown">Systèmes de fichiers que l'installeur ne sait pas créer.</param>
    internal static void CheckCommon(LinuxCheckContext context, LinuxInstallOptions install, IReadOnlyList<string> unknown)
    {
        if (FileSystems(install).FirstOrDefault(unknown.Contains) is { } name)
        {
            context.Error("NTL-LINS-150", "linux.install.fileSystem", $"L'installeur d'openSUSE et de SUSE ne sait pas créer de volume {name}.");
        }

        if (install.Offline == true && context.Image is { } media && IsOnline(media))
        {
            context.Warn("NTL-LINS-151", "linux.install.offline", "Cette image ne porte aucun paquet : l'installation a besoin du réseau.");
        }

        if (install.Offline != true && context.Image is { Distribution: "sles" or "sled" or "sles_sap" } suse && IsOnline(suse) && !HasPackages(context.Options)
            && !LinuxRegistrationAnswers.AreNeeded(suse, context.Options, install))
        {
            context.Warn(
                "NTL-LINS-156", "linux.install.mirror", "Cette image ne porte aucun paquet : SUSE les donne après un enregistrement.",
                "Donnez un miroir, l'ISO « Full », ou l'enregistrement dans les lignes ajoutées.");
        }

        if (install.Updates == true && context.Image?.Distribution is "sles" or "sled" or "sles_sap" && !IsSupplied(context.Options)
            && !LinuxRegistrationAnswers.AreNeeded(context.Image, context.Options, install))
        {
            context.Warn("NTL-LINS-154", "linux.install.updates", "SUSE Linux Enterprise ne reçoit de mises à jour qu'une fois enregistré.");
        }

        if (install.Firmware != LinuxFirmware.Automatic)
        {
            context.Warn("NTL-LINS-155", "linux.install.firmware", "Partitions de démarrage : l'installeur suit toujours le micrologiciel du poste.");
        }

        if (install.ThirdParty)
        {
            context.Warn("NTL-LINS-153", "linux.install.thirdParty", "L'installeur d'openSUSE et de SUSE n'a ni pilotes propriétaires ni codecs.", "Ajoutez le dépôt Packman ou celui du constructeur et les paquets voulus dans le preset.");
        }
    }

    /// <summary>Anaconda et Agama installent le chargeur sur un disque entier.</summary>
    internal static void CheckPlace(LinuxCheckContext context, LinuxInstallOptions install)
    {
        if (KickstartStorage.IsPartition(KickstartStorage.Place(install)))
        {
            context.Warn("NTL-LINS-119", "linux.install.bootloader", "Chargeur de démarrage sur une partition : son disque sera employé.");
        }
    }

    internal static bool IsOnline(LinuxImageInfo image) => image.Edition is "online" or "netinst";

    /// <summary>Le poste aura des dépôts : un miroir, des dépôts ajoutés ou un enregistrement.</summary>
    private static bool IsSupplied(LinuxOptions options) =>
        HasPackages(options) || options.Repositories.Add.Any(r => r is { Enabled: true, BuildOnly: false });

    /// <summary>L'installeur aura des paquets : un miroir ou un enregistrement.</summary>
    private static bool HasPackages(LinuxOptions options) =>
        !string.IsNullOrWhiteSpace(options.Install.Mirror)
        || (options.Install.Extra is { } extra && (extra.Contains("suse_register", StringComparison.Ordinal) || extra.Contains("registrationCode", StringComparison.Ordinal)));

    /// <summary>Agama lit aussi des profils Jsonnet et AutoYaST.</summary>
    public override bool Reads(string path) => Path.GetExtension(path) is not (".jsonnet" or ".xml" or ".erb");

    public override bool Recognizes(string text) => AnswerJson.Parse(text) is { } root && (root["product"] is JsonObject || root["legacyAutoyastStorage"] is not null || root["storage"]?["drives"] is not null || root["l10n"] is JsonObject);

    public override IReadOnlyList<LinuxAnswerProblem> Validate(string text, LinuxImageInfo? image = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var (root, unreadable) = AnswerJson.Read(text);
        if (root is null)
        {
            return [unreadable!];
        }

        // Agama refuse un profil entier pour une seule clé inconnue.
        var problems = root.Where(p => !Known.Contains(p.Key)).Select(p => new LinuxAnswerProblem(AnswerJson.LineOf(text, p.Key), $"Clé « {p.Key} » inconnue d'Agama.")).ToList();
        if (AnswerJson.String(root["product"]?["id"]) is null or "")
        {
            problems.Add(new(AnswerJson.LineOf(text, "product"), "Produit absent : Agama le demandera.") { IsError = false });
        }

        if (root["storage"] is JsonObject storage)
        {
            CheckStorage(text, storage, problems);
        }

        foreach (var name in new[] { "root", "user" }.Where(n => root[n] is JsonObject account && AnswerJson.String(account["password"]) is null or "" && account["sshPublicKey"] is null && account["sshPublicKeys"] is null))
        {
            problems.Add(new(AnswerJson.LineOf(text, name), $"Compte « {name} » sans mot de passe ni clé."));
        }

        if (root["root"] is null && root["user"] is null)
        {
            problems.Add(new(0, "Ni « root » ni « user » : l'installation ne commencera pas seule."));
        }

        return problems;
    }

    /// <summary>L'installeur montre ses choix et attend.</summary>
    internal static bool Waits(LinuxAnswers answers) => !answers.Install.Unattended || answers.Questions.Count > 0 || answers.Storage.IsAsked;

    /// <summary>Agama 17 et 18, des images 16.0 : les langues sous « localization », pas de « inst.install_url ».</summary>
    private static bool IsFirst(LinuxImageInfo image) => image.Version is "16.0" or "16";

    /// <summary>Identifiant du produit ; le script du support emploie celui que connaît l'installeur s'il porte un autre nom.</summary>
    private static string Product(LinuxImageInfo image) => image.Distribution switch
    {
        "opensuse-tumbleweed" => "Tumbleweed",
        "opensuse-microos" => "MicroOS",
        "opensuse-slowroll" => "Slowroll",
        "sles" => "SLES",
        "sles_sap" => "SLES_SAP",
        _ => "openSUSE_Leap",
    };

    private static JsonObject Software(LinuxAnswers answers, bool isFirst)
    {
        var install = answers.Install;
        var software = new JsonObject();
        if (Patterns(install.Variant) is { Count: > 0 } patterns)
        {
            software["patterns"] = AnswerJson.Array(patterns);
        }

        if (Packages(answers) is { Count: > 0 } packages)
        {
            software["packages"] = AnswerJson.Array(packages);
        }

        if (answers.Options.Packages.Recommended == false)
        {
            software["onlyRequired"] = true;
        }

        if (isFirst && install.Offline != true && Mirrors(answers) is { Count: > 0 } mirrors)
        {
            software["extraRepositories"] = new JsonArray([.. mirrors.Select((m, i) => (JsonNode)new JsonObject { ["alias"] = string.Create(CultureInfo.InvariantCulture, $"ntlike-{i + 1}"), ["url"] = m, ["priority"] = 90 })]);
        }

        return software;
    }

    /// <summary>« gnome », « kde, multimedia » ; « minimal » = ce que le produit exige.</summary>
    internal static List<string> Patterns(string? variant) => variant?.Trim() is null or "" or "minimal"
        ? []
        : variant.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(n => n.StartsWith("patterns-", StringComparison.Ordinal) ? n[9..] : n).ToList();

    internal static List<string> Packages(LinuxAnswers answers) =>
        [.. new[] { answers.Content.InstalledKernel, answers.Install.Oem ? "jeos-firstboot" : null }.OfType<string>().Where(p => p.Length > 0)];

    /// <summary>Dépôts du miroir demandé, à la place de ceux de l'installeur ; ceux de la distribution pour un support qui se passerait du réseau.</summary>
    internal static List<string> Mirrors(LinuxAnswers answers) =>
        answers.Mirror is not null || (answers.Install.Offline == false && !IsOnline(answers.Image))
            ? RpmMediaPool.Repositories(answers.Image, answers.Mirror is null ? new LinuxOptions() : answers.Options)
                .Where(r => string.IsNullOrWhiteSpace(answers.Install.Mirror) || r.Name == "install")
                .Select(r => r.Address.Replace("$releasever", answers.Image.Version ?? string.Empty, StringComparison.Ordinal).Replace("$basearch", RpmMediaPool.Architecture(answers.Image), StringComparison.Ordinal))
                .ToList()
            : [];

    private static void AddAccounts(JsonObject root, LinuxAnswers answers)
    {
        var identity = answers.Options.Identity;
        if (answers.Account is { } account)
        {
            root["user"] = new JsonObject
            {
                ["fullName"] = Or(account.FullName, account.Name.Trim()),
                ["userName"] = account.Name.Trim(),

                // Sans mot de passe, Agama refuse le compte ; « ! » le ferme.
                ["password"] = answers.AccountHash() ?? "!",
                ["hashedPassword"] = true,
            };
        }

        var hash = identity.LockRoot == true ? null : answers.RootHash();
        var keys = identity.RootSshKeys.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k.Trim()).ToList();
        if (hash is null && keys.Count == 0 && root["user"] is not null)
        {
            return;
        }

        // Un compte au moins est exigé, même quand l'utilisateur crée le sien au premier démarrage.
        var target = new JsonObject { ["password"] = hash ?? "!", ["hashedPassword"] = true };
        if (keys.Count > 0)
        {
            target["sshPublicKey"] = keys[0];
        }

        root["root"] = target;
    }

    private static JsonArray Connections(LinuxAnswers answers)
    {
        var options = answers.Options.Network;
        var connections = new JsonArray();
        // Une carte désignée par un motif garde DHCP pendant l'installation ; les étapes de NTLike la règlent ensuite.
        foreach (var link in options.Interfaces.Where(i => i.Match.Trim() is { Length: > 0 } m && !m.Contains('*', StringComparison.Ordinal)))
        {
            var addresses = Values(link.Addresses);
            var gateways = Values(link.Gateways);
            var (name, mac) = (LinuxAnswers.CardOf(link.Match), LinuxAnswers.Mac(link.Match));
            if (mac is not null && link.Vlan is not null && answers.IsAlone)
            {
                // Rien ne cherche le nom de la carte.
                continue;
            }

            var own = link.Vlan is null ? name : string.Create(CultureInfo.InvariantCulture, $"{name}.{link.Vlan}");

            // NetworkManager refuse une adresse MAC comme nom de carte, et tout le profil avec elle.
            var connection = mac is not null && link.Vlan is null ? new JsonObject { ["id"] = "mac-" + mac.Replace(":", string.Empty, StringComparison.Ordinal), ["macAddress"] = mac } : new JsonObject { ["id"] = own, ["interface"] = own };
            var (hasV4, hasV6) = (addresses.Any(a => !LinuxNetworkAddress.IsIpv6(a)), addresses.Any(LinuxNetworkAddress.IsIpv6));
            connection["method4"] = link.Dhcp ? "auto" : hasV4 ? "manual" : "disabled";
            connection["method6"] = options.DisableIpv6 ? "disabled" : hasV6 && !link.Dhcp ? "manual" : "auto";
            Add("addresses", addresses);
            Set("gateway4", gateways.FirstOrDefault(g => !LinuxNetworkAddress.IsIpv6(g)));
            Set("gateway6", gateways.FirstOrDefault(LinuxNetworkAddress.IsIpv6));
            Add("nameservers", Values(link.DnsServers.Count > 0 ? link.DnsServers : options.DnsServers));
            if (link.Mtu is { } mtu)
            {
                connection["mtu"] = mtu;
            }

            if (link.Vlan is { } vlan)
            {
                connection["vlan"] = new JsonObject { ["id"] = vlan, ["parent"] = name };
            }

            connections.Add((JsonNode)connection);

            void Add(string key, List<string> values)
            {
                if (values.Count > 0)
                {
                    connection[key] = AnswerJson.Array(values);
                }
            }

            void Set(string key, string? value)
            {
                if (value is not null)
                {
                    connection[key] = value;
                }
            }
        }

        return connections;
    }

    /// <summary>Scripts exécutés une fois le système en place dans <c>/mnt</c>.</summary>
    private static JsonArray Scripts(LinuxAnswers answers)
    {
        var scripts = new JsonArray(Script("ntlike.sh", Hook, false));
        if (answers.Install.Updates == true)
        {
            scripts.Add((JsonNode)Script("ntlike-updates.sh", Update, true));
        }

        if (answers.IsAlone && answers.Options.Identity.TimeZone?.Trim() is { Length: > 0 } zone && AgamaRegion.Zone(zone) == "UTC")
        {
            // Aucune étape ne remettra ce fuseau, qu'Agama ignore.
            scripts.Add((JsonNode)Script("ntlike-zone.sh", $"ln -sfn -- {LinuxShell.Quote("/usr/share/zoneinfo/" + zone)} /etc/localtime\n", true));
        }

        if (answers.AccountScript() is { } account)
        {
            scripts.Add((JsonNode)Script("ntlike-account.sh", account, true));
        }

        if (LinuxBootScripts.For(answers) is { } boot)
        {
            scripts.Add((JsonNode)Script("ntlike-boot.sh", boot, true));
        }

        if (answers.Install.Oem)
        {
            scripts.Add((JsonNode)Script("ntlike-oem.sh", OemScript, true));
        }

        if (Lines(answers.Install.CommandsAfter) is { Length: > 0 } after)
        {
            scripts.Add((JsonNode)Script("ntlike-after.sh", after, false));
        }

        return scripts;

        static JsonObject Script(string name, string text, bool isInside) => new() { ["name"] = name, ["content"] = "#!/bin/bash\n" + text, ["chroot"] = isInside };
    }

    /// <summary>Étapes du support, puis retour sans erreur : un échec est noté dans le système installé.</summary>
    internal static string Hook => "export NTL_ROOT=/mnt\n" + LinuxShell.Template("install/media.sh");

    /// <summary>Mises à jour des paquets installés, dans le système en place.</summary>
    internal const string Update = "zypper --non-interactive update --no-confirm || true\n";

    /// <summary>Questions du premier démarrage : langue, clavier, mot de passe.</summary>
    internal const string OemScript = "mkdir -p /var/lib/YaST2\n: >/var/lib/YaST2/reconfig_system\nsystemctl enable jeos-firstboot.service\n";

    /// <summary>Script lancé avant la lecture du profil.</summary>
    private static string Script(LinuxAnswers answers, string extension)
    {
        var (storage, isOwn) = (answers.Storage, !string.IsNullOrEmpty(answers.Install.AnswerFile));
        var text = new StringBuilder("#!/bin/bash\n# Installation préparée par NTLike : écrit le profil que lit Agama.\n");
        text.Append(LinuxShell.Template("install/suse.sh"));
        if (answers.OwnHostName is { } name)
        {
            text.Append(CultureInfo.InvariantCulture, $"echo {LinuxShell.Quote(name)} >/tmp/ntlike-host\n");
        }

        text.Append(CultureInfo.InvariantCulture, $"ntl_profile_get {Medium}/{LinuxMedia.PayloadFolder}/{answers.Id}{extension} inst.script\n").Append(Lines(answers.Install.CommandsBefore));
        if (isOwn)
        {
            return text.Append("cat >/run/ntlike/hook.sh <<'NTLIKE_HOOK'\n#!/bin/bash\n").Append(Hook).Append("NTLIKE_HOOK\nntl_profile_own ").Append(Profile).Append('\n').ToString();
        }

        text.Append("ntl_profile_product\nntl_profile_region\n");
        if (HasMarkedCard(answers, isVlanOnly: true))
        {
            text.Append("ntl_profile_cards\n");
        }

        if (!storage.IsAsked)
        {
            text.Append(Disks(answers));
            if (KickstartStorage.Place(answers.Install) is { } place)
            {
                text.Append(KickstartStorage.BootDisk).Append(CultureInfo.InvariantCulture, $"ntl_profile_boot \"$(ntl_boot_disk {LinuxShell.Quote(place)})\"\n");
            }
        }

        return text.Append("ntl_profile_write ").Append(Profile).Append('\n').ToString();
    }

    /// <summary>Le profil désigne une carte par un repère.</summary>
    internal static bool HasMarkedCard(LinuxAnswers answers, bool isVlanOnly = false) => answers.Options.Network.Interfaces.Any(i => LinuxAnswers.Mac(i.Match) is not null && (!isVlanOnly || i.Vlan is not null));

    /// <summary>Choix des disques et des partitions existantes ; s'arrête s'il en manque.</summary>
    internal static string Disks(LinuxAnswers answers)
    {
        var storage = answers.Storage;
        var text = new StringBuilder(LinuxDiskShell.Choose(storage, answers.Install.EraseDisk && storage.IsEncrypted));
        text.Append(CultureInfo.InvariantCulture, $"ntl_profile_disks {storage.Disks.Count} \"$@\"\n");
        foreach (var volume in storage.Volumes.Where(v => !string.IsNullOrWhiteSpace(v.Partition?.Device)))
        {
            text.Append(CultureInfo.InvariantCulture, $"ntl_profile_part {Mark(volume)} {volume.Disk} {LinuxShell.Quote(volume.Partition!.Device!.Trim())}\n");
        }

        return text.ToString();
    }

    /// <summary>Taille d'une partition de démarrage, en Mio ; 8 pour celle de GRUB, comme YaST : son RAID, LVM et btrfs y tiennent.</summary>
    internal static string BootSize(LinuxVolume volume) => (volume.Kind == LinuxVolumeKind.Efi ? volume.Megabytes ?? LinuxStorage.DefaultEfi : 8).ToString(CultureInfo.InvariantCulture);

    /// <summary>Disque du poste, dans le profil du support.</summary>
    internal static string Disk(int number) => string.Create(CultureInfo.InvariantCulture, $"@DISK{number}@");

    /// <summary>Partition existante, dans le profil du support.</summary>
    internal static string Mark(LinuxVolume volume) => "PART" + (volume.Kind == LinuxVolumeKind.Swap ? "swap" : LinuxShell.Slug(volume.Mount.Trim('/') is { Length: > 0 } name ? name : "root"));

    private static JsonObject Storage(LinuxAnswers answers, string? passphrase)
    {
        var (storage, install) = (answers.Storage, answers.Install);
        var disks = Enumerable.Range(1, storage.Disks.Count).ToList();
        var level = storage.Raid switch { LinuxRaid.None => null, LinuxRaid.Raid0 => "raid0", LinuxRaid.Raid5 => "raid5", LinuxRaid.Raid6 => "raid6", LinuxRaid.Raid10 => "raid10", _ => "raid1" };
        var partitions = disks.ToDictionary(d => d, _ => new JsonArray());
        if (!storage.KeepsExisting)
        {
            foreach (var list in partitions.Values)
            {
                list.Add((JsonNode)new JsonObject { ["search"] = "*", ["delete"] = true });
            }
        }

        // Agama ajoute lui-même les partitions de démarrage du micrologiciel, sauf si le preset en donne la taille ou si un RAID en veut sur chaque disque.
        var (hasBoot, boot) = (KickstartStorage.Place(install) is not null, new JsonArray());
        var volumes = storage.Volumes.Where(v => !v.IsLogical && v.Kind != LinuxVolumeKind.BiosBoot && (v.Kind != LinuxVolumeKind.Efi || v.Partition is not null || install.EfiMegabytes is not null || (storage.IsRedundant && !hasBoot))).ToList();
        var array = new JsonArray();
        foreach (var (volume, disk) in (hasBoot ? [] : storage.EachBoot).SelectMany(v => disks.Select(d => (Volume: v, Disk: d))).Where(b => b.Volume.Kind == LinuxVolumeKind.BiosBoot || b.Disk != b.Volume.Disk))
        {
            // La fin de l'installation remplit celles des autres disques.
            partitions[disk].Add((JsonNode)new JsonObject { ["id"] = volume.Kind == LinuxVolumeKind.Efi ? "esp" : "bios_boot", ["size"] = BootSize(volume) + " MiB" });
        }

        foreach (var volume in volumes)
        {
            var isMoved = hasBoot && volume.Kind == LinuxVolumeKind.Efi && string.IsNullOrWhiteSpace(volume.Partition?.Device);
            var place = isMoved ? boot : level is null || volume.Kind == LinuxVolumeKind.Efi ? partitions[volume.Disk] : array;
            place.Add((JsonNode)Volume(volume, volume.IsEncrypted ? passphrase : null, isPartition: true));
        }

        var groups = new JsonArray();
        if (storage.HasGroup)
        {
            var members = new List<string>();
            foreach (var disk in level is null ? disks : [0])
            {
                members.Add(string.Create(CultureInfo.InvariantCulture, $"pv-{disk}"));
                var member = new JsonObject { ["alias"] = members[^1], ["id"] = "lvm", ["size"] = new JsonObject { ["min"] = "1 GiB" } };
                Lock(member, passphrase);
                (disk == 0 ? array : partitions[disk]).Add((JsonNode)member);
            }

            groups.Add((JsonNode)new JsonObject
            {
                ["name"] = storage.Group ?? "system",
                ["physicalVolumes"] = AnswerJson.Array(members),
                ["logicalVolumes"] = new JsonArray([.. storage.Volumes.Where(v => v.IsLogical).Select(v => (JsonNode)Volume(v, null, isPartition: false))]),
            });
        }

        if (level is not null)
        {
            foreach (var disk in disks)
            {
                partitions[disk].Add((JsonNode)new JsonObject { ["alias"] = string.Create(CultureInfo.InvariantCulture, $"raid-{disk}"), ["id"] = "raid", ["size"] = new JsonObject { ["min"] = "1 GiB" } });
            }
        }

        var root = new JsonObject
        {
            ["boot"] = install.Bootloader?.Trim() == "none" ? new JsonObject { ["configure"] = false } : new JsonObject { ["configure"] = true, ["device"] = hasBoot ? "boot-disk" : "disk-1" },
            ["drives"] = new JsonArray([.. disks.Select(d => (JsonNode)Drive(d, partitions[d], storage.KeepsExisting))]),
        };
        if (hasBoot)
        {
            // Disque du chargeur : rien n'y est effacé. « ntl_profile_boot » le réunit à un disque choisi si c'est le même.
            var drive = new JsonObject { ["search"] = "@BOOTDISK@", ["alias"] = "boot-disk" };
            if (boot.Count > 0)
            {
                drive["partitions"] = boot;
            }

            root["drives"]!.AsArray().Add((JsonNode)drive);
        }

        if (level is not null)
        {
            root["mdRaids"] = new JsonArray(new JsonObject { ["name"] = "system", ["level"] = level, ["devices"] = AnswerJson.Array(disks.Select(d => string.Create(CultureInfo.InvariantCulture, $"raid-{d}"))), ["partitions"] = array });
        }

        if (groups.Count > 0)
        {
            root["volumeGroups"] = groups;
        }

        return root;

        static JsonObject Drive(int disk, JsonArray partitions, bool keeps)
        {
            var drive = new JsonObject { ["search"] = Disk(disk), ["alias"] = string.Create(CultureInfo.InvariantCulture, $"disk-{disk}") };
            if (!keeps)
            {
                drive["ptableType"] = "gpt";
            }

            drive["partitions"] = partitions;
            return drive;
        }
    }

    private static JsonObject Volume(LinuxVolume volume, string? passphrase, bool isPartition)
    {
        var result = new JsonObject();
        var isExisting = !string.IsNullOrWhiteSpace(volume.Partition?.Device);
        if (isExisting)
        {
            result["search"] = $"@{Mark(volume)}@";
        }
        else
        {
            if (!isPartition)
            {
                result["name"] = volume.Name;
            }
            else if (volume.Kind is LinuxVolumeKind.Efi or LinuxVolumeKind.Swap)
            {
                result["id"] = volume.Kind == LinuxVolumeKind.Efi ? "esp" : "swap";
            }

            result["size"] = volume.Megabytes is { } size ? string.Create(CultureInfo.InvariantCulture, $"{size} MiB") : new JsonObject { ["min"] = volume.Mount == "/" ? "5 GiB" : "1 GiB" };
        }

        Lock(result, passphrase);
        var system = new JsonObject { ["path"] = volume.Kind == LinuxVolumeKind.Swap ? "swap" : volume.Mount };
        if (volume.Partition?.Keep == true)
        {
            system["reuseIfPossible"] = true;
        }

        system["type"] = volume.FileSystem;
        if (volume.Label is { } label)
        {
            system["label"] = label;
        }

        if (volume.Partition?.Options?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } options)
        {
            system["mountOptions"] = AnswerJson.Array(options);
        }

        result["filesystem"] = system;
        return result;
    }

    private static void Lock(JsonObject volume, string? passphrase)
    {
        if (passphrase is not null)
        {
            volume["encryption"] = new JsonObject { ["luks2"] = new JsonObject { ["password"] = passphrase } };
        }
    }

    private static void CheckStorage(string text, JsonObject storage, List<LinuxAnswerProblem> problems)
    {
        foreach (var key in storage.Select(p => p.Key).Where(k => k is not ("boot" or "drives" or "volumeGroups" or "mdRaids")))
        {
            problems.Add(new(AnswerJson.LineOf(text, key), $"Clé « storage.{key} » inconnue d'Agama."));
        }

        var devices = new[] { "drives", "mdRaids" }.SelectMany(k => (storage[k] as JsonArray)?.OfType<JsonObject>() ?? []).ToList();
        var parts = devices.SelectMany(d => (d["partitions"] as JsonArray)?.OfType<JsonObject>() ?? []).ToList();
        var aliases = devices.Concat(parts).Select(d => AnswerJson.String(d["alias"])).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var used = new List<string>();
        used.AddRange(devices.SelectMany(d => Names(d["devices"])));
        used.AddRange(((storage["volumeGroups"] as JsonArray)?.OfType<JsonObject>() ?? []).SelectMany(g => Names(g["physicalVolumes"])));
        if (AnswerJson.String(storage["boot"]?["device"]) is { } boot)
        {
            used.Add(boot);
        }

        foreach (var name in used.Where(n => !aliases.Contains(n)).Distinct(StringComparer.Ordinal))
        {
            problems.Add(new(AnswerJson.LineOf(text, "storage"), $"Alias « {name} » absent des disques et des partitions."));
        }

        static IEnumerable<string> Names(JsonNode? node) => (node as JsonArray)?.Select(AnswerJson.String).OfType<string>() ?? [];
    }

    private static List<string> Values(IEnumerable<string> values) => values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).ToList();

    internal static string Lines(IEnumerable<string> commands) => string.Concat(commands.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.ReplaceLineEndings("\n").Trim('\n') + "\n"));

    private static string Or(string? value, string other) => string.IsNullOrWhiteSpace(value) ? other : value.Trim();
}
