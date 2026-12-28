using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Files;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Kernel;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Linux.Media;

/// <summary>Contenu du support et menu de démarrage (<c>linux.media</c>).</summary>
/// <remarks>Les menus sont changés par <see cref="LinuxBootMenus.Apply"/>, d'après les mêmes options.</remarks>
public sealed partial class LinuxMediaModule : LinuxModule
{
    private const string Prefix = "linux.media.";

    /// <summary>Avertissement : ni ISO, ni disque, ni archive, ni contenu ; sans objet quand une ISO est demandée pour cette construction.</summary>
    internal const string NoResult = "NTL-LMED-116";

    /// <summary>Ce sans quoi aucun support ne démarre ni n'installe.</summary>
    private static readonly string[] Essential = ["casper", "live", "EFI", "boot", "isolinux", ".disk/info", "images", "LiveOS", "install.amd", "arch"];

    /// <summary>Paquets que les installeurs d'Ubuntu et de Debian prennent sur le support : noyau, microprogrammes dont il dépend, chargeurs.</summary>
    private static readonly string[] Needed =
        ["dists", "pool/main/g/grub2", "pool/main/g/grub2-signed", "pool/main/s/shim-signed", "pool/main/l/linux-signed", "pool/main/l/linux-meta", "pool/main/l/linux-firmware"];

    /// <summary>Ceux de Calamares, qui copie un système dont le noyau est déjà là.</summary>
    private const int NeededByCalamares = 4;

    public override string Section => "media";

    public override IEnumerable<string> Describe(LinuxOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var media = options.Media;
        if (media.KernelParameters.Count + media.RemoveKernelParameters.Count + media.RemoveEntries.Count > 0 || media.MenuTimeout is not null || media.MenuDefault is { Length: > 0 })
        {
            yield return "menu de démarrage";
        }

        foreach (var text in new[]
        {
            Count(media.Copy.Count, "élément copié sur le support", "éléments copiés sur le support"),
            Count(media.Remove.Count(r => !r.TrimStart().StartsWith('!')), "retrait du support", "retraits du support"),
            Count(media.Packages.Count, "paquet joint", "paquets joints"),
            Count(media.StartCommands.Count, "commande au démarrage", "commandes au démarrage"),
            Count(media.InitrdFiles.Count, "fichier dans l'initramfs du support", "fichiers dans l'initramfs du support"),
        }.OfType<string>())
        {
            yield return text;
        }

        static string? Count(int count, string one, string many) => count == 0 ? null : $"{count.ToString(CultureInfo.InvariantCulture)} {(count == 1 ? one : many)}";
    }

    public override void Check(LinuxCheckContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var media = context.Options.Media;
        if (media.MenuTimeout < -1)
        {
            context.Error("NTL-LMED-101", Prefix + "menuTimeout", "Attente du menu impossible.", "-1 attend un choix, 0 démarre aussitôt.");
        }

        for (var i = 0; i < media.Copy.Count; i++)
        {
            CheckCopy(context, media.Copy[i], PresetPath.Index(Prefix + "copy", i), needsPath: false);
        }

        for (var i = 0; i < media.InitrdFiles.Count; i++)
        {
            CheckCopy(context, media.InitrdFiles[i], PresetPath.Index(Prefix + "initrdFiles", i), needsPath: true);
        }

        for (var i = 0; i < media.Remove.Count; i++)
        {
            var path = PresetPath.Index(Prefix + "remove", i);
            var pattern = media.Remove[i].Trim();
            if (pattern.TrimStart('!').Trim('/', ' ').Length == 0 || pattern.AsSpan().ContainsAny('\n', '\r'))
            {
                context.Error("NTL-LMED-104", path, "Chemin à retirer impossible.");
            }
            else if (Essential.FirstOrDefault(e => Covers(pattern, e) && !media.Remove.Any(r => r.Trim() is ['!', .. var kept] && CanRemove(kept, e))) is { } essential)
            {
                context.Warn("NTL-LMED-105", path, $"Sans « /{essential} », le support ne démarre pas ou n'installe rien.");
            }
            else if (context.Image is null or { Family: LinuxFamily.Debian, Installer: not LinuxInstaller.None }
                && Needed.Take(context.Image?.Installer == LinuxInstaller.Calamares ? NeededByCalamares : Needed.Length).FirstOrDefault(e => Covers(pattern, e) && !media.Remove.Any(r => r.Trim() is ['!', .. var kept] && CanRemove(kept, e))) is { } needed)
            {
                context.Warn("NTL-LMED-120", path, $"Sans « /{needed} », l'installation a besoin d'Internet.");
            }
        }

        CheckParameters(context, media.KernelParameters, "kernelParameters");
        CheckParameters(context, media.RemoveKernelParameters, "removeKernelParameters");
        CheckMenu(context, media);
        CheckLive(context, media);
        for (var i = 0; i < media.Packages.Count; i++)
        {
            var package = media.Packages[i].Trim();
            if (!IsFile(package) && !PackageName().IsMatch(package))
            {
                context.Error("NTL-LMED-114", PresetPath.Index(Prefix + "packages", i), package.Length == 0 ? "Paquet non indiqué." : $"Paquet impossible : {package}.");
            }
        }

        if (media.Packages.Count > 0 && context.Image is { Kind: LinuxImageKind.LiveOs or LinuxImageKind.Archiso or LinuxImageKind.RootFileSystem or LinuxImageKind.Disk })
        {
            context.Warn("NTL-LMED-119", Prefix + "packages", "Cette image n'a pas de support où joindre des paquets.");
        }

        CheckIso(context);
    }

