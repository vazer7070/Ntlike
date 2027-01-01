using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using Ntlike.Cli.Commands.Catalog;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Image;

/// <summary>Élément présent dans une image (<c>image inventory --json</c>).</summary>
/// <param name="Kind">
/// Windows : <c>app</c>, <c>capability</c>, <c>feature</c>, <c>package</c>, <c>service</c>, <c>task</c>, <c>driver</c>, <c>systemApp</c> ou <c>answerFile</c>.
/// Linux : celles des sections de <see cref="LinuxInventory"/>.
/// </param>
/// <param name="Name">Nom à écrire dans un preset.</param>
/// <param name="Title">Nom affiché.</param>
/// <param name="State">État ou mode de démarrage.</param>
/// <param name="Version">Version.</param>
/// <param name="SizeBytes">Taille.</param>
/// <param name="Detail">Programme d'un service ou d'une tâche, classe et éditeur d'un pilote, nom complet d'une application.</param>
internal sealed record ImageItemJson(string Kind, string Name, string? Title, string? State, string? Version, long? SizeBytes, string? Detail);

/// <summary>Contenu d'un Windows monté ou d'une image Linux : tout ce qu'un preset peut retirer ou modifier.</summary>
internal sealed class ImageInventoryCommand(IAnsiConsole console, ErrorConsole errors, IHostEnvironment host, IDismService dism, IImageInventory inventory, LinuxInventory linux)
    : AsyncCommand<ImageInventoryCommand.Settings>
{
    private sealed record Section(string Name, string Title, bool NeedsDism, Func<ImageInventoryCommand, string, CancellationToken, Task<IEnumerable<ImageItemJson>>> Read);

    private static readonly Section[] Sections =
    [
        new("apps", "Applications", true, async (c, root, ct) => (await c.Dism.GetProvisionedAppxAsync(ImageRef(root), ct).ConfigureAwait(false))
            .Select(a => new ImageItemJson("app", a.DisplayName, null, null, a.Version, null, a.PackageName))),
        new("capabilities", "Fonctionnalités à la demande", true, async (c, root, ct) => (await c.Dism.GetCapabilitiesAsync(ImageRef(root), ct).ConfigureAwait(false))
            .Select(a => new ImageItemJson("capability", a.Name, null, Camel(a.State), null, null, null))),
        new("features", "Fonctionnalités Windows", true, async (c, root, ct) => (await c.Dism.GetFeaturesAsync(ImageRef(root), ct).ConfigureAwait(false))
            .Select(a => new ImageItemJson("feature", a.Name, null, Camel(a.State), null, null, null))),
        new("packages", "Paquets", false, async (c, root, ct) => (await c.Inventory.GetPackagesAsync(root, ct).ConfigureAwait(false))
            .Select(p => new ImageItemJson("package", p.Identity, null, PackageState(p.State), null, null, p.IsHidden ? "hidden" : null))),
        new("services", "Services et pilotes de service", false, async (c, root, ct) => (await c.Inventory.GetServicesAsync(root, ct).ConfigureAwait(false))
            .Select(s => new ImageItemJson("service", s.Name, s.DisplayName, s.StartMode is { } mode ? Camel(mode) : null, null, null, s.ServiceDll ?? s.ImagePath))),
        new("tasks", "Tâches planifiées", false, async (c, root, ct) => (await c.Inventory.GetTasksAsync(root, ct).ConfigureAwait(false))
            .Select(t => new ImageItemJson("task", t.Path, null, t.Enabled ? "enabled" : "disabled", null, null, t.Action))),
        new("drivers", "Pilotes", false, async (c, root, ct) => (await c.Inventory.GetDriversAsync(root, ct).ConfigureAwait(false))
            .Select(d => new ImageItemJson("driver", d.PublishedName ?? d.InfName, d.IsInbox ? null : d.InfName, d.IsInbox ? "inbox" : "added", d.Version, d.SizeBytes, Join(d.ClassName, d.Provider)))),
        new("system-apps", "Applications système", false, async (c, root, ct) => (await c.Inventory.GetSystemAppsAsync(root, ct).ConfigureAwait(false))
            .Select(a => new ImageItemJson("systemApp", a.FolderName, a.DisplayName, null, a.Version, a.SizeBytes, Join(a.PackageFullName, a.Applications.Count == 0 ? null : string.Join(", ", a.Applications))))),
        new("answer-files", "Fichiers de réponses", false, (_, root, _) => Task.FromResult(AnswerFiles(root))),
    ];

    private static IEnumerable<ImageItemJson> AnswerFiles(string root)
    {
        string Local(string file) => Path.Combine(root, file.Replace('\\', Path.DirectorySeparatorChar));
        return ImageAnswerFiles.Find(f => File.Exists(Local(f)))
            .Select(f => new ImageItemJson("answerFile", f, null, null, null, null, SMode.IsRequiredBy(PhysicalPlanInputs.Instance.TryReadText(Local(f))) ? "mode S" : null));
    }

    private static string? PackageState(int? state) => state switch
    {
        ImageCbsPackageInfo.InstalledState => Camel(InstallState.Installed),
        ImageCbsPackageInfo.InstallPendingState => Camel(InstallState.InstallPending),
        _ => state?.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>Le Windows démarré se lit avec <c>/Online</c> : DISM refuse sa racine.</summary>
    private static DismImageRef ImageRef(string root) =>
        OperatingSystem.IsWindows() && WinPath.EqualsPath(root, Path.GetPathRoot(Environment.SystemDirectory)) ? DismImageRef.Online : DismImageRef.Offline(root);

    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<image>")]
        [Description("Dossier de montage ou racine d'un Windows, image Linux.")]
        public string Image { get; set; } = string.Empty;

        [CommandOption("--only <LISTE>")]
        [Description("Windows : apps, capabilities, features, packages, services, tasks, drivers, system-apps, answer-files. Linux : packages, apps, snaps, flatpaks, repositories, services, users, groups, settings, kernel, desktop, modules, dconf, printers, files, media. Répétable.")]
        public string[] Only { get; set; } = [];

        [CommandOption("-i|--index <VARIANTE>")]
        [Description("Linux : système à lire (numéro, identifiant ou nom). Par défaut : celui que l'image propose.")]
        public string? Index { get; set; }

        [CommandOption("--live")]
        [Description("Linux : lit la session live.")]
        public bool Live { get; set; }

        [CommandOption("--language <LANGUE>")]
        [Description("Linux : couche de cette langue et noms traduits. Par défaut : fr pour les noms.")]
        public string? Language { get; set; }

        [CommandOption("--path <CHEMIN>")]
        [Description("Linux : contenu de ce dossier ; avec --search, de ses sous-dossiers aussi.")]
        public string? Path { get; set; }

        [CommandOption("--search <TEXTE>")]
        [Description("Nom, titre ou détail qui contient ce texte.")]
        public string? Search { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON.")]
        public bool Json { get; set; }

        internal HashSet<string> Names => Only.SelectMany(o => o.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        public override ValidationResult Validate() =>
            Names.FirstOrDefault(n => !Sections.Select(s => s.Name).Concat(LinuxInventory.Names).Contains(n, StringComparer.OrdinalIgnoreCase)) is { } unknown
                ? ValidationResult.Error($"--only : « {unknown} » inconnu. Valeurs : {string.Join(", ", Sections.Select(s => s.Name).Union(LinuxInventory.Names))}.")
                : Live && Index is not null ? ValidationResult.Error("--live et --index s'excluent.")
                : ValidationResult.Success();
    }

    private IDismService Dism => dism;

    private IImageInventory Inventory => inventory;

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var root = HostPaths.ToAbsolute(settings.Image);
        if (!Directory.Exists(Path.Combine(root, "Windows")))
        {
            if (LinuxImages.Read(host, root, cancellationToken) is { } image)
            {
                Write(await linux.ReadAsync(root, image, settings, errors.Console.WriteNote, cancellationToken).ConfigureAwait(false), settings);
                return ExitCodes.Success;
            }

            throw Directory.Exists(root)
                ? new CliException(ExitCodes.InvalidArguments, $"Ni Windows ni Linux dans ce dossier : {root}")
                : new CliException(ExitCodes.InvalidArguments, $"Ce n'est pas une image Linux : {root}", "Une image Windows se lit une fois montée : ntlike image mount.");
        }

        var names = settings.Names;
        if (names.FirstOrDefault(n => !Sections.Any(s => s.Name.Equals(n, StringComparison.OrdinalIgnoreCase))) is { } unknown)
        {
            throw new CliException(ExitCodes.InvalidArguments, $"--only : « {unknown} » n'existe pas pour Windows.", $"Valeurs : {string.Join(", ", Sections.Select(s => s.Name))}.");
        }

        var sections = Sections.Where(s => names.Count == 0 || names.Contains(s.Name)).ToList();
        if (sections.Any(s => s.NeedsDism) && !(host.IsWindows && host.Elevation.IsElevated))
        {
            if (names.Count > 0)
            {
                host.RequireElevatedWindows("La lecture des applications et des fonctionnalités", null);
            }

            sections.RemoveAll(s => s.NeedsDism);
            errors.Console.WriteWarning("applications et fonctionnalités non lues : DISM demande Windows et un administrateur.");
        }

        var found = new List<(string, IEnumerable<ImageItemJson>)>();
        foreach (var section in sections)
        {
            try
            {
                found.Add((section.Title, (await section.Read(this, root, cancellationToken).ConfigureAwait(false)).ToList()));
            }
            catch (DismException ex) when (found.Count > 0 || section != sections[^1])
            {
                // Server Core n'a pas toutes les listes de DISM, un ancien Windows non plus : le reste se lit.
                errors.Console.WriteWarning($"{section.Title} : {ex.Message}");
            }
        }

        Write(found, settings);
        return ExitCodes.Success;
    }

    private void Write(IEnumerable<(string Title, IEnumerable<ImageItemJson> Items)> sections, Settings settings)
    {
        var all = new List<ImageItemJson>();
        foreach (var (title, read) in sections)
        {
            var items = read
                .Where(i => TextSearch.Matches(settings.Search, [i.Name, i.Title, i.Detail]))
                .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (settings.Json)
            {
                all.AddRange(items);
            }
            else if (items.Count > 0)
            {
                Write(title, items);
            }
        }

        if (settings.Json)
        {
            console.WriteJson(all);
        }
    }

    private void Write(string title, List<ImageItemJson> items)
    {
        console.WriteMarkupLine($"[bold]{title}[/] ({items.Count})");
        (string Header, Func<ImageItemJson, string?> Value)[] columns =
        [
            ("Nom", i => i.Name), ("Titre", i => i.Title), ("État", i => Label(i.State)), ("Version", i => i.Version),
            ("Taille", i => i.SizeBytes is { } size ? SizeText.Format(size) : null), ("Détail", i => i.Kind == "app" ? null : i.Detail == "hidden" ? "masqué" : i.Detail),
        ];
        var shown = columns.Where(c => items.Any(i => !string.IsNullOrEmpty(c.Value(i)))).ToList();
        var table = ConsoleOutput.CreateTable(shown.Select(c => c.Header).ToArray());
        foreach (var item in items)
        {
            table.AddTextRow(shown.Select(c => c.Value(item)).ToArray());
        }

        console.WriteFull(table);
    }

    private static string Camel<T>(T value) where T : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    private static string? Join(params string?[] parts) => string.Join(", ", parts.Where(p => !string.IsNullOrWhiteSpace(p))) is { Length: > 0 } text ? text : null;

    private static string? Label(string? state) => state switch
    {
        null => null,
        "enabled" => "activé",
        "disabled" => "désactivé",
        "disabledWithPayloadRemoved" => "désactivé, fichiers retirés",
        "enablePending" => "activation en attente",
        "disablePending" => "désactivation en attente",
        "installed" => "installé",
        "notPresent" => "absent",
        "staged" => "préparé",
        "installPending" => "installation en attente",
        "uninstallPending" => "désinstallation en attente",
        "superseded" => "remplacé",
        "partiallyInstalled" => "partiellement installé",
        "removed" => "retiré",
        "held" => "retenu",
        "required" => "indispensable",
        "automatic" => "dépendance",
        "requested" => "demandé",
        "hidden" => "masquée",
        "seeded" => "préinstallé",
        "runtime" => "environnement",
        "static" => "à la demande",
        "masked" => "bloqué",
        "applied" => "appliqué",
        "notApplied" => "non appliqué",
        "directory" => "dossier",
        "file" => "fichier",
        "link" => "lien",
        "other" => "autre",
        "unknown" => "inconnu",
        "inbox" => "Windows",
        "added" => "ajouté",
        _ => Enum.TryParse<ServiceStartMode>(state, ignoreCase: true, out var mode) && Enum.IsDefined(mode) && !int.TryParse(state, out _) ? CatalogShowCommand.StartModeLabel(mode) : "état " + state,
    };
}
