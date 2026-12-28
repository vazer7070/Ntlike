using System.Globalization;
using System.Text.Json.Nodes;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Network;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Planning;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace Ntlike.Core.Linux.Install;

/// <summary><c>autoinstall</c> : Ubuntu Server depuis 20.04, Ubuntu Desktop depuis 23.04.</summary>
/// <remarks>
/// Les clés sont à la racine du fichier : toutes les versions de Subiquity les lisent ainsi. Langue, comptes et services sont aussi réglés
/// par NTLike dans l'image ou à la fin de l'installation : rien ici ne dépend de cloud-init, que le preset peut retirer.
/// </remarks>
public sealed class AutoinstallWriter : LinuxAnswerWriter
{
    /// <summary>Sections que Subiquity sait montrer, avec leur nom dans NTLike quand il diffère.</summary>
    private static readonly Dictionary<string, string> Sections = new(StringComparer.Ordinal) { ["mirror"] = "apt", ["packages"] = "snaps", ["refresh"] = "refresh-installer" };

    /// <summary>Support vu par l'installeur.</summary>
    private const string Cdrom = "/cdrom/" + LinuxMedia.PayloadFolder;

    public override IReadOnlyList<LinuxInstaller> Installers { get; } = [LinuxInstaller.Subiquity, LinuxInstaller.DesktopProvision];

    public override string Name => "autoinstall";

    public override string Extension => ".yaml";

    public override string Write(LinuxAnswers answers)
    {
        ArgumentNullException.ThrowIfNull(answers);
        var root = Build(answers);
        var extra = Merge(root, answers.Install.Extra);
        return YamlText.Write(root) + extra;
    }

    /// <summary>
    /// Prépare les lignes de l'utilisateur : ses commandes rejoignent celles de NTLike, après elles ; ses autres clés prennent la place de
    /// celles de NTLike. Une clé écrite deux fois ne vaudrait que par la seconde.
    /// </summary>
    /// <returns>Lignes à écrire après <paramref name="root"/>.</returns>
    private static string Merge(JsonObject root, string? extra)
    {
        var lines = (extra ?? string.Empty).ReplaceLineEndings("\n").Trim('\n').Split('\n').ToList();
        if (lines.All(string.IsNullOrWhiteSpace))
        {
            return string.Empty;
        }

        var keys = Keys(string.Join('\n', lines));
        foreach (var ((key, value), index) in keys.Select((k, i) => (k, i)).Reverse())
        {
            var name = (key as YamlScalarNode)?.Value ?? string.Empty;
            if (name is "early-commands" or "late-commands" && value is YamlSequenceNode commands && root[name] is JsonArray list)
            {
                foreach (var command in commands.Children)
                {
                    list.Add(Node(command));
                }

                var (first, end) = ((int)key.Start.Line - 1, index + 1 < keys.Count ? (int)keys[index + 1].Key.Start.Line - 1 : lines.Count);
                lines.RemoveRange(first, end - first);
            }
            else
            {
                root.Remove(name);
            }
        }

        return lines.All(string.IsNullOrWhiteSpace) ? string.Empty : string.Join('\n', lines) + "\n";

        static JsonNode? Node(YamlNode node) => node is YamlSequenceNode words ? new JsonArray([.. words.Children.Select(Node)]) : JsonValue.Create((node as YamlScalarNode)?.Value ?? node.ToString());
    }

    /// <summary>Clés d'un texte YAML, une par ligne, dans son ordre ; vide s'il est illisible : <see cref="Validate"/> le dira.</summary>
    private static List<KeyValuePair<YamlNode, YamlNode>> Keys(string text)
    {
        var stream = new YamlStream();
        try
        {
            stream.Load(new StringReader(text));
        }
        catch (YamlException)
        {
            return [];
        }

        return stream.Documents is [{ RootNode: YamlMappingNode { Style: not MappingStyle.Flow } map }] ? map.Children.OrderBy(c => c.Key.Start.Line).ToList() : [];
    }

