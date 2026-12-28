using System.Globalization;
using Ntlike.Cli.Planning;
using Ntlike.Core.Linux.Desktop;
using Ntlike.Core.Linux.Devices;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Kernel;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Services;
using Ntlike.Core.Linux.Settings;

namespace Ntlike.Cli.Commands.Image;

/// <summary>Contenu d'un système d'une image Linux, lu sans la monter ni l'extraire.</summary>
internal sealed class LinuxInventory(ILinuxRootReader reader)
{
    /// <param name="Name">Nom de <c>--only</c>.</param>
    /// <param name="Title">Titre du tableau.</param>
    /// <param name="IsDefault">Montrée sans <c>--only</c>.</param>
    private sealed record Section(string Name, string Title, bool IsDefault, Func<Contents, IEnumerable<ImageItemJson>> Read);

    /// <summary>Section des fichiers, choisie aussi par <c>--path</c>.</summary>
    private const string Files = "files";

    /// <summary>Section du support, la seule qu'un simple installeur ait.</summary>
    private const string Media = "media";

    private static readonly Section[] Sections =
    [
        new("packages", "Paquets", true, c => c.Packages.Packages.Select(p => new ImageItemJson(
            "package", p.Name, p.Summary, p.IsHeld ? "held" : p.IsEssential || p.IsRequired ? "required" : p.IsAutomatic ? "automatic" : "requested", p.Version, p.Size, p.Section))),
        new("apps", "Applications", true, c => c.Packages.Applications.Select(a => new ImageItemJson("app", a.Id, a.Name, a.IsHidden ? "hidden" : null, null, null, a.Package ?? a.Snap))),
        new("snaps", "Snaps", true, c => c.Packages.Snaps.Select(s => new ImageItemJson("snap", s.Name, null, s.IsSeeded ? "seeded" : "installed", s.Revision, s.Size, Join(s.Channel, s.IsClassic ? "classic" : null)))),
        new("flatpaks", "Flatpak", true, c => c.Packages.Flatpaks.Select(f => new ImageItemJson("flatpak", f.Id, f.Name, f.IsRuntime ? "runtime" : null, f.Branch, f.Size, f.Runtime))),
        new("repositories", "Dépôts", true, c => LinuxRepositoryInventory.Read(c.Root, c.Cancellation).Select(r => new ImageItemJson(
            "repository", r.Pattern, r.Name, r.IsEnabled ? "enabled" : "disabled", null, null, Join(r.Address, string.Join(' ', r.Suites), string.Join(' ', r.Components))))),
        new("services", "Services", true, c => c.Services.Units.Select(u => new ImageItemJson("service", u.Name, u.Description, Camel(u.State), null, null, u.Package))),
        new("users", "Comptes", true, c => Lines(c.Root, "/etc/passwd", 7).Select(f => new ImageItemJson("user", f[0], f[4].Split(',')[0], null, null, null, Join("uid " + f[2], f[5], f[6])))),
        new("groups", "Groupes", true, c => Lines(c.Root, "/etc/group", 4).Select(f => new ImageItemJson("group", f[0], null, null, null, null, Join("gid " + f[2], f[3].Replace(",", ", ", StringComparison.Ordinal))))),
        new("settings", "Réglages du catalogue", true, ReadSettings),
        new("kernel", "Noyau", true, c => c.Kernel.Versions.Select(v => new ImageItemJson("kernel", v, null, null, null, null, null))
            .Concat(c.Kernel.Parameters.Select(p => new ImageItemJson("kernelParameter", p, null, null, null, null, "paramètre")))),
        new("desktop", "Bureau", true, ReadDesktop),
        new("modules", "Modules du noyau", false, c => c.Kernel.Modules.Select(m => new ImageItemJson("module", m, null, null, null, null, null))),
        new("dconf", "Clés dconf", false, c => LinuxDconfCatalog.Read(c.Root, c.Cancellation).Select(k => new ImageItemJson("dconf", k.Key, k.Summary, null, null, null, k.Default))),
        new("printers", "Modèles d'imprimantes", false, c => LinuxPrinterInventory.Read(c.Root, c.Cancellation).Select(p => new ImageItemJson("printer", p.Id, p.Name, null, null, null, null))),
        new(Files, "Fichiers", false, ReadFiles),
        new(Media, "Support", false, _ => []),
    ];

