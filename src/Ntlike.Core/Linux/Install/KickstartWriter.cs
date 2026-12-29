using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Network;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Registration;

namespace Ntlike.Core.Linux.Install;

/// <summary>Kickstart : Fedora, RHEL et dérivées, depuis RHEL 8 et Fedora 30.</summary>
public sealed partial class KickstartWriter : LinuxAnswerWriter
{
    /// <summary>Lignes qui donnent des paquets à l'installeur.</summary>
    [GeneratedRegex(@"^\s*(rhsm|url|repo|cdrom|nfs|harddrive|hmc|liveimg|ostree\w+|%include)\b", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Packages();

    /// <summary>Nom d'ordinateur d'une installation supplémentaire, laissé aux étapes de NTLike.</summary>
    internal const string HostFile = "/tmp/ntlike-host";

    public override IReadOnlyList<LinuxInstaller> Installers { get; } = [LinuxInstaller.Anaconda];

    public override string Name => "kickstart";

    public override string Extension => ".ks";

    public override string Write(LinuxAnswers answers)
    {
        ArgumentNullException.ThrowIfNull(answers);
        var text = new KickstartText();
        Region(text, answers);
        Accounts(text, answers);
        Network(text, answers);
        LinuxRegistrationAnswers.AddTo(text, answers);
        Source(text, answers);
        text.Title("Disques");
        if (!answers.Storage.IsAsked)
        {
            text.Line("%include " + KickstartStorage.IncludeFile);
        }

        text.Title("Fin");
        text.Line("firstboot", answers.Install.Oem ? "--enable" : "--disable");
        if (answers.Install.End != LinuxInstallEnd.Wait)
        {
            text.Line(answers.Install.End == LinuxInstallEnd.ShutDown ? "poweroff" : "reboot", "--eject");
        }

        Packages(text, answers);
        Scripts(text, answers);
        text.Raw(answers.Install.Extra);
        return text.ToString();
    }

    public override void AddTo(LinuxMediaContent content, LinuxAnswers answers, LinuxFile file)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(answers);
        ArgumentNullException.ThrowIfNull(file);
        var path = $"{LinuxMedia.PayloadFolder}/{answers.Id}{Extension}";
        content.Files.Add(Place(file, path));
        List<string> parameters = [$"inst.ks=hd:LABEL={MediaLabel.Escape(MediaLabel.Of(answers.Image, answers.Options))}:/{path}"];
        if (answers.Proxy is { } proxy)
        {
            parameters.Add("inst.proxy=" + proxy);
        }

        if (answers.Storage.IsEncrypted || LinuxRegistrationAnswers.AreNeeded(answers.Image, answers.Options, answers.Install))
        {
            // Sans cela, la phrase de passe du disque ou la clé de l'abonnement resterait dans /root/original-ks.cfg.
            parameters.Add("inst.nosave=all_ks");
        }

        if (Waits(answers))
        {
            parameters.Add("inst.pauseatsummary");
        }

        content.Entries.Add(new LinuxBootEntry(answers.Id, answers.Title)
        {
            Parameters = parameters,
            Without = ["inst.ks=*", "ks=*", "rd.live.check"],
            IsDefault = answers is { IsMain: true, Install.Unattended: true },
        });
    }

    public override void Check(LinuxCheckContext context, LinuxInstallOptions install)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(install);
        var names = FileSystems(install).ToList();
        if (names.FirstOrDefault(n => n is "zfs" or "jfs") is { } unknown)
        {
            context.Error("NTL-LINS-140", "linux.install.fileSystem", $"L'installeur de Fedora et de Red Hat ne sait pas créer de volume {unknown}.");
        }

        if (names.Contains("f2fs") && context.Image is { Distribution: not (null or "fedora") })
        {
            context.Warn("NTL-LINS-141", "linux.install.fileSystem", "F2FS absent du noyau de cette distribution : l'installation s'arrêtera.");
        }

        if (names.Contains("btrfs") && context.Image is { Distribution: not (null or "fedora") } image && !(image.Distribution == "almalinux" && Major(image) >= 10))
        {
            context.Warn("NTL-LINS-141", "linux.install.fileSystem", "Btrfs absent du noyau de cette distribution : l'installation s'arrêtera.", "Red Hat Enterprise Linux et Rocky Linux l'ont retiré ; AlmaLinux le reprend depuis la version 10.");
        }

        if (LinuxStorage.Of(install, LinuxInstaller.Anaconda, context.Image?.Distribution).Unreadable is { } start)
        {
            context.Warn("NTL-LINS-144", start.Kind == LinuxVolumeKind.Boot ? "linux.install.partitions" : "linux.install.bootMegabytes", $"Le chargeur de démarrage ne lira pas « {start.Mount} » : l'installation s'arrêtera.", "Il faut une partition /boot en ext4 ou en xfs.");
        }

        if (install is { Layout: LinuxDiskLayout.Custom } && install.Partitions.Any(p => p.Keep && p.Mount?.Trim() == "/"))
        {
            context.Warn("NTL-LINS-146", "linux.install.partitions", "« / » gardée : l'installeur de Fedora et de Red Hat refuse une racine qui n'est pas vide.");
        }

        if (install.Offline != true && string.IsNullOrWhiteSpace(install.Mirror) && context.Image is { Distribution: "rhel" } red && !HasRepository(red) && !Packages().IsMatch(install.Extra ?? string.Empty)
            && !LinuxRegistrationAnswers.AreNeeded(red, context.Options, install))
        {
            context.Warn(
                "NTL-LINS-145", "linux.install.mirror", "Cette image ne porte aucun paquet : Red Hat les donne après un enregistrement.",
                "Donnez un miroir, l'ISO DVD, ou « rhsm --organization=… --activation-key=… » dans les lignes ajoutées.");
        }

        if (install.Offline == true && context.Image is { } media && !HasRepository(media))
        {
            context.Warn("NTL-LINS-142", "linux.install.offline", "Cette image ne porte aucun paquet : l'installation a besoin du réseau.");
        }

        AgamaWriter.CheckPlace(context, install);
        if (install.ThirdParty)
        {
            context.Warn("NTL-LINS-143", "linux.install.thirdParty", "L'installeur de Fedora et de Red Hat n'a ni pilotes propriétaires ni codecs.", "Ajoutez le dépôt RPM Fusion et les paquets voulus dans le preset.");
        }
    }

