namespace Ntlike.Core.Linux.Images.Probing;

/// <summary>Fichiers « CLÉ=valeur » (<c>os-release</c>) et « Clé: valeur » (<c>Release</c>), et sections de <c>.treeinfo</c>.</summary>
internal static class KeyValues
{
    /// <summary>Valeurs par clé ; une clé d'une section est précédée de son nom (<c>general.arch</c>).</summary>
    public static IReadOnlyDictionary<string, string> Read(string? text, char separator = '=')
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var section = string.Empty;
        foreach (var raw in (text ?? string.Empty).Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1] + ".";
                continue;
            }

            var index = line.IndexOf(separator);
            if (index > 0 && line[0] is not ('#' or ' '))
            {
                var value = line[(index + 1)..].Trim();
                values.TryAdd(section + line[..index].Trim(), value.Length > 1 && value[0] is '"' or '\'' && value[^1] == value[0] ? value[1..^1] : value);
            }
        }

        return values;
    }
}

/// <summary>Ce qu'un système dit de lui-même.</summary>
internal static class RootIdentity
{
    /// <summary>Complète ce que le support n'a pas dit avec <c>os-release</c> et l'architecture du système.</summary>
    public static LinuxImageInfo Describe(LinuxImageInfo image, ILinuxRoot root)
    {
        var release = KeyValues.Read(root.ReadText("/etc/os-release") ?? root.ReadText("/usr/lib/os-release"));
        var id = release.GetValueOrDefault("ID")?.ToLowerInvariant();
        var version = image.Version ?? Text("VERSION_ID");
        var name = image.Name ?? Text("PRETTY_NAME") ?? Text("NAME");
        return image with
        {
            Family = Family(id, Text("ID_LIKE")) is var family and not LinuxFamily.Unknown ? family : image.Family != LinuxFamily.Unknown ? image.Family : FamilyOf(root),
            Distribution = id ?? image.Distribution,
            Name = name,
            Version = version,
            Codename = image.Codename ?? Text("VERSION_CODENAME"),
            Edition = image.Edition ?? Text("VARIANT_ID")?.ToLowerInvariant(),
            Architecture = image.Architecture ?? ReadArchitecture(root),
        };

        string? Text(string key) => release.GetValueOrDefault(key) is { Length: > 0 } value ? value : null;
    }

    public static LinuxFamily Family(string? id, string? like)
    {
        foreach (var name in new[] { id }.Concat((like ?? string.Empty).Split(' ')))
        {
            var family = name switch
            {
                "debian" or "ubuntu" or "linuxmint" or "kali" or "raspbian" or "pop" or "zorin" or "elementary" or "neon" => LinuxFamily.Debian,
                "fedora" or "rhel" or "centos" or "almalinux" or "rocky" or "ol" or "amzn" or "nobara" => LinuxFamily.RedHat,
                "suse" or "opensuse" or "opensuse-leap" or "opensuse-tumbleweed" or "sles" or "sled" or "sl-micro" => LinuxFamily.Suse,
                "arch" or "archarm" or "manjaro" or "endeavouros" or "cachyos" => LinuxFamily.Arch,
                _ => LinuxFamily.Unknown,
            };
            if (family != LinuxFamily.Unknown)
            {
                return family;
            }
        }

        return LinuxFamily.Unknown;
    }

    /// <summary>Architecture, avec les noms de Debian ; le nom d'origine si elle n'en a pas.</summary>
    public static string? Architecture(string? name) => name?.ToLowerInvariant() switch
    {
        null or "" => null,
        "x86_64" or "x64" or "amd64" => "amd64",
        "aarch64" or "arm64" => "arm64",
        "i386" or "i486" or "i586" or "i686" or "x86" => "i386",
        "armv7l" or "armv7hl" or "armhfp" or "armhf" => "armhf",
        "ppc64le" or "ppc64el" => "ppc64el",
        var other => other,
    };

    private static LinuxFamily FamilyOf(ILinuxRoot root) =>
        root.Find("/var/lib/dpkg/status") is not null ? LinuxFamily.Debian
        : root.Find("/var/lib/pacman/local") is not null ? LinuxFamily.Arch
        : root.Find("/usr/bin/zypper") is not null ? LinuxFamily.Suse
        : root.Find("/usr/lib/sysimage/rpm") is not null || root.Find("/var/lib/rpm") is not null ? LinuxFamily.RedHat
        : LinuxFamily.Unknown;

    /// <summary>Architecture d'un programme du système, lue dans son en-tête ELF.</summary>
    private static string? ReadArchitecture(ILinuxRoot root)
    {
        foreach (var path in new[] { "/bin/sh", "/usr/bin/bash", "/sbin/init", "/usr/lib/systemd/systemd" })
        {
            if (root.Find(path) is not { Type: LinuxEntryType.File, Size: > 20 })
            {
                continue;
            }

            var head = new byte[20];
            using var stream = root.OpenRead(path);
            stream.ReadExactly(head);
            if (head.AsSpan().StartsWith("\u007fELF"u8))
            {
                return head[18] switch { 0x3E => "amd64", 0xB7 => "arm64", 3 => "i386", 0x28 => "armhf", 0xF3 => "riscv64", 0x15 => "ppc64el", 0x16 => "s390x", _ => null };
            }
        }

        return null;
    }
}