    /// <summary>Noms acceptés par <c>--only</c>.</summary>
    public static IEnumerable<string> Names => Sections.Select(s => s.Name);

    /// <summary>Lecture partagée par les sections : paquets, unités et noyau ne sont lus qu'une fois.</summary>
    private sealed class Contents(ILinuxRoot root, ImageInventoryCommand.Settings settings, CancellationToken cancellation)
    {
        private readonly Lazy<LinuxPackageInventory> _packages = new(() => LinuxPackageInventory.Read(root, settings.Language ?? "fr", cancellation));
        private readonly Lazy<LinuxServiceInventory> _services = new(() => LinuxServiceInventory.Read(root, cancellation));
        private readonly Lazy<LinuxKernelInventory> _kernel = new(() => LinuxKernelInventory.Read(root, cancellation));

        public ILinuxRoot Root => root;

        public ImageInventoryCommand.Settings Settings => settings;

        public CancellationToken Cancellation => cancellation;

        public LinuxPackageInventory Packages => _packages.Value;

        public LinuxServiceInventory Services => _services.Value;

        public LinuxKernelInventory Kernel => _kernel.Value;
    }

    /// <summary>Sections demandées, dans l'ordre d'affichage.</summary>
    /// <param name="source">Fichier ou dossier de l'image.</param>
    /// <param name="image">Image reconnue.</param>
    /// <param name="settings">Options de la commande.</param>
    /// <param name="note">Reçoit le nom du système lu quand l'image en a plusieurs.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="CliException">Système absent, ou image sans système à lire.</exception>
    public async Task<IReadOnlyList<(string Title, IEnumerable<ImageItemJson> Items)>> ReadAsync(
        string source, LinuxImageInfo image, ImageInventoryCommand.Settings settings, Action<string> note, CancellationToken cancellationToken)
    {
        var names = settings.Names;
        if (names.FirstOrDefault(n => !Names.Contains(n, StringComparer.OrdinalIgnoreCase)) is { } unknown)
        {
            throw new CliException(ExitCodes.InvalidArguments, $"--only : « {unknown} » n'existe pas pour Linux.", $"Valeurs : {string.Join(", ", Names)}.");
        }

        var sections = Sections.Where(s => names.Count == 0 && settings.Path is null ? s.IsDefault : names.Contains(s.Name) || (s.Name == Files && settings.Path is not null)).ToList();
        var found = new List<(string, IEnumerable<ImageItemJson>)>();
        if (sections.Exists(s => s.Name != Media))
        {
            var target = Target(image, settings, source);
            var root = await reader.OpenAsync(source, image, target, cancellationToken).ConfigureAwait(false)
                ?? throw new CliException(ExitCodes.InvalidArguments, "Cette image ne contient pas de système à lire.", "Contenu du support : --only media.");
            using (root)
            {
                if (image.Variants.Count > 1 || LinuxTargets.HasLive(image))
                {
                    note("Système : " + target.Name);
                }

                var contents = new Contents(root, settings, cancellationToken);
                found.AddRange(sections.Where(s => s.Name != Media).Select(s => (s.Title, (IEnumerable<ImageItemJson>)s.Read(contents).ToList())));
            }
        }

        if (sections.Find(s => s.Name == Media) is { } media)
        {
            found.Add((media.Title, LinuxMediaContents.Read(source, cancellationToken).Select(e => new ImageItemJson("media", e.Path, null, e.IsFolder ? "directory" : "file", null, e.IsFolder ? null : e.Size, null))));
        }

        return found;
    }

