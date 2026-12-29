using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Ntlike.Core.Files;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Planning;

namespace Ntlike.Core.Linux.Install;

/// <summary>Configuration d'archinstall : Arch Linux, depuis la version 3 d'archinstall.</summary>
/// <remarks>
/// La description des disques d'archinstall change d'une version à l'autre et nomme les secteurs d'un disque connu d'avance. NTLike prépare donc les disques
/// lui-même, dans le script que la session live lance, et archinstall trouve le système à installer déjà monté.
/// </remarks>
public sealed class ArchinstallWriter : LinuxAnswerWriter
{
    /// <summary>Racine du système pendant l'installation.</summary>
    internal const string Root = "/mnt";

    /// <summary>Support, vu par la session live.</summary>
    internal const string Medium = "/run/archiso/bootmnt";

    /// <summary>Profils d'archinstall, par le nom qu'emploie le preset.</summary>
    private static readonly Dictionary<string, string> Desktops = new(StringComparer.OrdinalIgnoreCase)
    {
        ["gnome"] = "GNOME", ["kde"] = "KDE Plasma", ["plasma"] = "KDE Plasma", ["xfce"] = "Xfce4", ["xfce4"] = "Xfce4", ["cinnamon"] = "Cinnamon", ["mate"] = "Mate", ["lxqt"] = "Lxqt",
        ["budgie"] = "Budgie", ["cosmic"] = "Cosmic", ["sway"] = "Sway", ["hyprland"] = "Hyprland", ["i3"] = "i3-wm", ["deepin"] = "Deepin",
    };

    private static readonly string[] Mains = ["Minimal", "Server", "Desktop", "Xorg"];

    private const string Lightdm = "lightdm-gtk-greeter";

    /// <summary>Écran de connexion de chaque bureau, sous un nom que connaissent toutes les versions d'archinstall : un nom inconnu l'arrêterait.</summary>
    private static readonly Dictionary<string, string> Greeters = new(StringComparer.Ordinal)
    {
        ["GNOME"] = "gdm", ["KDE Plasma"] = "sddm", ["Lxqt"] = "sddm", ["Hyprland"] = "sddm", ["Cutefish"] = "sddm", ["Budgie"] = "lightdm-slick-greeter", ["Cosmic"] = "cosmic-greeter",
        ["Xfce4"] = Lightdm, ["Cinnamon"] = Lightdm, ["Mate"] = Lightdm, ["Deepin"] = Lightdm, ["Enlightenment"] = Lightdm, ["Awesome"] = Lightdm, ["Bspwm"] = Lightdm, ["i3-wm"] = Lightdm,
        ["Labwc"] = Lightdm, ["Niri"] = Lightdm, ["niri"] = Lightdm, ["niri - DankMaterialShell"] = Lightdm, ["Qtile"] = Lightdm, ["River"] = Lightdm, ["Sway"] = Lightdm, ["Xmonad"] = Lightdm,
    };

    public override IReadOnlyList<LinuxInstaller> Installers { get; } = [LinuxInstaller.Archinstall];

    public override string Name => "archinstall";

    public override string Extension => ".json";

