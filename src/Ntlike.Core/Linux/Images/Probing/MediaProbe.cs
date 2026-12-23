using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Images.FileSystems;
using Ntlike.Core.PostSetup.Embedding;

namespace Ntlike.Core.Linux.Images.Probing;

/// <summary>Reconnaît un support d'installation d'après ses fichiers, famille par famille.</summary>
internal static partial class MediaProbe
{
    private const string NoLanguage = "no-languages";

    /// <summary>Image reconnue, ou null.</summary>
    public static LinuxImageInfo? Read(ImageMedia media)
    {
        var info = ReadCasper(media) ?? ReadDebianLive(media) ?? ReadProxmox(media) ?? ReadDebianInstaller(media) ?? ReadArch(media)
            ?? ReadSuse(media) ?? ReadLiveOs(media) ?? ReadAnaconda(media);
        return info is null ? null : info with { Label = media.Label, Texts = BootTexts.Read(media), BootFiles = BootTexts.ListBootFiles(media) };
    }

    // ----- Ubuntu et dérivées ----------------------------------------------------------------------------------------------------------

    private static LinuxImageInfo? ReadCasper(ImageMedia media)
    {
        // Pop!_OS ajoute sa version au nom du dossier.
        var folder = media.List(string.Empty).FirstOrDefault(i => i.IsDirectory && i.Name.StartsWith("casper", StringComparison.OrdinalIgnoreCase));
        if (folder is null || ReadLayers(media, folder.Path, ".squashfs", ".erofs") is not { Count: > 0 } layers)
        {
            return null;
        }

        var names = layers.Select(l => l.Name).ToHashSet(StringComparer.Ordinal);
        var disk = DiskInfo.Parse(media.ReadText(".disk/info"));
        var live = LiveLayers(media, folder.Path, names);
        var variants = ReadSources(media.ReadText(folder.Path + "/install-sources.yaml"), names);
        if (variants.Count == 0 && names.Contains("filesystem") && names.Count > 1)
        {
            // Serveur 18.04 et 20.04 : la couche « installer » ne sert qu'à la session live.
            variants = [new LinuxVariant { Id = "filesystem", Name = disk.Name, Layers = ["filesystem"], IsDefault = true }];
        }
        else if (variants.Count == 0 && names.Count > 1)
        {
            // Lubuntu depuis 26.04 : couches sans catalogue ; Calamares installe tout sauf celle de la session live.
            var top = names.Where(n => !IsLiveName(n)).OrderByDescending(n => n.Length).ThenBy(n => n, StringComparer.Ordinal).FirstOrDefault();
            variants = top is null ? [] : [new LinuxVariant { Id = top, Name = disk.Name, Layers = Stack(top, names), IsDefault = true }];
        }

        variants = variants.Select(v => v.Size is null ? v with { Size = ReadSize(media, folder.Path, v.Layers) } : v).ToList();
        var image = disk.Apply(new LinuxImageInfo
        {
            Kind = LinuxImageKind.Casper,
            Family = LinuxFamily.Debian,
            Layers = layers,
            Variants = variants,
            LiveLayers = live,
        });
        image = Complete(media, image, Installed(image));
        var installer = ReadInstaller(media, folder.Path, names, image);
        return image with
        {
            Installer = installer,
            Edition = image.Edition ?? (installer == LinuxInstaller.Subiquity ? "server" : "desktop"),
            Architecture = image.Architecture ?? RootIdentity.Architecture(ReadRelease(media).GetValueOrDefault("Architectures")?.Split(' ')[0]),
        };
    }

    /// <summary>Couches d'un dossier, avec leur format lu dans leur en-tête.</summary>
    private static List<LinuxLayer> ReadLayers(ImageMedia media, string folder, params string[] extensions)
    {
        var layers = new List<LinuxLayer>();
        foreach (var item in media.List(folder))
        {
            var extension = extensions.FirstOrDefault(e => item.Name.EndsWith(e, StringComparison.OrdinalIgnoreCase));
            if (item.IsDirectory || extension is null)
            {
                continue;
            }

            layers.Add(ReadLayer(media, item, item.Name[..^extension.Length]));
        }

        return layers.OrderBy(l => l.Name, StringComparer.Ordinal).ToList();
    }