    public override bool Recognizes(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Split('\n').Any(l => l.StartsWith("%packages", StringComparison.Ordinal) || l.StartsWith("%post", StringComparison.Ordinal) || l.StartsWith("%pre", StringComparison.Ordinal));
    }

    public override IReadOnlyList<LinuxAnswerProblem> Validate(string text, LinuxImageInfo? image = null) => KickstartValidator.Validate(text, image);

    /// <summary>L'installeur montre son résumé et attend : accord demandé, ou écran gardé.</summary>
    internal static bool Waits(LinuxAnswers answers) => !answers.Install.Unattended || answers.Questions.Count > 0;

    /// <summary>Le support porte des paquets, et pas seulement l'installeur.</summary>
    internal static bool HasRepository(LinuxImageInfo image) => image.Edition is not ("boot" or "netinst") && (image.Texts.Count == 0
        || image.Texts.Any(t => t.Key.EndsWith("treeinfo", StringComparison.OrdinalIgnoreCase) && t.Value.Contains("repository", StringComparison.Ordinal)));

    /// <summary>Version au sens de RHEL, pour choisir la forme d'une commande : 8, 9 ou 10 ; Fedora 32 et suivantes suivent RHEL 9, 40 et suivantes RHEL 10.</summary>
    internal static int Generation(LinuxImageInfo image) => image.Distribution == "fedora" ? Major(image) switch { < 33 => 8, < 40 => 9, _ => 10 } : Math.Clamp(Major(image), 7, 10);

    private static int Major(LinuxImageInfo image) => PreseedWriter.Major(image);

    private static void Region(KickstartText text, LinuxAnswers answers)
    {
        var identity = answers.Options.Identity;
        text.Title("Langue, clavier, heure");
        var locales = identity.Locales.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim()).ToList();
        text.Line("lang", Or(identity.Language, "en_US.UTF-8"), locales.Count > 0 ? "--addsupport=" + string.Join(',', locales) : null);
        var layout = Or(identity.KeyboardLayout, "us");
        if (!string.IsNullOrWhiteSpace(identity.KeyboardVariant))
        {
            layout = $"{layout} ({identity.KeyboardVariant.Trim()})";
        }

