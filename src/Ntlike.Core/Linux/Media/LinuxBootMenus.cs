using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;

namespace Ntlike.Core.Linux.Media;

/// <summary>Entrée d'un menu de démarrage.</summary>
/// <param name="Title">Titre, sans la lettre de raccourci.</param>
public sealed record LinuxMenuEntry(string Title)
{
    /// <summary>Noyau, tel que le menu le nomme ; null si l'entrée n'en démarre pas (disque dur, sous-menu).</summary>
    public string? Kernel { get; init; }

    public IReadOnlyList<string> Initrds { get; init; } = [];

    /// <summary>Paramètres du support, avant « --- ».</summary>
    public IReadOnlyList<string> Parameters { get; init; } = [];

    /// <summary>Paramètres que l'installeur donne au système installé, après « --- ».</summary>
    public IReadOnlyList<string> InstalledParameters { get; init; } = [];

    /// <summary>Entrée choisie sans intervention.</summary>
    public bool IsDefault { get; init; }

    /// <summary>Vrai si l'entrée démarre l'image : un noyau et son initrd (un test de mémoire n'en a pas).</summary>
    public bool StartsImage => Kernel is not null && Initrds.Count > 0;
}

/// <summary>
/// Menus de démarrage d'un support : GRUB (UEFI, et BIOS des images récentes), systemd-boot (UEFI d'Arch) et isolinux ou syslinux (BIOS des autres).
/// Un même support en porte souvent plusieurs : tous reçoivent les mêmes changements.
/// </summary>
/// <remarks>Tout se calcule d'après <see cref="LinuxImageInfo.Texts"/>, sans toucher à l'image. Les parties des menus qui ne changent pas
/// restent telles quelles, au caractère près.</remarks>
public static class LinuxBootMenus
{
    /// <summary>Attente en secondes quand une entrée ajoutée doit démarrer seule et que le menu de l'image attend sans fin.</summary>
    internal const int DefaultTimeout = 10;