    public override string Write(LinuxAnswers answers)
    {
        ArgumentNullException.ThrowIfNull(answers);
        var (identity, install) = (answers.Options.Identity, answers.Install);
        var language = Or(identity.Language, "en_US.UTF-8");
        var parts = language.Split('.', 2);
        var root = new JsonObject
        {
            ["locale_config"] = new JsonObject { ["kb_layout"] = Or(identity.KeyboardLayout, "us"), ["sys_enc"] = parts.Length > 1 ? parts[1].Split('@')[0] : "UTF-8", ["sys_lang"] = language },
            ["hostname"] = answers.HostName ?? "archlinux",
            ["timezone"] = Or(identity.TimeZone, "UTC"),
            ["ntp"] = true,
            ["kernels"] = AnswerJson.Array([answers.Content.InstalledKernel ?? "linux"]),
            ["packages"] = AnswerJson.Array(Packages(answers)),
            ["network_config"] = new JsonObject { ["type"] = "nm" },
            ["swap"] = install.SwapMegabytes is null && answers.Storage.Volumes.All(v => v.Kind != LinuxVolumeKind.Swap),
        };
        if (!answers.Storage.IsAsked)
        {
            root["disk_config"] = new JsonObject { ["config_type"] = "pre_mounted_config", ["mountpoint"] = Root };
        }

        if (answers.Mirror is { } mirror)
        {
            root["mirror_config"] = new JsonObject { ["mirror_regions"] = new JsonObject(), ["custom_servers"] = new JsonArray(new JsonObject { ["url"] = Server(mirror) }) };
        }

        if (Profile(install.Variant) is var (main, details))
        {
            root["profile_config"] = new JsonObject
            {
                ["profile"] = new JsonObject { ["main"] = main, ["details"] = AnswerJson.Array(details), ["custom_settings"] = new JsonObject() },
                ["gfx_driver"] = null,
                ["greeter"] = main == "Desktop" ? Greeter(details, answers) : null,
            };
        }

        if (answers.RootHash() is { } hash && identity.LockRoot != true)
        {
            root["root_enc_password"] = hash;
        }

        // Un compte sans mot de passe n'est pas lu par archinstall : les étapes de NTLike le créent.
        if (answers.Account is { } account && answers.AccountHash() is { } password)
        {
            root["users"] = new JsonArray(new JsonObject
            {
                ["username"] = account.Name.Trim(),
                ["enc_password"] = password,
                ["sudo"] = account.Administrator,

                // Un groupe absent du système arrêterait l'installation : l'étape « Compte de l'installation » les crée et les donne.
                ["groups"] = new JsonArray(),
            });
        }

        AnswerJson.Merge(root, install.Extra, "packages");
        return AnswerJson.Text(root);
    }