    /// <summary>Le même fichier pour cloud-init (<c>user-data</c>) : toutes les clés sous <c>autoinstall</c>.</summary>
    public static string ForCloudInit(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return "#cloud-config\nautoinstall:\n" + string.Concat(text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n').Select(l => (l.Length == 0 ? l : "  " + l) + "\n"));
    }

    /// <summary>Subiquity de 20.04 ne connaît pas <c>subiquity.autoinstallpath</c> : cloud-init lui donne les réponses.</summary>
    internal static bool UsesCloudInit(LinuxImageInfo image) => image.Version is { } version && (version.StartsWith("20.", StringComparison.Ordinal) || version.StartsWith("18.", StringComparison.Ordinal));

    public override void AddTo(LinuxMediaContent content, LinuxAnswers answers, LinuxFile file)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(answers);
        ArgumentNullException.ThrowIfNull(file);
        List<string> parameters = answers.Install.Unattended ? ["autoinstall"] : [];
        if (answers.Storage.KeepsExisting)
        {
            // Avec l'ancien moteur, un disque déjà partitionné n'a aucune place libre.
            parameters.Add("subiquity-storage-version=2");
        }

        if (UsesCloudInit(answers.Image))
        {
            // Un fichier de l'utilisateur est pris tel quel : « #cloud-config » et « autoinstall: » compris.
            var folder = $"{LinuxMedia.PayloadFolder}/{answers.Id}";
            content.Files.Add(file.Content is { } text ? new LinuxFile { Path = folder + "/user-data", Content = ForCloudInit(text), Sensitive = file.Sensitive } : Place(file, folder + "/user-data"));
            content.Files.Add(new LinuxFile { Path = folder + "/meta-data", Content = "instance-id: ntlike\n" });
            parameters.Add($"ds=nocloud;s=/cdrom/{folder}/");
        }
        else
        {
            var path = $"{LinuxMedia.PayloadFolder}/{answers.Id}{Extension}";
            content.Files.Add(Place(file, path));
            parameters.Add("subiquity.autoinstallpath=/cdrom/" + path);
        }

        if ((AutoinstallStorage.NeedsHelper(answers.Storage) || answers.Storage.IsRedundant) && !content.Files.Any(f => f.Path == LinuxMedia.PayloadFolder + "/storage.py"))
        {
            content.Files.Add(new LinuxFile { Path = LinuxMedia.PayloadFolder + "/storage.py", Content = LinuxShell.Template("install/storage.py") });
        }

        content.Entries.Add(new LinuxBootEntry(answers.Id, answers.Title) { Parameters = parameters, IsDefault = answers is { IsMain: true, Install.Unattended: true } });
    }

    public override void Check(LinuxCheckContext context, LinuxInstallOptions install)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(install);
        var options = context.Options;
        if (install.EraseDisk)
        {
            context.Warn("NTL-LINS-130", "linux.install.eraseDisk", "L'installeur d'Ubuntu ne remplit pas le disque de données aléatoires.");
        }

        if (install.Oem && context.Image?.Installer == LinuxInstaller.Subiquity)
        {
            context.Warn("NTL-LINS-131", "linux.install.oem", "Compte au premier démarrage : images de bureau seulement.", "Ubuntu Server n'a pas d'assistant : créez un compte dans le preset.");
        }

        if (install.Bootloader?.Trim() == "none")
        {
            context.Warn("NTL-LINS-132", "linux.install.bootloader", "L'installeur d'Ubuntu pose toujours le chargeur de démarrage.");
        }