    private static LinuxLayer ReadLayer(ImageMedia media, MediaItem item, string name)
    {
        using var source = media.Open(item);
        return new LinuxLayer(name, item.Offset, item.Size) { Path = item.Path, Format = LayerOpener.FormatOf(source) };
    }

    /// <summary>Pile d'une couche : <c>a.b.c</c> se pose sur <c>a.b</c>, qui se pose sur <c>a</c>.</summary>
    private static List<string> Stack(string name, HashSet<string> names)
    {
        var stack = new List<string>();
        for (var dot = name.IndexOf('.', StringComparison.Ordinal); dot > 0; dot = name.IndexOf('.', dot + 1))
        {
            if (names.Contains(name[..dot]))
            {
                stack.Add(name[..dot]);
            }
        }

        stack.Add(name);
        return stack;
    }

    private static bool IsLiveName(string name) => name.Split('.').Any(p => p is "live" or "installer");

    /// <summary>Couches de la session live : celle que nomme le menu, sinon la plus haute couche « live » ou « installer ».</summary>
    private static List<string> LiveLayers(ImageMedia media, string folder, HashSet<string> names)
    {
        var menus = string.Join('\n', new[] { "boot/grub/grub.cfg", "isolinux/txt.cfg" }.Select(media.ReadText));
        if (LayerPath().Match(menus) is { Success: true } match && names.Contains(match.Groups[1].Value))
        {
            return Stack(match.Groups[1].Value, names);
        }

        if (names.Contains("filesystem"))
        {
            // casper empile alors tous les fichiers, dans l'ordre alphabétique.
            return names.Order(StringComparer.Ordinal).ToList();
        }

        // Le serveur a une couche par noyau (generic, generic-hwe) : la plus courte est celle du noyau par défaut.
        var top = names.Where(IsLiveName).OrderByDescending(n => n.Count(c => c == '.')).ThenBy(n => n.Length).ThenBy(n => n, StringComparer.Ordinal).FirstOrDefault()
            ?? names.OrderByDescending(n => n.Length).First();
        return Stack(top, names);
    }

    /// <summary>Variantes de <c>install-sources.yaml</c> : une liste, ou une table dont <c>sources</c> est la liste (version 2).</summary>
    private static List<LinuxVariant> ReadSources(string? text, HashSet<string> names)
    {
        var variants = new List<LinuxVariant>();
        if (text is null)
        {
            return variants;
        }

        var root = YamlNode.Parse(text);
        foreach (var source in root.Items.Count > 0 ? root.Items : root["sources"].Items)
        {
            if (source["id"].Text is not { Length: > 0 } id || source["path"].Text is not { Length: > 0 } path)
            {
                continue;
            }

            var layer = path[(path.LastIndexOf('/') + 1)..];
            layer = names.Contains(layer) ? layer : Path.GetFileNameWithoutExtension(layer);
            var languages = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var language in source["preinstalled_langs"].Items.Select(l => l.Text is { Length: > 0 } code ? code : NoLanguage))
            {
                if (names.Contains($"{layer}.{language}"))
                {
                    languages[language] = $"{layer}.{language}";
                }
            }

            variants.Add(new LinuxVariant
            {
                Id = id,
                Name = source["name"]["en"].Text ?? source["name"].Text,
                Description = source["description"]["en"].Text ?? source["description"].Text,
                Layers = names.Contains(layer) ? Stack(layer, names) : [],
                Languages = languages,
                Alternates = source["variations"].Map.Values.Select(v => v["path"].Text).OfType<string>()
                    .Select(p => Path.GetFileNameWithoutExtension(p)).Where(names.Contains).SelectMany(n => Stack(n, names))
                    .Where(n => n != layer).Distinct(StringComparer.Ordinal).ToList(),
                Size = long.TryParse(source["size"].Text, NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : null,
                IsDefault = string.Equals(source["default"].Text, "true", StringComparison.OrdinalIgnoreCase),
            });
        }

        if (variants.Count > 0 && !variants.Any(v => v.IsDefault))
        {
            variants[0] = variants[0] with { IsDefault = true };
        }

        return variants;
    }

    /// <summary>Taille dépliée écrite à côté des couches.</summary>
    private static long? ReadSize(ImageMedia media, string folder, IReadOnlyList<string> layers)
    {
        long total = 0;
        foreach (var layer in layers)
        {
            if (!long.TryParse(media.ReadText($"{folder}/{layer}.size")?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var size))
            {
                return null;
            }

            total += size;
        }

        return total > 0 ? total : null;
    }