    public override void PlanMedia(LinuxMediaContent content, LinuxPlanContext context)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(context);
        var options = context.Options.Media;
        CheckFiles(context);
        var copies = options.Copy.Where(c => !string.IsNullOrWhiteSpace(c.Source)).ToList();
        var targets = Targets(copies, context.Image.Folders, c => context.HostPath(c.Source.Trim()) is var source && HostInputs.IsCheckable(context.Common, source) && context.Common.Inputs.FileExists(source));
        content.Files.AddRange(copies.Select((c, i) => new LinuxFile { Path = targets[i], Source = context.HostPath(c.Source.Trim()) }));
        content.Remove.AddRange(options.Remove.Where(r => !string.IsNullOrWhiteSpace(r)));
    }

    /// <summary>Un fichier absent est signalé avant la construction, et non une fois les systèmes modifiés.</summary>
    private static void CheckFiles(LinuxPlanContext context)
    {
        var options = context.Options.Media;
        if ((!context.HasIso && !context.Options.Output.Content.Enabled) || context.Image.Kind is LinuxImageKind.RootFileSystem or LinuxImageKind.Disk)
        {
            return;
        }

        var files = options.Copy.Select((c, i) => (Path: PresetPath.Index(Prefix + "copy", i) + ".source", File: c.Source ?? string.Empty))
            .Concat(options.InitrdFiles.Select((c, i) => (PresetPath.Index(Prefix + "initrdFiles", i) + ".source", c.Source)))
            .Concat(options.Packages.Select((p, i) => (PresetPath.Index(Prefix + "packages", i), IsFile(p.Trim()) ? p : string.Empty)))
            .Append((Prefix + "whitelabel", (context.Image.Kind == LinuxImageKind.Casper ? options.Whitelabel : null) ?? string.Empty));
        foreach (var (path, file) in files.Where(f => f.Item2.Trim().Length > 0))
        {
            if (context.HostPath(file.Trim()) is var source && HostInputs.IsMissing(context.Common, source))
            {
                context.Common.AddIssue(IssueSeverity.Error, "NTL-LMED-006", $"Introuvable : {source}", path);
            }
        }
    }

    /// <summary>Chemins des copies sur le support ; comme avec <c>cp</c>, un fichier copié au nom d'un dossier va dans ce dossier.</summary>
    /// <param name="copies">Copies.</param>
    /// <param name="folders">Dossiers du support.</param>
    /// <param name="isFile">Vrai si la source est un fichier.</param>
    internal static IReadOnlyList<string> Targets(IReadOnlyList<LinuxMediaCopy> copies, IEnumerable<string> folders, Func<LinuxMediaCopy, bool> isFile)
    {
        var known = folders.ToHashSet(StringComparer.Ordinal);
        var paths = copies.Select(Target).ToList();
        foreach (var path in paths)
        {
            for (var end = path.IndexOf('/', StringComparison.Ordinal); end > 0; end = path.IndexOf('/', end + 1))
            {
                known.Add(path[..end]);
            }
        }

        // Un fichier et un dossier copiés au même endroit : seuls ceux-là demandent de regarder la source.
        known.UnionWith(paths.Zip(copies).GroupBy(c => c.First, StringComparer.Ordinal).Where(g => g.Count() > 1 && g.Any(c => !isFile(c.Second))).Select(g => g.Key).ToList());
        return paths.Select((p, i) => known.Contains(p) && isFile(copies[i]) ? $"{p}/{Name(copies[i])}" : p).ToList();
    }

    /// <summary>Chemin sur le support ; vide ou terminé par « / » : un dossier qui reçoit la source.</summary>
    internal static string Target(LinuxMediaCopy copy)
    {
        var path = copy.Path.Trim().Replace('\\', '/');
        var folder = string.Join('/', path.Split('/').Where(p => p.Length > 0 && p != "."));
        return folder.Length > 0 && !path.EndsWith('/') ? folder : $"{folder}/{Name(copy)}".TrimStart('/');
    }

    /// <summary>Nom de la source.</summary>
    internal static string Name(LinuxMediaCopy copy)
    {
        var name = copy.Source.Trim().TrimEnd('/', '\\');
        return name[(name.LastIndexOfAny(['/', '\\']) + 1)..];
    }

    /// <summary>Chemin de la copie sur le support, qui commence par « / ».</summary>
    public static string Destination(LinuxMediaCopy copy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        return Target(copy).TrimEnd('/') is { Length: > 0 } path ? "/" + path : string.Empty;
    }

    /// <summary>Chemins des copies une fois sur le support, qui commencent par « / » ; vide si la copie n'en a pas.</summary>
    /// <param name="copies">Copies.</param>
    /// <param name="folders">Dossiers du support, qui commencent par « / ».</param>
    /// <param name="isFile">Vrai si la source est un fichier ; demandé pour les seules copies au nom d'un dossier.</param>
    public static IReadOnlyList<string> Destinations(IReadOnlyList<LinuxMediaCopy> copies, IEnumerable<string> folders, Func<LinuxMediaCopy, bool> isFile)
    {
        ArgumentNullException.ThrowIfNull(copies);
        return Targets(copies, folders.Select(f => f.TrimStart('/')), isFile).Select(p => p.TrimEnd('/') is { Length: > 0 } path ? "/" + path : string.Empty).ToList();
    }

    /// <summary>Paquet pris sur l'ordinateur, fichier ou dossier, et non dans les dépôts.</summary>
    public static bool IsFile(string package) => package is not null && (package.EndsWith(".deb", StringComparison.OrdinalIgnoreCase) || package.EndsWith(".rpm", StringComparison.OrdinalIgnoreCase) || package.IndexOfAny(['\\', '{']) >= 0
        || package.StartsWith('/') || (package.Length > 1 && package[1] == ':'));

    /// <summary>Vrai si ce motif de retrait peut toucher au contenu d'un dossier du support.</summary>
    internal static bool CanRemove(string pattern, string folder)
    {
        var path = pattern.Trim();
        if (path.StartsWith('!'))
        {
            return false;
        }

        path = path.TrimStart('/');
        var wildcard = path.IndexOfAny(['*', '?']);
        var start = wildcard < 0 ? path : path[..wildcard];
        return start.TrimEnd('/') == folder || start.StartsWith(folder + "/", StringComparison.Ordinal) || (wildcard >= 0 && (folder + "/").StartsWith(start, StringComparison.Ordinal));
    }

    /// <summary>Vrai si ce motif retire ce chemin tout entier.</summary>
    private static bool Covers(string pattern, string path)
    {
        var name = pattern.Trim('/', ' ');
        return pattern[0] != '!' && (path == name || path.StartsWith(name + "/", StringComparison.Ordinal) || (Wildcard.HasWildcards(name) && Regex.IsMatch(path, "^" + Regex.Escape(name).Replace("\\*", ".*", StringComparison.Ordinal).Replace("\\?", ".", StringComparison.Ordinal) + "$", RegexOptions.CultureInvariant)));
    }

    private static void CheckCopy(LinuxCheckContext context, LinuxMediaCopy copy, string path, bool needsPath)
    {
        if (string.IsNullOrWhiteSpace(copy.Source))
        {
            context.Error("NTL-LMED-102", path + ".source", "Fichier à copier non indiqué.");
        }

        if (copy.Path.Split('/', '\\').Contains("..") || copy.Path.AsSpan().ContainsAny('\n', '\r') || (needsPath && string.IsNullOrWhiteSpace(copy.Path)))
        {
            context.Error("NTL-LMED-103", path + ".path", "Chemin de destination impossible.");
        }
    }

    private static void CheckParameters(LinuxCheckContext context, List<string> parameters, string property)
    {
        for (var i = 0; i < parameters.Count; i++)
        {
            var text = parameters[i];
            if (string.IsNullOrWhiteSpace(text) || text.AsSpan().ContainsAny('\n', '\r') || text.Count(c => c == '"') % 2 != 0 || LinuxKernelModule.Words([text]).Any(w => w is "---" or "--"))
            {
                context.Error("NTL-LMED-106", PresetPath.Index(Prefix + property, i), "Paramètre du noyau impossible.", "Vide, sur plusieurs lignes, avec un guillemet non fermé, ou « --- ».");
            }
        }
    }

    private static void CheckMenu(LinuxCheckContext context, LinuxMediaOptions media)
    {
        var entries = context.Image is { } image ? LinuxBootMenus.Read(image) : [];
        for (var i = 0; i < media.RemoveEntries.Count; i++)
        {
            var path = PresetPath.Index(Prefix + "removeEntries", i);
            if (string.IsNullOrWhiteSpace(media.RemoveEntries[i]))
            {
                context.Error("NTL-LMED-107", path, "Entrée du menu non indiquée.");
            }
            else if (entries.Count > 0 && !entries.Any(e => Wildcard.IsMatch(e.Title, media.RemoveEntries[i])))
            {
                context.Warn("NTL-LMED-110", path, $"Entrée absente du menu : {media.RemoveEntries[i]}.");
            }
        }

        var starting = entries.Where(e => e.StartsImage).ToList();
        if (starting.Count > 0 && starting.All(e => Wildcard.IsMatchAny(e.Title, media.RemoveEntries)) && !context.Options.Install.Enabled)
        {
            context.Warn("NTL-LMED-111", Prefix + "removeEntries", "Aucune entrée du menu ne démarre plus l'image.");
        }

        // Les entrées ajoutées ne sont connues que du plan : le menu d'une image avec installation automatique n'est pas contrôlé.
        if (media.MenuDefault?.Trim() is { Length: > 0 } wanted && entries.Count > 0 && !context.Options.Install.Enabled
            && (int.TryParse(wanted, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number < 1 || number > entries.Count : !entries.Any(e => Wildcard.IsMatch(e.Title, wanted))))
        {
            context.Warn("NTL-LMED-109", Prefix + "menuDefault", $"Entrée absente du menu : {wanted}.");
        }
    }

    private static void CheckLive(LinuxCheckContext context, LinuxMediaOptions media)
    {
        for (var i = 0; i < media.StartCommands.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(media.StartCommands[i]))
            {
                context.Error("NTL-LMED-108", PresetPath.Index(Prefix + "startCommands", i), "Commande vide.");
            }
        }

        if (media.StartCommands.Count > 0 && context.Image is { Kind: not (LinuxImageKind.Casper or LinuxImageKind.DebianLive or LinuxImageKind.LiveOs or LinuxImageKind.Archiso) })
        {
            context.Warn("NTL-LMED-117", Prefix + "startCommands", "Commandes au démarrage : cette image n'a pas de session live.");
        }

        if (media.InstalledKernel && context.Options.Kernel.Install.Count == 0)
        {
            context.Warn("NTL-LMED-115", Prefix + "installedKernel", "Aucun noyau ajouté : le support garde le sien.");
        }

        if (media.Whitelabel is { Length: > 0 } && context.Image is { Installer: not LinuxInstaller.DesktopProvision })
        {
            context.Warn("NTL-LMED-118", Prefix + "whitelabel", "Présentation de l'installeur : Ubuntu Desktop depuis 23.04 seulement.");
        }
    }

    private static void CheckIso(LinuxCheckContext context)
    {
        var output = context.Options.Output;
        if (output.Iso is { Enabled: true, Label: { Length: > 0 } label })
        {
            if (label.Length > 32 || label.Any(c => c is < ' ' or > '~'))
            {
                context.Error("NTL-LMED-112", "linux.output.iso.label", "Étiquette impossible.", "32 caractères au plus, sans accent.");
            }
            else if (context.Image is { Kind: LinuxImageKind.Anaconda or LinuxImageKind.LiveOs or LinuxImageKind.SuseInstaller or LinuxImageKind.Archiso } && MediaLabel.Clean(label.Trim()) != label.Trim())
            {
                context.Warn("NTL-LMED-113", "linux.output.iso.label", $"Étiquette écrite « {MediaLabel.Clean(label.Trim())} ».", "Les menus de cette image cherchent leur support par ce nom, sans espace ni signe.");
            }
        }

        if (output is { Iso.Enabled: false, Disk.Enabled: false, Archive.Enabled: false, Content.Enabled: false }
            && context.Preset.Deployment.Fog is not { Enabled: true, Capture.Enabled: true }
            && context.Image is not { Kind: LinuxImageKind.RootFileSystem or LinuxImageKind.Disk })
        {
            context.Warn(NoResult, "linux.output.iso.enabled", "Aucun résultat demandé.");
        }
    }

    [GeneratedRegex(@"^@?\^?[A-Za-z0-9][A-Za-z0-9+._-]*(:[a-z0-9]+)?([=/][^\s]+)?\^?$", RegexOptions.CultureInvariant)]
    private static partial Regex PackageName();
}