        CheckZfs(context, install);
        var family = context.Family ?? LinuxFamily.Debian;
        var removal = LinuxRemovalRequest.Of(options, family, context.Image?.Distribution, context.Image?.Architecture);
        if (install.Extra is { Length: > 0 } extra && removal.Names("cloud-init")
            && extra.Split('\n').Any(l => l.Split(':')[0] is "user-data" or "snaps" or "ssh" or "ubuntu-pro"))
        {
            context.Warn(
                "NTL-LINS-133", "linux.install.extra", "cloud-init est retiré : user-data, snaps, ssh et ubuntu-pro n'auront aucun effet.",
                "Ces clés d'autoinstall sont appliquées par cloud-init au premier démarrage. Les réglages de NTLike n'en dépendent pas.");
        }
    }

    /// <summary>ZFS sur un seul disque : la disposition de l'installeur, telle quelle ; ailleurs, des volumes sur les partitions du preset.</summary>
    private static void CheckZfs(LinuxCheckContext context, LinuxInstallOptions install)
    {
        var storage = LinuxStorage.Of(install, context.Image?.Installer ?? LinuxInstaller.Subiquity);
        var volumes = storage.Volumes.Where(v => v.FileSystem == "zfs").ToList();
        if (volumes.Count == 0)
        {
            return;
        }

        if (!storage.IsPlain && volumes.Any(v => v.IsLogical || v.IsEncrypted || v.Partition is { Keep: true }))
        {
            context.Error("NTL-LINS-122", "linux.install.fileSystem", "ZFS impossible avec un groupe LVM, une partition gardée, ou le chiffrement de plusieurs disques ou partitions.");
            return;
        }

        List<string> ignored = storage.IsPlain
            ?
            [
                .. install.Firmware != LinuxFirmware.Automatic ? ["micrologiciel"] : Array.Empty<string>(),
                .. install.EfiMegabytes is not null ? ["partition EFI"] : Array.Empty<string>(),
                .. install.BootMegabytes is not null ? ["/boot"] : Array.Empty<string>(),
                .. install.SwapMegabytes is not null ? ["espace d'échange"] : Array.Empty<string>(),
                .. install.Layout == LinuxDiskLayout.Lvm || !string.IsNullOrWhiteSpace(install.VolumeGroup) ? ["LVM"] : Array.Empty<string>(),
            ]
            :
            [
                .. volumes.Any(v => v is { Kind: LinuxVolumeKind.Boot, Partition.FileSystem: { } name } && name.Trim() is not ("" or "zfs")) ? ["système de fichiers de /boot"] : Array.Empty<string>(),
                .. volumes.Any(v => !string.IsNullOrWhiteSpace(v.Partition?.Options)) ? ["options de montage"] : Array.Empty<string>(),
            ];
        if (ignored.Count > 0)
        {
            context.Warn("NTL-LINS-135", "linux.install.fileSystem", $"Sans effet avec ZFS : {string.Join(", ", ignored)}.");
        }
    }

    public override bool Recognizes(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Split('\n').Any(l => l.TrimEnd() is "autoinstall:" or "version: 1" or "  version: 1");
    }

    public override IReadOnlyList<LinuxAnswerProblem> Validate(string text, LinuxImageInfo? image = null) => AutoinstallValidator.Validate(text, image);

    private static JsonObject Build(LinuxAnswers answers)
    {
        var (install, identity) = (answers.Install, answers.Options.Identity);
        var root = new JsonObject { ["version"] = 1 };
        Interactive(root, answers);
        Text(root, "locale", identity.Language);
        if (LinuxKeyboardNames.ForInstaller(identity.KeyboardLayout ?? string.Empty, identity.KeyboardVariant) is { } known)
        {
            var keyboard = new JsonObject { ["layout"] = known.Layout };
            Text(keyboard, "variant", known.Variant);
            Text(keyboard, "toggle", identity.KeyboardOptions?.Split(',').FirstOrDefault(o => o.StartsWith("grp:", StringComparison.Ordinal))?[4..]);
            root["keyboard"] = keyboard;
        }

        Text(root, "timezone", Zone(answers));
        Account(root, answers);
        var source = new JsonObject();
        if (install.Variant is { Length: > 0 } variant)
        {
            source["id"] = answers.Image.Variants.FirstOrDefault(v => LinuxTargets.IsNamed(v, variant))?.Id ?? variant;
        }

        if (install.Offline == true)
        {
            source["search_drivers"] = false;
        }

        if (source.Count > 0)
        {
            root["source"] = source;
        }

        if (Network(answers.Options.Network) is { } network)
        {
            root["network"] = network;
        }

        Text(root, "proxy", answers.Proxy);
        if (Apt(answers) is { Count: > 0 } apt)
        {
            root["apt"] = apt;
        }

        if (!answers.Storage.IsAsked)
        {
            root["storage"] = AutoinstallStorage.Write(answers);
        }

        if (answers.Content.InstalledKernel is { Length: > 0 } kernel)
        {
            root["kernel"] = new JsonObject { ["package"] = kernel };
        }

        if (install.ThirdParty)
        {
            root["drivers"] = new JsonObject { ["install"] = true };
            root["codecs"] = new JsonObject { ["install"] = true };
        }

        if (install.Offline == true)
        {
            root["refresh-installer"] = new JsonObject { ["update"] = false };
        }

        if (install.Updates == true)
        {
            root["updates"] = "all";
        }

        Commands(root, answers);
        root["shutdown"] = install.End == LinuxInstallEnd.ShutDown ? "poweroff" : "reboot";
        return root;
    }

    /// <summary>Fuseau que l'installeur a dans sa liste, ou null : l'étape « Nom, langue et heure » écrit toujours celui du preset.</summary>
    private static string? Zone(LinuxAnswers answers) =>
        answers.Options.Identity.TimeZone is { } zone && !string.IsNullOrWhiteSpace(zone) ? LinuxTimeZoneNames.ForSubiquity(zone, answers.Image) : null;

    private static void Interactive(JsonObject root, LinuxAnswers answers)
    {
        var sections = answers.Questions.Where(q => !q.Contains('/', StringComparison.Ordinal)).Select(q => Sections.GetValueOrDefault(q, q)).ToList();
        if (answers.Storage.IsAsked && !sections.Contains("storage") && !sections.Contains("*"))
        {
            sections.Add("storage");
        }

        if (sections.Count > 0)
        {
            root["interactive-sections"] = new JsonArray([.. sections.Select(s => JsonValue.Create(s))]);
        }
    }

    private static void Account(JsonObject root, LinuxAnswers answers)
    {
        if (answers.Account is { } account)
        {
            var user = new JsonObject
            {
                ["realname"] = string.IsNullOrWhiteSpace(account.FullName) ? account.Name : account.FullName,
                ["username"] = account.Name,
                ["hostname"] = answers.HostName ?? (answers.Image.Installer == LinuxInstaller.Subiquity ? "ubuntu-server" : "ubuntu"),

                // Sans mot de passe, le compte reste verrouillé.
                ["password"] = answers.AccountHash() ?? "!",
            };
            root["identity"] = user;
        }
        else if (!answers.AsksAccount && (answers.Image.Installer == LinuxInstaller.Subiquity || answers is { IsAlone: true, Refused: not null }))
        {
            // Subiquity exige un compte ou « user-data » ; sans cette liste, même vide, cloud-init créerait « ubuntu ». Sur un bureau sans aucun
            // compte, l'assistant du premier démarrage le demande.
            var data = new JsonObject { ["users"] = answers is { IsAlone: true, Refused: { } refused } ? new JsonArray(CloudUser(answers, refused)) : new JsonArray() };
            Text(data, "hostname", answers.HostName);
            root["user-data"] = data;
        }
    }

    /// <summary>Compte que cloud-init crée au premier démarrage, faute de l'être par l'installeur.</summary>
    private static JsonObject CloudUser(LinuxAnswers answers, LinuxAccount account)
    {
        var hash = answers.HashOf(account);
        var user = new JsonObject
        {
            ["name"] = account.Name,
            ["gecos"] = string.IsNullOrWhiteSpace(account.FullName) ? account.Name : account.FullName,
            ["shell"] = string.IsNullOrEmpty(account.Shell) ? "/bin/bash" : account.Shell,
            ["lock_passwd"] = hash is null,
        };
        Text(user, "passwd", hash);
        Text(user, "homedir", account.Home);
        if (account.Uid is { } uid)
        {
            user["uid"] = uid;
        }

        List<string> groups = [.. account.Administrator || account.PasswordlessSudo ? ["adm", "cdrom", "dip", "plugdev", "sudo"] : Array.Empty<string>(), .. account.Groups];
        if (groups.Count > 0)
        {
            user["groups"] = new JsonArray([.. groups.Distinct(StringComparer.Ordinal).Select(g => JsonValue.Create(g))]);
        }

        if (account.PasswordlessSudo)
        {
            user["sudo"] = "ALL=(ALL) NOPASSWD:ALL";
        }

        if (account.SshKeys.Count > 0)
        {
            user["ssh_authorized_keys"] = new JsonArray([.. account.SshKeys.Select(k => JsonValue.Create(k))]);
        }

        return user;
    }

    private static JsonObject Apt(LinuxAnswers answers)
    {
        var apt = new JsonObject();
        if (answers.Mirror is { } mirror)
        {
            var isOld = answers.Image.Version is { } version && double.TryParse(string.Join('.', version.Split('.').Take(2)), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) && number < 23;
            if (isOld)
            {
                apt["primary"] = new JsonArray(new JsonObject { ["arches"] = new JsonArray("default"), ["uri"] = mirror });
            }
            else
            {
                apt["mirror-selection"] = new JsonObject { ["primary"] = new JsonArray(new JsonObject { ["uri"] = mirror }) };
            }
        }

        if (answers.Install.Offline == true)
        {
            apt["fallback"] = "offline-install";
        }

        if (answers.Mirror is not null || answers.Install.Offline == true)
        {
            apt["geoip"] = false;
        }

        return apt;
    }

    /// <summary>Réseau au format netplan ; null = adresse automatique, le choix de l'installeur.</summary>
    /// <remarks>Le Wi-Fi n'y est pas : netplan veut le nom de la carte, que NTLike ne connaît pas ; il est réglé dans le système installé.</remarks>
    private static JsonObject? Network(LinuxNetworkOptions options)
    {
        var (ethernets, vlans) = (new JsonObject(), new JsonObject());
        for (var i = 0; i < options.Interfaces.Count; i++)
        {
            var item = options.Interfaces[i];
            var match = item.Match.Trim();
            var isMac = match.Count(c => c == ':') == 5;
            var isPlain = !isMac && match.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');
            var key = isPlain ? match : string.Create(CultureInfo.InvariantCulture, $"ntlike{i}");
            if (match.Length == 0)
            {
                continue;
            }

            if (ethernets[key] is not JsonObject link)
            {
                ethernets[key] = link = isPlain ? [] : new JsonObject { ["match"] = new JsonObject { [isMac ? "macaddress" : "name"] = match } };
            }

            if (item.WakeOnLan)
            {
                link["wakeonlan"] = true;
            }

            var target = link;
            if (item.Vlan is { } vlan)
            {
                link["dhcp4"] ??= false;
                vlans[string.Create(CultureInfo.InvariantCulture, $"{key}.{vlan}")] = target = new JsonObject { ["id"] = vlan, ["link"] = key };
            }

            target["dhcp4"] = item.Dhcp;
            target["dhcp6"] = item.Dhcp && !options.DisableIpv6;
            List(target, "addresses", item.Addresses);
            if (Clean(item.Gateways) is { Count: > 0 } gateways)
            {
                target["routes"] = new JsonArray([.. gateways.Select(g => new JsonObject { ["to"] = LinuxNetworkAddress.IsIpv6(g) ? "::/0" : "0.0.0.0/0", ["via"] = g })]);
            }

            var names = new JsonObject();
            List(names, "addresses", item.DnsServers.Count > 0 ? item.DnsServers : options.DnsServers);
            List(names, "search", item.SearchDomains.Count > 0 ? item.SearchDomains : options.SearchDomains);
            if (names.Count > 0)
            {
                target["nameservers"] = names;
            }

            if (item.Mtu is { } mtu)
            {
                target["mtu"] = mtu;
            }
        }

        if (ethernets.Count == 0)
        {
            return null;
        }

        var network = new JsonObject { ["version"] = 2, ["ethernets"] = ethernets };
        if (vlans.Count > 0)
        {
            network["vlans"] = vlans;
        }

        return network;
    }

    private static void Commands(JsonObject root, LinuxAnswers answers)
    {
        var before = answers.Install.CommandsBefore.Where(c => !string.IsNullOrWhiteSpace(c)).ToList();
        if (AutoinstallStorage.NeedsFirmware(answers))
        {
            before.Add(AutoinstallStorage.FirmwareCommand);
        }

        if (AutoinstallStorage.NeedsHelper(answers.Storage))
        {
            before.Add(Helper("/autoinstall.yaml"));
        }

        List(root, "early-commands", before);

        // Le lanceur est absent d'un support sans étape à finir ; un échec y est noté sans arrêter l'installation.
        List<string> after = [LinuxInstallPayload.Command(Cdrom, answers)];
        if (AutoinstallStorage.BootDevice(answers) is { } device)
        {
            after.Add($"[ -d /sys/firmware/efi ] || curtin in-target -- grub-install {LinuxShell.Quote(device)}");
        }

        if (answers.Storage is { IsAsked: false, IsRedundant: true })
        {
            after.Add(Helper("--mirror /autoinstall.yaml"));
        }

        if (answers.Storage.Volumes.Any(v => v.FileSystem == "zfs"))
        {
            after.Add(AutoinstallStorage.ZfsListCommand);
        }

        // Sans étape de NTLike, rien ne remettrait le fuseau et le clavier que l'installeur ne connaît pas.
        if (answers is { IsAlone: true, Options.Identity.TimeZone: { Length: > 0 } zone } && Zone(answers) is null)
        {
            after.Add($"for z in {string.Join(' ', LinuxTimeZoneNames.NamesOf(zone).Select(LinuxShell.Quote))}; do [ -e \"/target/usr/share/zoneinfo/$z\" ] || continue; "
                + "ln -sfn \"/usr/share/zoneinfo/$z\" /target/etc/localtime; echo \"$z\" >/target/etc/timezone; break; done");
        }

        var typed = answers.Options.Identity;
        if (answers.IsAlone && typed.KeyboardLayout is { Length: > 0 } layout
            && (LinuxKeyboardNames.ForInstaller(layout, typed.KeyboardVariant) is not { } known || known.Layout != layout || known.Variant.Trim(',') != (typed.KeyboardVariant ?? string.Empty).Trim(',')))
        {
            after.Add($"[ ! -f /target/etc/default/keyboard ] || sed -i -e {LinuxShell.Quote($"s/^XKBLAYOUT=.*/XKBLAYOUT=\"{layout}\"/")} -e {LinuxShell.Quote($"s/^XKBVARIANT=.*/XKBVARIANT=\"{typed.KeyboardVariant}\"/")} /target/etc/default/keyboard");
        }

        after.AddRange(answers.Install.CommandsAfter);
        if (answers.Install.End == LinuxInstallEnd.Wait)
        {
            after.Add("openvt -s -w -- sh -c 'echo \"Installation terminée : appuyez sur Entrée.\"; read -r _' || true");
        }

        List(root, "late-commands", after);

        // Un fichier donné seul porte le programme : l'image n'a rien de NTLike.
        string Helper(string arguments) => answers.IsAlone ? $"python3 - {arguments} <<'NTLIKE'\n{LinuxShell.Template("install/storage.py")}\nNTLIKE" : $"python3 {Cdrom}/storage.py {arguments}";
    }

    private static void Text(JsonObject target, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            target[key] = value.Trim();
        }
    }

    private static void List(JsonObject target, string key, IEnumerable<string> values)
    {
        if (Clean(values) is { Count: > 0 } list)
        {
            target[key] = new JsonArray([.. list.Select(v => JsonValue.Create(v))]);
        }
    }

    private static List<string> Clean(IEnumerable<string> values) => values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).ToList();
}
