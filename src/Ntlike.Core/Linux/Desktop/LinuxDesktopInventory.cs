using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Desktop;

/// <summary>Élément nommé d'un système : identifiant écrit dans le preset et nom affiché.</summary>
public sealed record LinuxNamedItem(string Id, string Name);

/// <summary>Ce qu'un système Linux propose à son bureau, lu sans l'exécuter.</summary>
public sealed record LinuxDesktopInventory
{
    private const string ApplicationsFolder = "/usr/share/applications";

    /// <summary>Environnements présents (<c>gnome</c>), d'après <see cref="LinuxDesktopModule.Environments"/>.</summary>
    public IReadOnlyList<string> Environments { get; init; } = [];

    /// <summary>Sessions de l'écran de connexion (<c>ubuntu</c>, <c>plasma</c>).</summary>
    public IReadOnlyList<LinuxNamedItem> Sessions { get; init; } = [];

    /// <summary>Thèmes des fenêtres.</summary>
    public IReadOnlyList<string> Themes { get; init; } = [];

    /// <summary>Thèmes d'icônes, sans ceux qui ne contiennent que des pointeurs.</summary>
    public IReadOnlyList<string> IconThemes { get; init; } = [];

    /// <summary>Applications visibles dans le menu (<c>firefox.desktop</c>), triées par nom.</summary>
    public IReadOnlyList<LinuxNamedItem> Applications { get; init; } = [];

    /// <summary>Programmes lancés à chaque ouverture de session (<c>update-notifier.desktop</c>), sans ceux qu'une image a déjà arrêtés.</summary>
    public IReadOnlyList<LinuxNamedItem> Autostart { get; init; } = [];

    /// <summary>Types de fichiers que ces applications ouvrent.</summary>
    public IReadOnlyList<string> MimeTypes { get; init; } = [];

    /// <summary>Images de fond.</summary>
    public IReadOnlyList<string> Backgrounds { get; init; } = [];

    /// <summary>Comptes d'utilisateurs.</summary>
    public IReadOnlyList<string> Accounts { get; init; } = [];