    public override void AddTo(LinuxMediaContent content, LinuxAnswers answers, LinuxFile file)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(answers);
        ArgumentNullException.ThrowIfNull(file);
        var path = $"{LinuxMedia.PayloadFolder}/{answers.Id}";
        content.Files.Add(Place(file, path + Extension));
        content.Files.Add(new LinuxFile { Path = path + ".sh", Content = Script(answers), Mode = "0755", Sensitive = true });
        content.Entries.Add(new LinuxBootEntry(answers.Id, answers.Title)
        {
            Parameters = [$"script={Medium}/{path}.sh"],
            Without = ["script=*", "copytoram*"],
            IsDefault = answers is { IsMain: true, Install.Unattended: true },
        });
    }

    public override void Check(LinuxCheckContext context, LinuxInstallOptions install)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(install);
        if (FileSystems(install).Contains("zfs"))
        {
            context.Error("NTL-LINS-160", "linux.install.fileSystem", "Arch n'a pas ZFS dans ses dépôts : volume impossible à créer.");
        }

        if (install.Offline == true)
        {
            context.Warn("NTL-LINS-161", "linux.install.offline", "Cette image ne porte aucun paquet : l'installation a besoin du réseau.");
        }

        if (install.Firmware != LinuxFirmware.Bios && KickstartStorage.Place(install) is not null)
        {
            context.Warn("NTL-LINS-124", "linux.install.bootloader", "En UEFI, le chargeur de démarrage reste sur le disque du système.");
        }

        if (install.Oem)
        {
            context.Warn("NTL-LINS-131", "linux.install.oem", "Compte au premier démarrage : l'installeur d'Arch n'a pas d'assistant.", "Créez un compte dans le preset.");
        }

        if (install.ThirdParty)
        {
            context.Warn("NTL-LINS-164", "linux.install.thirdParty", "L'installeur d'Arch n'ajoute pas de pilotes propriétaires.", "Ajoutez les paquets voulus dans le preset (nvidia-open…).");
        }

        if (Profile(install.Variant) is ("Desktop", var desktops) && desktops.FirstOrDefault(d => !Knows(context.Image, d)) is { } desktop)
        {
            context.Warn("NTL-LINS-163", "linux.install.variant", $"Bureau « {ShortText.Cut(desktop, 40)} » inconnu de l'installeur de cette image.", "archinstall l'ignore et installe le reste.");
        }

        if (!string.IsNullOrWhiteSpace(install.Extra) && AnswerJson.Parse(install.Extra) is null)
        {
            context.Error("NTL-LINS-162", "linux.install.extra", "Ajout illisible : archinstall attend un objet JSON.");
        }
    }

    public override bool Recognizes(string text) => AnswerJson.Parse(text) is { } root && (root.ContainsKey("locale_config") || root.ContainsKey("disk_config") || root.ContainsKey("kernels")) && !root.ContainsKey("product");

    public override IReadOnlyList<LinuxAnswerProblem> Validate(string text, LinuxImageInfo? image = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var (root, unreadable) = AnswerJson.Read(text);
        if (root is null)
        {
            return [unreadable!];
        }

        var problems = new List<LinuxAnswerProblem>();
        foreach (var (key, _) in root.Where(p => !Known.Contains(p.Key)))
        {
            problems.Add(new(AnswerJson.LineOf(text, key), $"Clé « {key} » inconnue d'archinstall : ignorée.") { IsError = false });
        }

        if (root["disk_config"] is JsonObject disk && AnswerJson.String(disk["config_type"]) is var kind && kind is not ("default_layout" or "manual_partitioning" or "pre_mounted_config"))
        {
            problems.Add(new(AnswerJson.LineOf(text, "config_type"), $"Disposition « {kind} » inconnue."));
        }

        if (root["users"] is JsonArray users)
        {
            foreach (var user in users.OfType<JsonObject>().Where(u => AnswerJson.String(u["username"]) is null or "" || (AnswerJson.String(u["enc_password"]) ?? AnswerJson.String(u["!password"])) is null or ""))
            {
                problems.Add(new(AnswerJson.LineOf(text, "users"), $"Compte « {AnswerJson.String(user["username"])} » sans nom ou sans mot de passe : archinstall ne le crée pas."));
            }
        }

        if (root["users"] is null && root["!users"] is null && root["root_enc_password"] is null && root["!root-password"] is null)
        {
            problems.Add(new(0, "Aucun compte : personne ne pourra ouvrir de session.") { IsError = false });
        }

        return problems;
    }

    /// <summary>Clés que lit archinstall, de la version 3 à la version 4.5.</summary>
    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        "version", "script", "locale_config", "archinstall-language", "disk_config", "disk_encryption", "encryption_password", "profile_config", "mirror_config", "additional-repositories", "network_config",
        "bootloader_config", "bootloader", "uki", "app_config", "audio_config", "auth_config", "hostname", "kernels", "firmware_optdeps", "ntp", "packages", "pacman_config", "parallel_downloads", "swap",
        "timezone", "services", "!root-password", "root_enc_password", "!users", "users", "custom_commands", "config_version",
    };

    /// <summary>Script de la session live : disques, archinstall, chargeur de démarrage, étapes.</summary>
    internal static string Script(LinuxAnswers answers)
    {
        var (install, storage) = (answers.Install, answers.Storage);
        var isOwn = !string.IsNullOrEmpty(install.AnswerFile);
        var text = new StringBuilder("""
            #!/bin/bash
            # Installation préparée par NTLike. Journal : /var/log/ntlike-install.log.
            exec > >(tee -a /var/log/ntlike-install.log) 2>&1

            """);
        if (answers.Proxy is { } proxy)
        {
            text.Append(CultureInfo.InvariantCulture, $"export http_proxy={LinuxShell.Quote(proxy)}\nexport https_proxy=$http_proxy ftp_proxy=$http_proxy\n");
        }

        if (answers.OwnHostName is { } name)
        {
            text.Append(CultureInfo.InvariantCulture, $"echo {LinuxShell.Quote(name)} >/tmp/ntlike-host\n");
        }

        // Démarré par le réseau, le support n'est pas monté : l'adresse de ce script donne celle des réponses.
        text.Append(CultureInfo.InvariantCulture, $$"""
            config={{Medium}}/{{LinuxMedia.PayloadFolder}}/{{answers.Id}}.json
            if [ ! -f "$config" ]; then
                url=$(tr ' ' '\n' </proc/cmdline | sed -n 's/^script=//p')
                config=/tmp/ntlike.json
                curl -fsSL --retry 5 --retry-connrefused -o "$config" "${url%.sh}.json" || { echo 'NTLike : réponses introuvables.'; exit 1; }
            fi

            """);
        text.Append(Lines(install.CommandsBefore));
        var hasDisks = !storage.IsAsked && !isOwn;
        if (hasDisks)
        {
            text.Append(Disks(answers));
        }

        text.Append(LinuxShell.Template("common/keyboard.sh")).Append(LinuxShell.Template("install/archinstall.sh"));
        var identity = answers.Options.Identity;
        if (!isOwn && identity.KeyboardLayout?.Trim() is { Length: > 0 } layout)
        {
            text.Append(CultureInfo.InvariantCulture, $"ntl_arch_keyboard {LinuxShell.Quote(layout)} {LinuxShell.Quote(identity.KeyboardVariant?.Trim() ?? string.Empty)}\n");
        }

        text.AppendJoin(' ', identity.TimeServers.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => LinuxShell.Quote(s.Trim())).Prepend("ntl_arch_time")).Append('\n');

        // Un écran d'archinstall propose de redémarrer : les étapes de NTLike passent avant.
        var isSilent = install.Unattended && answers.Questions.Count == 0 && !storage.IsAsked;
        text.Append(isSilent ? "archinstall --config \"$config\" --silent $NTL_SKIP || code=$?\n" : """
            mkdir -p /tmp/ntlike-bin
            printf '#!/bin/sh\n: >/tmp/ntlike-reboot\n' >/tmp/ntlike-bin/reboot
            chmod 755 /tmp/ntlike-bin/reboot
            PATH=/tmp/ntlike-bin:$PATH archinstall --config "$config" $NTL_SKIP || code=$?

            """);
        text.Append(CultureInfo.InvariantCulture, $"root={Root}\nif [ ! -d $root/usr/bin ]; then root={Root}/archinstall; fi\n");
        text.Append("if [ -n \"${code:-}\" ] || [ ! -d $root/usr/bin ]; then echo \"NTLike : archinstall a échoué (code ${code:-0}).\"; exit 1; fi\n");
        if (hasDisks)
        {
            text.Append(CultureInfo.InvariantCulture, $"ntl_arch_boot $root {LinuxShell.Quote(install.Bootloader?.Trim() ?? string.Empty)}\n");
        }

        text.Append("(\nexport NTL_ROOT=$root\n").Append(LinuxShell.Template("install/media.sh")).Append(")\n");
        if (LinuxBootScripts.For(answers) is { } boot)
        {
            text.Append("arch-chroot $root bash -s <<'NTLIKE_BOOT'\n").Append(boot).Append("NTLIKE_BOOT\n");
        }

        text.Append(Lines(install.CommandsAfter));
        text.Append("cp /var/log/ntlike-install.log $root/var/log/\nsync\n");
        text.Append(install.End switch
        {
            LinuxInstallEnd.ShutDown => "umount -R $root\npoweroff\n",
            LinuxInstallEnd.Wait => "if [ -e /tmp/ntlike-reboot ]; then umount -R $root; reboot; fi\necho 'Installation terminée.'\n",
            _ => "umount -R $root\nreboot\n",
        });
        return text.ToString().ReplaceLineEndings("\n");
    }

    private static string Disks(LinuxAnswers answers)
    {
        var (install, storage) = (answers.Install, answers.Storage);
        var text = new StringBuilder(LinuxDiskShell.Choose(storage, erase: false));
        text.Append(LinuxShell.Template("install/storage.sh"));
        text.Append(CultureInfo.InvariantCulture, $"if [ $# != {storage.Disks.Count} ]; then ntl_storage_fail 'Disques demandés introuvables.'; fi\n");
        if (!install.Unattended)
        {
            text.Append(storage.KeepsExisting ? "lsblk \"$@\"\nread -rp \"Installer sur $* ? Entrée pour commencer, Ctrl+C pour arrêter. \" </dev/tty\n" : "lsblk \"$@\"\nread -rp \"Effacer $* et installer ? Entrée pour commencer, Ctrl+C pour arrêter. \" </dev/tty\n");
        }

        if (install.EraseDisk && storage.IsEncrypted)
        {
            text.Append("ntl_disk_fill \"$@\"\n");
        }

        var level = storage.Raid switch { LinuxRaid.None => string.Empty, LinuxRaid.Raid0 => "0", LinuxRaid.Raid5 => "5", LinuxRaid.Raid6 => "6", LinuxRaid.Raid10 => "10", _ => "1" };
        text.Append(CultureInfo.InvariantCulture, $"NTL_KEEPS={(storage.KeepsExisting ? "1" : "''")} NTL_RAID={(level.Length > 0 ? level : "''")}\n");
        if (install.Firmware != LinuxFirmware.Automatic)
        {
            text.Append(install.Firmware == LinuxFirmware.Uefi ? "NTL_EFI=1\n" : "NTL_EFI=''\n");
        }

        if (answers.Passphrase() is { } passphrase)
        {
            text.Append(CultureInfo.InvariantCulture, $"NTL_PASSPHRASE={LinuxShell.Quote(passphrase)}\n");
        }

        if (!storage.KeepsExisting)
        {
            text.Append("ntl_storage_clear\n");
        }

        var logical = storage.Volumes.Where(v => v.IsLogical).ToList();
        var partitions = storage.Volumes.Where(v => !v.IsLogical).ToList();
        foreach (var (volume, index) in partitions.Select((v, i) => (v, i)))
        {
            var kind = volume.Kind switch { LinuxVolumeKind.BiosBoot => "bios", LinuxVolumeKind.Efi => "efi", LinuxVolumeKind.Boot => "boot", LinuxVolumeKind.Swap => "swap", _ => "data" };
            // Les partitions sans taille et le groupe LVM d'un même disque se partagent le reste.
            var size = Size(volume, partitions.Skip(index + 1).Count(v => v.Disk == volume.Disk && IsRest(v)) + (logical.Count > 0 ? 1 : 0));
            Call("volume", kind, volume.Mount.Length == 0 ? "-" : volume.Mount, size, volume.FileSystem, level, volume.IsEncrypted ? "1" : string.Empty, volume.Disk.ToString(CultureInfo.InvariantCulture),
                volume.Partition?.Device?.Trim(), volume.Partition?.Keep == true ? "1" : string.Empty, volume.Label, volume.Partition?.Options?.Trim(), volume.Kind switch { LinuxVolumeKind.Efi => "efi", LinuxVolumeKind.BiosBoot => "bios", _ => volume.Name });
        }

        if (logical.Count > 0)
        {
            for (var disk = 1; disk <= (level.Length > 0 ? 1 : storage.Disks.Count); disk++)
            {
                Call("volume", "pv", "-", string.Empty, string.Empty, level, storage.IsEncrypted ? "1" : string.Empty, disk.ToString(CultureInfo.InvariantCulture), string.Empty, string.Empty, string.Empty, string.Empty, "lvm");
            }

            Call("group", storage.Group ?? "arch");
            foreach (var (volume, index) in logical.Select((v, i) => (v, i)))
            {
                Call("logical", volume.Mount.Length == 0 ? "-" : volume.Mount, Size(volume, logical.Skip(index + 1).Count(IsRest)), volume.FileSystem, volume.Label, volume.Partition?.Options?.Trim(), volume.Name);
            }
        }

        return text.Append(CultureInfo.InvariantCulture, $"ntl_storage_mount {Root}\n").ToString();

        static bool IsRest(LinuxVolume volume) => volume.Megabytes is null && string.IsNullOrWhiteSpace(volume.Partition?.Device);

        static string Size(LinuxVolume volume, int others) => volume.Megabytes?.ToString(CultureInfo.InvariantCulture) ?? (others > 0 ? "/" + (others + 1).ToString(CultureInfo.InvariantCulture) : string.Empty);

        void Call(string name, params string?[] values) => text.Append("ntl_storage_").Append(name).Append(' ').AppendJoin(' ', values.Select(v => LinuxShell.Quote(v ?? string.Empty))).Append('\n');
    }

    /// <summary>Paquets qu'exigent les disques, en plus de ceux du preset, que posent les étapes.</summary>
    private static IEnumerable<string> Packages(LinuxAnswers answers)
    {
        var storage = answers.Storage;
        if (storage.IsAsked || answers.Install.AnswerFile is { Length: > 0 })
        {
            return [];
        }

        return new[]
        {
            answers.Install.Bootloader?.Trim() == "none" ? null : "grub",
            answers.Install.Firmware != LinuxFirmware.Bios ? "efibootmgr" : null,
            answers.Install.Firmware != LinuxFirmware.Bios ? "dosfstools" : null,
            storage.KeepsExisting ? "os-prober" : null,
            storage.HasGroup ? "lvm2" : null,
            storage.IsEncrypted ? "cryptsetup" : null,
            storage.Raid != LinuxRaid.None ? "mdadm" : null,
        }.Concat(storage.Volumes.Select(v => v.FileSystem switch { "btrfs" => "btrfs-progs", "xfs" => "xfsprogs", "f2fs" => "f2fs-tools", "jfs" => "jfsutils", "ext2" or "ext3" or "ext4" => "e2fsprogs", _ => null }))
            .OfType<string>().Distinct(StringComparer.Ordinal);
    }

    /// <summary>« gnome », « server », « Desktop:GNOME,Sway » ; null pour l'installation minimale.</summary>
    private static (string Main, List<string> Details)? Profile(string? variant)
    {
        if (variant?.Trim() is not { Length: > 0 } text)
        {
            return null;
        }

        var parts = text.Split(':', 2, StringSplitOptions.TrimEntries);
        var main = Mains.FirstOrDefault(m => m.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
        if (parts.Length == 1)
        {
            return main is null ? ("Desktop", Names(text)) : (main, []);
        }

        return (main ?? parts[0], main == "Desktop" ? Names(parts[1]) : Split(parts[1]));

        static List<string> Names(string text) => Split(text).ConvertAll(n => Desktops.GetValueOrDefault(n, n));

        static List<string> Split(string text) => [.. text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];
    }

    /// <summary>
    /// Écran de connexion : archinstall n'en active aucun de lui-même. Un bureau de <c>linux.desktop</c> apporte le sien, le seul alors ; sinon celui
    /// du premier bureau de la variante.
    /// </summary>
    private static string? Greeter(List<string> desktops, LinuxAnswers answers) => answers.Options.Desktop.Environment?.Trim() switch
    {
        "gnome" => "gdm",
        "kde" or "lxqt" => "sddm",
        "xfce" or "cinnamon" or "mate" or "budgie" => Lightdm,
        _ => desktops.FirstOrDefault(d => Knows(answers.Image, d)) is { } first ? Greeters[first] : null,
    };

    /// <summary>L'archinstall de l'image a ce bureau : Cosmic n'y est que depuis la fin de 2025.</summary>
    private static bool Knows(LinuxImageInfo? image, string desktop) =>
        Greeters.ContainsKey(desktop) && (desktop != "Cosmic" || image?.Version is not { } version || string.CompareOrdinal(version, "2026") >= 0);

    /// <summary>Adresse pour pacman : la racine d'un miroir est complétée par ses dossiers.</summary>
    private static string Server(string mirror) => mirror.Contains("$repo", StringComparison.Ordinal) ? mirror : mirror.TrimEnd('/') + "/$repo/os/$arch";

    private static string Lines(IEnumerable<string> commands) => string.Concat(commands.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.ReplaceLineEndings("\n").Trim('\n') + "\n"));

    private static string Or(string? value, string other) => string.IsNullOrWhiteSpace(value) ? other : value.Trim();
}