    /// <summary>Programme d'installation, reconnu à ses paquets dans les manifestes de la session live, sinon dans le système.</summary>
    private static LinuxInstaller ReadInstaller(ImageMedia media, string folder, HashSet<string> names, LinuxImageInfo image)
    {
        var manifests = media.List(folder).Where(i => i.Name.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase)).ToList();
        var packages = new HashSet<string>(StringComparer.Ordinal);
        foreach (var manifest in manifests.Where(m => image.LiveLayers.Contains(m.Name[..^9])).DefaultIfEmpty(manifests.FirstOrDefault()))
        {
            // Une ligne ôtée d'une couche commence par « - », une ligne ajoutée parfois par « + ».
            packages.UnionWith((manifest is null ? null : media.ReadText(manifest) ?? string.Empty)?.Split('\n').Where(l => !l.StartsWith('-')).Select(l => l.TrimStart('+').Split('\t', ' ')[0]) ?? []);
        }

        if (Known(packages) is { } known)
        {
            return known;
        }

        if (names.Any(n => n.Split('.').Contains("installer")) || image.Name?.Contains("Server", StringComparison.OrdinalIgnoreCase) == true)
        {
            return LinuxInstaller.Subiquity;
        }

        return ReadRoot(media, image, image.LiveLayers, root => Known(PackageNames(root)), null) ?? LinuxInstaller.None;