    /// <param name="language">Langue des noms (<c>fr</c>) ; à défaut, celui du fichier.</param>
    public static LinuxDesktopInventory Read(ILinuxRoot root, string language = "fr", CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(root);
        var applications = new List<LinuxNamedItem>();
        var types = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var folder in new[] { ApplicationsFolder, "/usr/local/share/applications", "/var/lib/snapd/desktop/applications", "/var/lib/flatpak/exports/share/applications" })
        {
            foreach (var entry in root.List(folder).Where(e => e.Name.EndsWith(".desktop", StringComparison.Ordinal)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var values = ReadDesktopFile(root, folder + "/" + entry.Name);
                types.UnionWith((values.GetValueOrDefault("MimeType") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                if (values.GetValueOrDefault("NoDisplay") != "true" && values.GetValueOrDefault("Hidden") != "true" && !applications.Exists(a => a.Id == entry.Name))
                {
                    applications.Add(new LinuxNamedItem(entry.Name, NameOf(values, language) ?? entry.Name));
                }
            }
        }

        return new LinuxDesktopInventory
        {
            Environments = LinuxDesktopModule.Environments.Select(e => e.Id).Where(id => Programs(id).Any(p => root.Find("/usr/bin/" + p) is not null)).ToList(),
            Sessions = new[] { "/usr/share/wayland-sessions", "/usr/share/xsessions" }
                .SelectMany(folder => root.List(folder).Where(e => e.Name.EndsWith(".desktop", StringComparison.Ordinal))
                    .Select(e => new LinuxNamedItem(e.Name[..^".desktop".Length], NameOf(ReadDesktopFile(root, folder + "/" + e.Name), language) ?? e.Name)))
                .DistinctBy(s => s.Id, StringComparer.Ordinal)
                .ToList(),
            Themes = Folders(root, "/usr/share/themes", f => new[] { "gtk-3.0", "gtk-4.0", "gtk-2.0", "xfwm4", "metacity-1", "cinnamon" }.Any(k => root.Find($"{f}/{k}") is not null)
                || root.Find(f + "/index.theme") is not null),
            IconThemes = Folders(root, "/usr/share/icons", f => root.ReadText(f + "/index.theme")?.Contains("\nDirectories=", StringComparison.Ordinal) == true),
            Applications = [.. applications.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)],
            Autostart = ReadAutostart(root, language),
            MimeTypes = [.. types],
            Backgrounds = new[] { "/usr/share/backgrounds", "/usr/share/wallpapers" }.SelectMany(f => root.Walk(f))
                .Where(e => e.Entry.Type != LinuxEntryType.Directory && LinuxDesktopModule.IsPicture(e.Path)).Select(e => e.Path).Take(200).Order(StringComparer.Ordinal).ToList(),
            Accounts = (root.ReadText("/etc/passwd") ?? string.Empty).Split('\n').Select(l => l.Split(':'))
                .Where(p => p.Length > 3 && int.TryParse(p[2], out var id) && id is >= 1000 and < 60000).Select(p => p[0]).ToList(),
        };
    }

    /// <summary>Dossiers de l'ouverture de session, celui qui l'emporte d'abord ; les mêmes que <c>ntl_desktop_autostart_stop</c>.</summary>
    private static List<LinuxNamedItem> ReadAutostart(ILinuxRoot root, string language)
    {
        var folders = root.List("/etc/xdg").Where(e => e.Type is LinuxEntryType.Directory or LinuxEntryType.Link).Select(e => $"/etc/xdg/{e.Name}/autostart").Order(StringComparer.Ordinal)
            .Concat(["/etc/xdg/autostart", "/usr/etc/xdg/autostart", "/usr/local/share/gnome/autostart", "/usr/share/gnome/autostart", "/usr/local/share/mate/autostart", "/usr/share/mate/autostart", "/etc/skel/.config/autostart"]);
        return folders.SelectMany(folder => root.List(folder).Where(e => e.Name.EndsWith(".desktop", StringComparison.Ordinal)).Select(e => (e.Name, Path: folder + "/" + e.Name)))
            .DistinctBy(e => e.Name, StringComparer.Ordinal)
            .Select(e => (e.Name, Values: ReadDesktopFile(root, e.Path)))
            .Where(e => e.Values.GetValueOrDefault("Hidden") != "true")
            .Select(e => new LinuxNamedItem(e.Name, NameOf(e.Values, language) ?? e.Name))
            .OrderBy(e => e.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Programmes dont la présence prouve celle d'un environnement ; les mêmes que <c>ntl_desktop_present</c>.</summary>
    private static string[] Programs(string environment) => environment switch
    {
        "gnome" => ["gnome-shell"],
        "kde" => ["plasmashell"],
        "xfce" => ["xfce4-session"],
        "cinnamon" => ["cinnamon-session", "cinnamon"],
        "mate" => ["mate-session"],
        "lxqt" => ["lxqt-session"],
        "budgie" => ["budgie-panel", "budgie-desktop"],
        _ => [],
    };

    private static List<string> Folders(ILinuxRoot root, string folder, Func<string, bool> accepts) =>
        root.List(folder).Where(e => e.Type is LinuxEntryType.Directory or LinuxEntryType.Link).Select(e => e.Name).Where(n => accepts(folder + "/" + n)).Order(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Clés du groupe <c>[Desktop Entry]</c>.</summary>
    private static Dictionary<string, string> ReadDesktopFile(ILinuxRoot root, string path)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var isEntry = false;
        foreach (var line in (root.ReadText(path) ?? string.Empty).Split('\n'))
        {
            var text = line.Trim();
            if (text.StartsWith('['))
            {
                isEntry = text == "[Desktop Entry]";
            }
            else if (isEntry && !text.StartsWith('#') && text.IndexOf('=', StringComparison.Ordinal) is var equal and > 0)
            {
                values.TryAdd(text[..equal].TrimEnd(), text[(equal + 1)..].TrimStart());
            }
        }

        return values;
    }

    private static string? NameOf(Dictionary<string, string> values, string language) => values.GetValueOrDefault($"Name[{language}]") ?? values.GetValueOrDefault("Name");
}