    /// <summary>Système lu : la session live, la variante demandée, sinon celle par défaut.</summary>
    private static LinuxTarget Target(LinuxImageInfo image, ImageInventoryCommand.Settings settings, string source)
    {
        var options = new LinuxImageOptions { ModifyLive = settings.Live };
        if (settings.Live)
        {
            // Sans session à part, le système installé est celui de la session.
            return LinuxTargets.Of(image, options)[^1];
        }

        if (settings.Language is { } language)
        {
            options.Languages.Add(language);
        }

        var variant = settings.Index is { } name ? LinuxImages.Select(image, [name], source)[0] : image.Variants.FirstOrDefault(v => v.IsDefault) ?? image.Variants.FirstOrDefault();
        if (variant is not null)
        {
            options.Variants.Add(variant.Id);
        }

        return LinuxTargets.Of(image, options)[0];
    }

    private static IEnumerable<ImageItemJson> ReadSettings(Contents contents)
    {
        var settings = new LinuxSettingReader(contents.Root, contents.Services);
        foreach (var setting in LinuxSettingCatalog.Default.Settings)
        {
            contents.Cancellation.ThrowIfCancellationRequested();
            var reading = settings.Read(setting);
            if (reading.State != LinuxSettingState.Irrelevant)
            {
                yield return new ImageItemJson("setting", setting.Id, setting.Name, Camel(reading.State), null, null, reading.Value);
            }
        }
    }

    private static IEnumerable<ImageItemJson> ReadDesktop(Contents contents)
    {
        var desktop = LinuxDesktopInventory.Read(contents.Root, contents.Settings.Language ?? "fr", contents.Cancellation);
        return desktop.Environments.Select(e => Item("environment", e, "environnement"))
            .Concat(desktop.Sessions.Select(s => new ImageItemJson("session", s.Id, s.Name, null, null, null, "session")))
            .Concat(desktop.Themes.Select(t => Item("theme", t, "thème")))
            .Concat(desktop.IconThemes.Select(t => Item("iconTheme", t, "thème d'icônes")))
            .Concat(desktop.Autostart.Select(a => new ImageItemJson("autostart", a.Id, a.Name, null, null, null, "à l'ouverture de session")))
            .Concat(desktop.Backgrounds.Select(b => Item("background", b, "fond d'écran")));

        static ImageItemJson Item(string kind, string name, string detail) => new(kind, name, null, null, null, null, detail);
    }

    /// <summary>Contenu d'un dossier ; avec <c>--search</c>, celui de ses sous-dossiers aussi.</summary>
    private static IEnumerable<ImageItemJson> ReadFiles(Contents contents)
    {
        var path = "/" + (contents.Settings.Path ?? string.Empty).Trim().Trim('/');
        var folder = contents.Root.Find(path) ?? throw new CliException(ExitCodes.InvalidArguments, $"Absent de l'image : {path}");
        if (folder.Type != LinuxEntryType.Directory)
        {
            return [Item(path, folder)];
        }

        var below = path.TrimEnd('/');
        return contents.Settings.Search is null
            ? contents.Root.List(path).Select(e => Item($"{below}/{e.Name}", e))
            : contents.Root.Walk(path).Select(e => Item(e.Path, e.Entry));

        static ImageItemJson Item(string path, LinuxEntry entry) => new(
            "file", path, null, Camel(entry.Type), null, entry.Type == LinuxEntryType.File ? entry.Size : null,
            entry.LinkTarget is { } target ? "-> " + target : string.Create(CultureInfo.InvariantCulture, $"{Convert.ToString(entry.Mode & 0xFFF, 8).PadLeft(4, '0')} {entry.Owner}:{entry.Group}"));
    }

    /// <summary>Lignes complètes d'un fichier de comptes ; les mots de passe, eux, sont dans <c>/etc/shadow</c>.</summary>
    private static IEnumerable<string[]> Lines(ILinuxRoot root, string file, int fields) =>
        (root.ReadText(file) ?? string.Empty).Split('\n').Select(l => l.Trim().Split(':')).Where(f => f.Length >= fields && f[0].Length > 0);

    private static string Camel<T>(T value) where T : struct, Enum => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    private static string? Join(params string?[] parts) => string.Join(", ", parts.Where(p => !string.IsNullOrWhiteSpace(p))) is { Length: > 0 } text ? text : null;
}