        static LinuxInstaller? Known(IReadOnlySet<string> packages) =>
            packages.Contains("snap:ubuntu-desktop-bootstrap") || packages.Contains("snap:ubuntu-desktop-installer") ? LinuxInstaller.DesktopProvision
            : packages.Contains("snap:subiquity") ? LinuxInstaller.Subiquity
            : packages.Contains("calamares") ? LinuxInstaller.Calamares
            : packages.Contains("ubiquity") ? LinuxInstaller.Ubiquity
            : null;
    }

    private static HashSet<string> PackageNames(ILinuxRoot root) =>
        root.ReadText("/var/lib/dpkg/status")?.Split('\n').Where(l => l.StartsWith("Package: ", StringComparison.Ordinal)).Select(l => l[9..].Trim()).ToHashSet(StringComparer.Ordinal) ?? [];

    // ----- Debian et dérivées ----------------------------------------------------------------------------------------------------------

    private static LinuxImageInfo? ReadDebianLive(ImageMedia media)
    {
        if (ReadLayers(media, "live", ".squashfs") is not { Count: > 0 } layers)
        {
            return null;
        }

        var names = layers.Select(l => l.Name).ToList();
        var image = DiskInfo.Parse(media.ReadText(".disk/info")).Apply(new LinuxImageInfo { Kind = LinuxImageKind.DebianLive, Family = LinuxFamily.Debian, Layers = layers, LiveLayers = names });
        if (names.Contains("filesystem") && names.Count > 1)
        {
            // live-boot empile tout, mais l'installeur ne copie que filesystem.squashfs.
            image = image with { Variants = [new LinuxVariant { Id = "filesystem", Name = image.Name, Layers = ["filesystem"], IsDefault = true }] };
        }

        image = Complete(media, image, Installed(image));
        var packages = media.ReadText("live/filesystem.packages")?.Split('\n').Select(l => l.Split('\t', ' ')[0]).ToHashSet(StringComparer.Ordinal)
            ?? ReadRoot(media, image, image.LiveLayers, PackageNames, []);
        return image with
        {
            Edition = image.Edition ?? "live",
            Installer = packages.Contains("calamares") ? LinuxInstaller.Calamares
                : media.HasFolder("install") || media.List(string.Empty).Any(i => i.IsDirectory && i.Name.StartsWith("install.", StringComparison.OrdinalIgnoreCase)) ? LinuxInstaller.DebianInstaller
                : LinuxInstaller.None,
        };
    }

    /// <summary>Proxmox VE, Backup Server et Mail Gateway : installeur propre, système en paquets.</summary>
    private static LinuxImageInfo? ReadProxmox(ImageMedia media)
    {
        if (!media.HasFolder("proxmox") || media.ReadText(".cd-info") is not { } text)
        {
            return null;
        }

        var values = KeyValues.Read(text);
        var version = string.Join('-', new[] { values.GetValueOrDefault("RELEASE"), values.GetValueOrDefault("ISORELEASE") }.Where(v => !string.IsNullOrEmpty(v)));
        return new LinuxImageInfo
        {
            Kind = LinuxImageKind.DebianInstaller,
            Family = LinuxFamily.Debian,
            Distribution = "debian",
            Edition = values.GetValueOrDefault("PRODUCT"),
            Name = $"{values.GetValueOrDefault("PRODUCTLONG") ?? "Proxmox"} {version}".Trim(),
            Version = version.Length > 0 ? version : null,
            Architecture = "amd64",
        };
    }

    private static LinuxImageInfo? ReadDebianInstaller(ImageMedia media)
    {
        var folder = media.List(string.Empty).FirstOrDefault(i => i.IsDirectory && InstallFolder().IsMatch(i.Name) && (media.HasFile(i.Path + "/initrd.gz") || media.HasFile(i.Path + "/gtk/initrd.gz") || media.HasFolder(i.Path + "/netboot")));
        var mini = media.ReadText(".disk/mini-info") ?? (media.HasFile("linux") && media.HasFile("initrd.gz") ? string.Empty : null);
        if (folder is null && mini is null && !(media.HasFile("boot/root.bin") && media.HasFolder("dists")))
        {
            return null;
        }

        var disk = DiskInfo.Parse(media.ReadText(".disk/info") ?? mini);
        var image = disk.Apply(new LinuxImageInfo { Kind = LinuxImageKind.DebianInstaller, Family = LinuxFamily.Debian, Installer = LinuxInstaller.DebianInstaller });
        image = Complete(media, image, null);
        var architecture = image.Architecture ?? (folder?.Name.Split('.') is [_, var suffix]
            ? suffix.ToLowerInvariant() switch { "amd" => "amd64", "386" => "i386", "a64" => "arm64", "ahf" => "armhf", var other => other }
            : RootIdentity.Architecture(ReadRelease(media).GetValueOrDefault("Architectures")?.Split(' ').FirstOrDefault(a => a != "all")));
        return image with
        {
            Architecture = architecture,
            Edition = image.Edition ?? (folder is null || !media.HasFolder("pool") ? "netboot" : (media.ReadText(".disk/cd_type") ?? string.Empty).Trim().Split('/')[0] switch
            {
                "not_complete" => "netinst",
                "dvd" => "dvd",
                "bluray" or "dlbluray" => "bluray",
                _ => "cd",
            }),
        };
    }

    /// <summary>Indications du dépôt d'un support Debian.</summary>
    private static IReadOnlyDictionary<string, string> ReadRelease(ImageMedia media)
    {
        foreach (var suite in media.List("dists").Where(d => d.IsDirectory))
        {
            if (media.ReadText(suite.Path + "/Release") is { } text)
            {
                return KeyValues.Read(text, ':');
            }
        }

        return new Dictionary<string, string>();
    }

    // ----- Arch Linux ------------------------------------------------------------------------------------------------------------------

    private static LinuxImageInfo? ReadArch(ImageMedia media)
    {
        // Le dossier porte le nom de la distribution (« arch »), réglé par install_dir d'archiso.
        foreach (var folder in media.List(string.Empty).Where(i => i.IsDirectory))
        {
            foreach (var architecture in media.List(folder.Path).Where(i => i.IsDirectory))
            {
                var file = new[] { "airootfs.sfs", "airootfs.erofs" }.Select(n => media.Find($"{architecture.Path}/{n}")).FirstOrDefault(f => f is not null);
                if (file is null)
                {
                    continue;
                }

                var date = media.ReadText(folder.Path + "/version")?.Trim();
                var image = new LinuxImageInfo
                {
                    Kind = LinuxImageKind.Archiso,
                    Family = LinuxFamily.Arch,
                    Architecture = RootIdentity.Architecture(architecture.Name),
                    Version = date is { Length: > 0 } ? date : null,
                    Date = date is { Length: 10 } && date.Replace(".", string.Empty, StringComparison.Ordinal) is { Length: 8 } digits ? digits : null,
                    Layers = [ReadLayer(media, file, "airootfs")],
                    LiveLayers = ["airootfs"],
                };
                image = Complete(media, image, image.Layers.Select(l => l.Name));
                var packages = media.ReadText($"{folder.Path}/pkglist.{architecture.Name}.txt");
                return image with
                {
                    Edition = image.Edition ?? "live",
                    Installer = packages is null || packages.Contains("archinstall", StringComparison.Ordinal) ? LinuxInstaller.Archinstall
                        : packages.Contains("calamares", StringComparison.Ordinal) ? LinuxInstaller.Calamares
                        : LinuxInstaller.None,
                };
            }
        }

        return null;
    }

    // ----- openSUSE et SLES ------------------------------------------------------------------------------------------------------------

    private static LinuxImageInfo? ReadSuse(ImageMedia media)
    {
        var architecture = media.List("boot").FirstOrDefault(i => i.IsDirectory && (media.HasFolder(i.Path + "/loader") || media.HasFile(i.Path + "/linux")) && RootIdentity.Architecture(i.Name) is not null);
        if (architecture is null)
        {
            return null;
        }

        var label = media.Label ?? string.Empty;
        // Agama 26 range le système de l'installeur sous « boot/x86_64/ ».
        var live = new[] { "LiveOS/squashfs.img", architecture.Path + "/LiveOS/squashfs.img" }.Select(media.Find).FirstOrDefault(i => i is { IsDirectory: false });
        if (live is null && !media.HasFolder("media.1") && !media.HasFile(architecture.Path + "/root"))
        {
            return null;
        }

        var image = new LinuxImageInfo { Kind = LinuxImageKind.SuseInstaller, Family = LinuxFamily.Suse, Architecture = RootIdentity.Architecture(architecture.Name) };
        if (live is not null)
        {
            // Le même support sert à l'installeur Agama et aux sessions live.
            var layer = ReadLayer(media, live, "squashfs");
            image = image with { Layers = [layer], LiveLayers = [layer.Name] };
            var agama = ReadRoot(media, image, image.LiveLayers, root => new[] { "/usr/bin/agama", "/usr/bin/agama-web-server", "/usr/share/agama" }.Any(p => root.Find(p) is not null) ? "agama" : "live", null);
            if (agama == "live" || agama is null && label.Contains("live", StringComparison.OrdinalIgnoreCase))
            {
                return Complete(media, image with { Kind = LinuxImageKind.LiveOs, Edition = "live" }, image.LiveLayers);
            }

            image = Complete(media, image, image.LiveLayers);
            return Name(image with { Layers = [], LiveLayers = [], InstallerPath = live.Path, Installer = LinuxInstaller.Agama, Edition = media.HasFolder("install") ? "offline" : "online" });
        }

        // media.1/media : éditeur, puis « openSUSE-Leap-15.6-x86_64-Build710.3 ».
        var lines = (media.ReadText("media.1/media") ?? string.Empty).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var build = lines.FirstOrDefault(l => SuseBuild().IsMatch(l) || SuseSnapshot().IsMatch(l)) ?? label;
        return Name(image with
        {
            Installer = LinuxInstaller.Yast,
            Edition = label.Contains("NET", StringComparison.Ordinal) || !media.List(string.Empty).Any(i => i.IsDirectory && (i.Name is "noarch" || i.Name.StartsWith("Module-", StringComparison.Ordinal) || i.Name.StartsWith("Product-", StringComparison.Ordinal)))
                ? "netinst" : "dvd",
        }, build);

        LinuxImageInfo Name(LinuxImageInfo image, string? build = null)
        {
            var match = SuseBuild().Match(build ?? label);
            var version = image.Version ?? (match.Success ? match.Groups["version"].Value : null);
            if (!match.Success && SuseSnapshot().Match(build ?? label) is { Success: true } snapshot)
            {
                (match, version) = (snapshot, version ?? snapshot.Groups["version"].Value);
            }

            var product = match.Groups["name"].Value.Replace('-', ' ').Trim();
            var distribution = image.Distribution
                ?? (label + build).ToLowerInvariant() switch
                {
                    var t when t.Contains("tumbleweed", StringComparison.Ordinal) => "opensuse-tumbleweed",
                    var t when t.Contains("leap", StringComparison.Ordinal) => "opensuse-leap",
                    var t when t.Contains("sle", StringComparison.Ordinal) => "sles",
                    _ => "opensuse",
                };
            return image with
            {
                Distribution = distribution,
                Version = version,
                Name = image.Name ?? (product.Length > 0 ? distribution == "opensuse-tumbleweed" ? product : $"{product} {version}" : label.Length > 0 ? label : null),
            };
        }
    }

    // ----- Fedora, RHEL et dérivées ----------------------------------------------------------------------------------------------------

    private static LinuxImageInfo? ReadLiveOs(ImageMedia media)
    {
        // Un support Anaconda ancien peut avoir ce dossier : images/install.img l'emporte.
        if (media.HasFile("images/install.img") || media.Find("LiveOS/squashfs.img") is not { IsDirectory: false } file)
        {
            return null;
        }

        var label = media.Label ?? string.Empty;
        var image = new LinuxImageInfo
        {
            Kind = LinuxImageKind.LiveOs,
            Family = LinuxFamily.RedHat,
            Layers = [ReadLayer(media, file, "squashfs")],
            LiveLayers = ["squashfs"],
            Architecture = LabelArchitecture().Match(label) is { Success: true } match ? RootIdentity.Architecture(match.Value) : null,
        };
        image = Complete(media, image, image.LiveLayers);
        var installer = ReadRoot(media, image, image.LiveLayers, root =>
            root.Find("/usr/bin/calamares") is not null ? LinuxInstaller.Calamares
            : new[] { "/usr/sbin/anaconda", "/usr/bin/liveinst", "/usr/sbin/liveinst" }.Any(p => root.Find(p) is not null) ? LinuxInstaller.Anaconda
            : LinuxInstaller.None, LinuxInstaller.Anaconda);
        return image with
        {
            Name = image.Name ?? (label.Length > 0 ? label : null),
            Edition = image.Edition ?? "live",
            Installer = installer,
        };
    }

    private static LinuxImageInfo? ReadAnaconda(ImageMedia media)
    {
        var tree = KeyValues.Read(media.ReadText(".treeinfo") ?? media.ReadText("treeinfo"));
        if (!media.HasFile("images/install.img") && !tree.ContainsKey("general.arch"))
        {
            return null;
        }

        // .discinfo : date en secondes, nom, architecture.
        var disc = (media.ReadText(".discinfo") ?? string.Empty).Split('\n', StringSplitOptions.TrimEntries);
        var label = media.Label ?? string.Empty;
        var version = Value("release.version", "general.version") ?? AnacondaLabel().Match(label) switch { { Success: true } m => m.Groups[2].Value.Replace('-', '.'), _ => null };
        var product = Value("release.name", "general.family") ?? AnacondaLabel().Match(label) switch { { Success: true } m => m.Groups[1].Value.Replace('-', ' '), _ => null };
        if (tree.Count == 0 && disc.ElementAtOrDefault(1) is { } title && title.Any(char.IsLetter))
        {
            product = title;
            version ??= title.Split(' ') is [.., var last] && char.IsAsciiDigit(last[0]) ? last : null;
        }

        product = product == "RHEL" ? "Red Hat Enterprise Linux" : product;
        var name = product is null ? disc.ElementAtOrDefault(1) ?? label : version is null || product.EndsWith(version, StringComparison.Ordinal) ? product : $"{product} {version}";
        var variant = Value("general.variant", "general.variants")?.ToLowerInvariant();
        var hasPackages = media.HasFolder("BaseOS") || media.HasFolder("Packages") || variant is { Length: > 0 } && media.HasFolder($"{Value("general.variant")}/Packages");
        var distribution = name.ToLowerInvariant() switch
        {
            var n when n.StartsWith("fedora", StringComparison.Ordinal) => "fedora",
            var n when n.StartsWith("alma", StringComparison.Ordinal) => "almalinux",
            var n when n.StartsWith("rocky", StringComparison.Ordinal) => "rocky",
            var n when n.StartsWith("centos", StringComparison.Ordinal) => "centos",
            var n when n.StartsWith("oracle", StringComparison.Ordinal) || n.StartsWith("ol-", StringComparison.Ordinal) => "ol",
            var n when n.StartsWith("red hat", StringComparison.Ordinal) || n.StartsWith("rhel", StringComparison.Ordinal) => "rhel",
            var n => n.Split(' ')[0],
        };
        return new LinuxImageInfo
        {
            Kind = LinuxImageKind.Anaconda,
            Family = LinuxFamily.RedHat,
            Distribution = distribution.Length > 0 ? distribution : null,
            Name = name.Length > 0 ? name : null,
            Version = version,
            Edition = distribution == "fedora" && variant is { Length: > 0 } ? variant : hasPackages ? "dvd" : "boot",
            Architecture = RootIdentity.Architecture(Value("general.arch", "tree.arch") ?? disc.ElementAtOrDefault(2)),
            Date = double.TryParse(disc[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds is > 0 and < 32503680000
                ? DateTimeOffset.FromUnixTimeSeconds((long)seconds).ToString("yyyyMMdd", CultureInfo.InvariantCulture) : null,
            Installer = LinuxInstaller.Anaconda,
        };

        string? Value(params string[] keys) => keys.Select(k => tree.GetValueOrDefault(k)).FirstOrDefault(v => !string.IsNullOrEmpty(v));
    }

    // ----- Commun ----------------------------------------------------------------------------------------------------------------------

    /// <summary>Couches du premier système installable, celui qui parle au nom de l'image.</summary>
    private static IEnumerable<string> Installed(LinuxImageInfo image) => image.Variants.Count > 0 ? image.Variants[0].Layers : image.Layers.Select(l => l.Name);

    /// <summary>Complète d'après le dépôt du support, puis d'après le système lui-même.</summary>
    private static LinuxImageInfo Complete(ImageMedia media, LinuxImageInfo image, IEnumerable<string>? layers)
    {
        if (image.Family == LinuxFamily.Debian && ReadRelease(media) is { Count: > 0 } release)
        {
            var version = release.GetValueOrDefault("Version");
            image = image with
            {
                Codename = release.GetValueOrDefault("Codename") ?? image.Codename,
                Version = image.Version ?? version,
                Distribution = image.Distribution ?? release.GetValueOrDefault("Origin")?.ToLowerInvariant(),
            };
        }

        return layers is null ? image : ReadRoot(media, image, layers, root => RootIdentity.Describe(image, root), image);
    }

    /// <summary>Lit dans le système que forment des couches ; <paramref name="fallback"/> si elles ne se lisent pas : l'image reste utilisable.</summary>
    private static T ReadRoot<T>(ImageMedia media, LinuxImageInfo image, IEnumerable<string> names, Func<ILinuxRoot, T> read, T fallback)
    {
        var layers = names.Select(n => image.Layers.FirstOrDefault(l => l.Name == n)).OfType<LinuxLayer>().ToList();
        if (layers.Count == 0)
        {
            return fallback;
        }

        try
        {
            using var root = LayerOpener.Open(layers, layer => media.Open(new MediaItem(layer.Path!, false, layer.Size, layer.Offset)));
            return read(root);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException)
        {
            return fallback;
        }
    }

    [GeneratedRegex(@"\blayerfs-path=(?:\S*/)?(\S+?)\.squashfs\b", RegexOptions.CultureInvariant)]
    private static partial Regex LayerPath();

    [GeneratedRegex(@"^install(\.\w+)?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex InstallFolder();

    [GeneratedRegex(@"^(?<name>(?:openSUSE|SLE|SUSE)[\w-]*?)-(?<version>\d+(?:[.-]SP\d+|\.\d+)?)(?=-|$)", RegexOptions.CultureInvariant)]
    private static partial Regex SuseBuild();

    /// <summary><c>openSUSE-Tumbleweed-NET-x86_64-Snapshot20261220-Media</c></summary>
    [GeneratedRegex(@"^(?<name>openSUSE-Tumbleweed|openSUSE-MicroOS)\b.*?-Snapshot(?<version>\d{8})", RegexOptions.CultureInvariant)]
    private static partial Regex SuseSnapshot();

    [GeneratedRegex("x86_64|aarch64|ppc64le|s390x|riscv64", RegexOptions.CultureInvariant)]
    private static partial Regex LabelArchitecture();

    [GeneratedRegex(@"^([A-Za-z][A-Za-z-]*?)-(\d+(?:[-.]\d+)?)-", RegexOptions.CultureInvariant)]
    private static partial Regex AnacondaLabel();
}