    /// <summary>Entrées de tous les menus, une fois par titre, dans l'ordre où l'image les montre.</summary>
    public static IReadOnlyList<LinuxMenuEntry> Read(LinuxImageInfo image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return Grub(image).SelectMany(m => m.Menu.Read())
            .Concat(SystemdBootMenu.Find(image)?.Read() ?? [])
            .Concat(SyslinuxMenu.Find(image).SelectMany(m => m.Read()))
            .DistinctBy(e => e.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Entrée principale, que copient les entrées ajoutées et que suit un démarrage par le réseau ; null sans menu lisible.</summary>
    public static LinuxMenuEntry? Main(LinuxImageInfo image) => Read(image).FirstOrDefault(e => e.StartsImage);

    /// <summary>Menus changés, à écrire sur le support ; vide si rien n'est demandé.</summary>
    /// <param name="image">Image, avec le texte de ses menus.</param>
    /// <param name="content">Entrées et paramètres que demandent les modules.</param>
    /// <param name="options">Choix de <c>linux.media</c>.</param>
    public static IReadOnlyList<LinuxFile> Apply(LinuxImageInfo image, LinuxMediaContent content, LinuxMediaOptions options)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(options);
        var changes = new BootMenuChanges(image, content, options);
        return changes.IsEmpty
            ? []
            : Grub(image)
                .Select(m => (m.Path, Text: m.Menu.Apply(changes)))
                .Where(f => f.Text is not null)
                .Select(f => new LinuxFile { Path = f.Path, Content = f.Text })
                .Concat(SystemdBootMenu.Find(image)?.Apply(changes) ?? [])
                .Concat(SyslinuxMenu.Find(image).SelectMany(m => m.Apply(changes)))
                .ToList();
    }

    private static IEnumerable<(string Path, GrubMenu Menu)> Grub(LinuxImageInfo image) => image.Texts
        .Where(t => !IsNetworkTree(t.Key) && Path.GetFileName(t.Key).ToLowerInvariant() is "grub.cfg" or "loopback.cfg")
        .OrderBy(t => Path.GetFileName(t.Key).Equals("grub.cfg", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
        .ThenBy(t => t.Key, StringComparer.Ordinal)
        .Select(t => (t.Key, Menu: new GrubMenu(t.Value)))
        .Where(m => m.Menu.HasEntries);

    /// <summary>Arborescence offerte à un serveur PXE : le support ne démarre pas par elle.</summary>
    internal static bool IsNetworkTree(string path) => path.Contains("netboot/", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Changements à faire dans chaque menu.</summary>
internal sealed class BootMenuChanges(LinuxImageInfo image, LinuxMediaContent content, LinuxMediaOptions options)
{
    public IReadOnlyList<LinuxBootEntry> Entries { get; } = content.Entries;

    public IReadOnlyList<string> Parameters { get; } = [.. content.KernelParameters, .. options.KernelParameters];

    /// <summary>Noyau principal du support, et les paramètres de ses seules entrées.</summary>
    public string? MainKernel { get; } = content.MainKernelParameters.Count > 0 ? LinuxBootMenus.Main(image)?.Kernel : null;

    public IReadOnlyList<string> MainParameters { get; } = content.MainKernelParameters;

    /// <summary>initrd chargés après celui de l'image.</summary>
    public IReadOnlyList<string> Initrds { get; } = content.Initrds;

    public IReadOnlyList<string> RemovedParameters { get; } = options.RemoveKernelParameters;

    /// <summary>L'installeur de ces images donne au système installé ce qui suit « --- » ; les autres l'ignorent.</summary>
    public bool KeepsInstalled { get; } = image.Kind is LinuxImageKind.Casper or LinuxImageKind.DebianInstaller;

    public IReadOnlyList<string> Installed { get; } = content.InstalledKernelParameters;

    public IReadOnlyList<string> RemovedInstalled { get; } = content.RemovedInstalledKernelParameters;

    public IReadOnlyList<string> RemovedEntries { get; } = [.. content.RemovedEntries, .. options.RemoveEntries];

    /// <summary>Secondes ; négatif = attend un choix, null = inchangé.</summary>
    public int? Timeout { get; } = options.MenuTimeout;

    /// <summary>Titre ou numéro, à partir de 1.</summary>
    public string? Default { get; } = string.IsNullOrWhiteSpace(options.MenuDefault) ? null : options.MenuDefault.Trim();

    public bool IsEmpty => Entries.Count == 0 && MainParameters.Count == 0 && Initrds.Count == 0 && Parameters.Count == 0 && RemovedParameters.Count == 0 && RemovedEntries.Count == 0 && Timeout is null && Default is null
        && (!KeepsInstalled || (Installed.Count == 0 && RemovedInstalled.Count == 0));

    /// <summary>Attente à écrire, ou null si celle du menu convient.</summary>
    /// <param name="current">Attente du menu, en secondes ; null s'il attend un choix.</param>
    public int? TimeoutFor(int? current) => Timeout ?? (current is null && Entries.Any(e => e.IsDefault) ? LinuxBootMenus.DefaultTimeout : null);

    /// <summary>Numéro demandé, à partir de 0, ou null si <see cref="Default"/> est un titre.</summary>
    public int? DefaultIndex => int.TryParse(Default, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) && number > 0 ? number - 1 : null;

    /// <summary>Entrée ajoutée que désigne <see cref="Default"/>, ou celle qui démarre sans intervention.</summary>
    public LinuxBootEntry? DefaultEntry => Default is null
        ? Entries.FirstOrDefault(e => e.IsDefault)
        : DefaultIndex is { } index ? Entries.ElementAtOrDefault(index) : Entries.FirstOrDefault(e => IsDefaultTitle(e.Title) || IsDefaultTitle(e.Id));

    public bool IsDefaultTitle(string title) => Default is not null && Utilities.Wildcard.IsMatch(title, Default);

    public bool IsRemoved(string title) => Utilities.Wildcard.IsMatchAny(title, RemovedEntries);

    /// <summary>Nom d'une entrée ajoutée dans un menu.</summary>
    public static string NameOf(LinuxBootEntry entry) => "ntlike-" + entry.Id;
}

/// <summary>Mot d'une ligne du noyau : son écriture dans le menu et sa valeur.</summary>
internal readonly record struct KernelWord(string Raw, string Value)
{
    public string Key => Value.IndexOf('=', StringComparison.Ordinal) is >= 0 and var at ? Value[..at] : Value;

    public bool HasValue => Value.Contains('=', StringComparison.Ordinal);
}

/// <summary>Paramètres d'une entrée : ceux du support, puis, après « --- », ceux que l'installeur donne au système installé.</summary>
internal sealed class KernelLine
{
    /// <summary>Paramètres qui se répètent : une valeur de plus ne remplace pas les autres.</summary>
    private static readonly HashSet<string> Repeated = new(StringComparer.Ordinal)
    {
        "console", "earlycon", "ip", "nameserver", "vlan", "inst.addrepo", "inst.dd", "modprobe.blacklist", "module_blacklist", "modules-load",
        "rd.break", "rd.driver.blacklist", "rd.driver.pre", "rd.driver.post", "systemd.mask", "systemd.setenv", "systemd.wants",
    };

    private readonly Func<string, string> _quote;
    private string? _separator;

    /// <param name="words">Mots de la ligne, sans le noyau.</param>
    /// <param name="quote">Écriture d'une valeur dans ce type de menu.</param>
    public KernelLine(IEnumerable<KernelWord> words, Func<string, string> quote)
    {
        _quote = quote;
        foreach (var word in words)
        {
            if (_separator is null && word.Value is "---" or "--")
            {
                _separator = word.Raw;
            }
            else
            {
                (_separator is null ? Media : Installed).Add(word);
            }
        }
    }

    public List<KernelWord> Media { get; } = [];

    public List<KernelWord> Installed { get; } = [];

    /// <param name="changes">Changements demandés.</param>
    /// <param name="kernel">Noyau de la ligne.</param>
    public KernelLine Change(BootMenuChanges changes, string? kernel)
    {
        // Un paramètre écrit après « --- » agit aussi pendant le démarrage du support.
        Remove(changes.RemovedParameters);
        Add(Media, changes.Parameters);
        if (kernel is not null && kernel == changes.MainKernel)
        {
            Add(Media, changes.MainParameters);
        }

        if (changes.KeepsInstalled)
        {
            Remove(Installed, changes.RemovedInstalled);
            Add(Installed, changes.Installed);
        }

        return this;
    }

    public void Remove(IReadOnlyList<string> patterns)
    {
        Remove(Media, patterns);
        Remove(Installed, patterns);
    }

    /// <summary>Ajoute des paramètres au support : « clé=valeur » remplace la même clé.</summary>
    public void Add(IEnumerable<string> parameters) => Add(Media, parameters);

    public override string ToString() => string.Join(' ', Media.Select(w => w.Raw)
        .Concat(_separator is not null || Installed.Count > 0 ? [_separator ?? "---"] : [])
        .Concat(Installed.Select(w => w.Raw)));

    private static void Remove(List<KernelWord> words, IReadOnlyList<string> patterns) => words.RemoveAll(w => patterns.Any(p => Utilities.Wildcard.IsMatch(w.Value, p)));

    private void Add(List<KernelWord> words, IEnumerable<string> parameters)
    {
        foreach (var word in parameters.SelectMany(Split).Select(p => new KernelWord(_quote(p), p)))
        {
            if (word.HasValue && !Repeated.Contains(word.Key))
            {
                words.RemoveAll(w => w.HasValue && w.Key == word.Key);
            }

            if (words.All(w => w.Value != word.Value))
            {
                words.Add(word);
            }
        }
    }

    /// <summary>« quiet splash » écrit sur une seule ligne compte pour deux paramètres ; des guillemets gardent leurs espaces.</summary>
    internal static IEnumerable<string> Split(string parameters)
    {
        var start = -1;
        var quoted = false;
        for (var i = 0; i <= parameters.Length; i++)
        {
            if (i < parameters.Length && (quoted || !char.IsWhiteSpace(parameters[i])))
            {
                quoted ^= parameters[i] == '"';
                start = start < 0 ? i : start;
            }
            else if (start >= 0)
            {
                yield return parameters[start..i];
                start = -1;
            }
        }
    }
}