        text.Line("keyboard", KickstartText.Option("xlayouts", layout), KickstartText.Option("switch", identity.KeyboardOptions?.Split(',').Select(o => o.Trim()).FirstOrDefault(o => o.StartsWith("grp:", StringComparison.Ordinal))));
        var servers = identity.TimeServers.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();
        var isOld = Generation(answers.Image) == 8;
        text.Line("timezone", Or(identity.TimeZone, "Etc/UTC"), "--utc", isOld && servers.Count > 0 ? "--ntpservers=" + string.Join(',', servers) : null);
        foreach (var server in isOld ? [] : servers)
        {
            text.Line("timesource", "--ntp-server=" + server);
        }
    }

    private static void Accounts(KickstartText text, LinuxAnswers answers)
    {
        text.Title("Comptes");
        text.Line("rootpw", answers.RootHash() is { } root && answers.Options.Identity.LockRoot != true ? "--iscrypted " + KickstartText.Quote(root) : "--lock");
        if (answers.Account is not { } account)
        {
            return;
        }

        var groups = account.Groups.Where(g => !string.IsNullOrWhiteSpace(g)).Select(g => g.Trim()).Concat(account.Administrator ? ["wheel"] : []).Distinct(StringComparer.Ordinal);
        text.Line(
            "user", KickstartText.Option("name", account.Name), KickstartText.Option("gecos", account.FullName?.Replace(':', ' ')),
            answers.AccountHash() is { } hash ? "--iscrypted --password=" + KickstartText.Quote(hash) : "--lock",
            KickstartText.Option("groups", string.Join(',', groups)), account.Uid is { } uid ? string.Create(CultureInfo.InvariantCulture, $"--uid={uid}") : null,
            KickstartText.Option("shell", account.Shell), KickstartText.Option("homedir", account.Home));
    }

    private static void Network(KickstartText text, LinuxAnswers answers)
    {
        var options = answers.Options.Network;
        text.Title("Réseau");
        if (answers.HostName is { } name)
        {
            text.Line("network", "--hostname=" + name);
        }

        // Une carte désignée par un motif garde DHCP pendant l'installation ; les étapes de NTLike la règlent ensuite.
        foreach (var link in options.Interfaces.Where(i => i.Match.Trim() is { Length: > 0 } m && !m.Contains('*', StringComparison.Ordinal)))
        {
            var addresses = Values(link.Addresses);
            var (v4, v6) = (addresses.FirstOrDefault(a => !LinuxNetworkAddress.IsIpv6(a)), addresses.FirstOrDefault(LinuxNetworkAddress.IsIpv6));
            var gateways = Values(link.Gateways);
            var parts = new List<string?> { "network", KickstartText.Option("device", LinuxAnswers.Mac(link.Match) ?? link.Match) };
            if (link.Dhcp || v4 is not null)
            {
                parts.Add(link.Dhcp ? "--bootproto=dhcp" : "--bootproto=static");
            }
            else
            {
                parts.Add("--noipv4");
            }

            if (v4 is not null && !link.Dhcp)
            {
                parts.AddRange(["--ip=" + v4.Split('/')[0], "--netmask=" + PreseedWriter.Mask(v4), KickstartText.Option("gateway", gateways.FirstOrDefault(g => !LinuxNetworkAddress.IsIpv6(g)))]);
            }

            parts.AddRange(options.DisableIpv6 ? ["--noipv6"] : [KickstartText.Option("ipv6", v6), KickstartText.Option("ipv6gateway", gateways.FirstOrDefault(LinuxNetworkAddress.IsIpv6))]);
            parts.Add(KickstartText.Option("nameserver", string.Join(',', Values(link.DnsServers.Count > 0 ? link.DnsServers : options.DnsServers))));
            parts.AddRange([Number("mtu", link.Mtu), Number("vlanid", link.Vlan), "--activate"]);
            text.Line(parts);
        }
    }

    private static void Source(KickstartText text, LinuxAnswers answers)
    {
        var (install, image) = (answers.Install, answers.Image);
        if (install.Offline == true)
        {
            return;
        }

        var proxy = KickstartText.Option("proxy", answers.Proxy);
        if (!string.IsNullOrWhiteSpace(install.Mirror))
        {
            text.Title("Paquets");
            text.Line("url", KickstartText.Option("url", install.Mirror), proxy);
        }
        else if (answers.Mirror is not null)
        {
            // Racine d'un miroir de la distribution : les mêmes dossiers que chez elle.
            text.Title("Paquets");
            foreach (var (name, url) in RpmMediaPool.Repositories(image, answers.Options).Where(r => r.Kind == "baseurl").Select(r => (r.Name, Address(r.Address))))
            {
                text.Line(name is "fedora" or "BaseOS" ? "url" : $"repo --name=ntlike-{name}", KickstartText.Option(name is "fedora" or "BaseOS" ? "url" : "baseurl", url), proxy);
            }
        }
        else if (install.Offline == false && HasRepository(image) && RpmMediaPool.Repositories(image, new LinuxOptions()).ToList() is { Count: > 0 } known)
        {
            // Les dépôts publics de la distribution s'ajoutent à celui du support.
            text.Title("Paquets");
            foreach (var (name, kind, address) in known)
            {
                text.Line($"repo --name=ntlike-{name}", KickstartText.Option(kind, Address(address)), proxy);
            }
        }
        else if (install.Updates == true && image.Distribution == "fedora")
        {
            text.Title("Paquets");
            text.Line("repo --name=updates", proxy);
        }

        // L'installeur lit cette adresse avant de connaître les variables de dnf.
        string Address(string address) => address.Replace("$releasever", PreseedWriter.Major(image).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("$basearch", RpmMediaPool.Architecture(image), StringComparison.Ordinal);
    }

    private static void Packages(KickstartText text, LinuxAnswers answers)
    {
        var isOld = Generation(answers.Image) == 8;
        List<string> lines = [.. Selections(answers.Install.Variant)];
        if (answers.Content.InstalledKernel is { Length: > 0 } kernel)
        {
            lines.Add(kernel);
        }

        if (answers.Install.Oem)
        {
            lines.Add("initial-setup");
        }

        text.Section(
            "packages" + (string.IsNullOrWhiteSpace(answers.Install.Variant) ? " --default" : string.Empty)
            + (answers.Options.Packages.Recommended == false ? isOld ? " --excludeWeakdeps" : " --exclude-weakdeps" : string.Empty),
            string.Join('\n', lines));
    }

    /// <summary>Ce que choisit la variante : « @core » pour l'installation minimale, ou à défaut.</summary>
    internal static IEnumerable<string> Selections(string? variant) => variant?.Trim() is null or "" or "minimal"
        ? ["@core"]
        : variant.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(Selection);

    /// <summary>« @^… » pour un environnement, « @… » pour un groupe, « -… » pour un retrait.</summary>
    private static string Selection(string name) => name[0] is '@' or '-' ? name
        : name.EndsWith("-environment", StringComparison.Ordinal) ? "@^" + name : "@" + name;

    private static void Scripts(KickstartText text, LinuxAnswers answers)
    {
        var before = Lines(answers.Install.CommandsBefore);
        var host = answers.OwnHostName is { } name ? $"echo {LinuxShell.Quote(name)} >{HostFile}\n" : string.Empty;
        var storage = answers.Storage.IsAsked ? string.Empty : KickstartStorage.Script(answers, answers.Passphrase(), Waits(answers));
        if (before.Length + host.Length + storage.Length > 0)
        {
            text.Section("pre --interpreter=/bin/bash --log=/tmp/ntlike-pre.log", before + host + storage);
        }

        if (answers.AccountScript() is { } account)
        {
            text.Section("post --interpreter=/bin/bash", account);
        }

        if (LinuxBootScripts.For(answers) is { } boot)
        {
            text.Section("post --interpreter=/bin/bash --log=/var/log/ntlike-boot.log", boot);
        }

        if (answers.Install.Updates == true)
        {
            text.Section("post --log=/var/log/ntlike-updates.log", "dnf -y upgrade || true");
        }

        if (Lines(answers.Install.CommandsAfter) is { Length: > 0 } after)
        {
            text.Section("post --nochroot --interpreter=/bin/bash --log=/mnt/sysimage/var/log/ntlike-after.log", after);
        }
    }

    private static string Lines(IEnumerable<string> commands) => string.Concat(commands.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.ReplaceLineEndings("\n").Trim('\n') + "\n"));

    private static List<string> Values(IEnumerable<string> values) => values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).ToList();

    private static string? Number(string name, int? value) => value is null ? null : string.Create(CultureInfo.InvariantCulture, $"--{name}={value}");

    private static string Or(string? value, string other) => string.IsNullOrWhiteSpace(value) ? other : value.Trim();
}
