using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Core.Components.Dependencies;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Inventory;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Image;

/// <summary>Liens d'un élément (<c>image dependencies --json</c>).</summary>
/// <param name="Kind">Nature.</param>
/// <param name="Name">Nom à écrire dans un preset, ou identifiant d'une fonction.</param>
/// <param name="Title">Nom affiché.</param>
/// <param name="Present">Présent dans l'image.</param>
/// <param name="RequiredBy">Éléments qui en ont besoin.</param>
/// <param name="DependsOn">Éléments dont il a besoin.</param>
internal sealed record DependenciesJson(DependencyKind Kind, string Name, string? Title, bool Present, IReadOnlyList<DependencyJson> RequiredBy, IReadOnlyList<DependencyJson> DependsOn);

/// <summary>Un lien.</summary>
/// <param name="Reason">Où il est écrit.</param>
/// <param name="Alternatives">Autres éléments qui rendraient le même service.</param>
internal sealed record DependencyJson(DependencyKind Kind, string Name, string? Title, bool Present, string Reason, IReadOnlyList<string>? Alternatives);

/// <summary>Élément qui ne fonctionnerait plus avec un preset.</summary>
/// <param name="Cause">Retrait en cause.</param>
internal sealed record BrokenDependencyJson(DependencyKind Kind, string Name, string? Title, string Cause);

/// <summary>Qui a besoin de quoi dans un Windows monté, et ce que casseraient les retraits d'un preset.</summary>
internal sealed class ImageDependenciesCommand(IAnsiConsole console, ErrorConsole errors, IImageInventory inventory) : AsyncCommand<ImageDependenciesCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<image>")]
        [Description("Dossier de montage ou racine d'un Windows.")]
        public string Image { get; set; } = string.Empty;

        [CommandArgument(1, "[nom]")]
        [Description("Service, tâche, application, capacité, fonctionnalité, paquet, pilote, chemin ou fonction (printing) ; une partie du nom suffit.")]
        public string? Name { get; set; }

        [CommandOption("-a|--all")]
        [Description("Liens indirects aussi.")]
        public bool All { get; set; }

        [CommandOption("-p|--preset <FICHIER>")]
        [Description("Montre plutôt ce qui ne fonctionnerait plus avec les retraits de ce preset.")]
        public string? Preset { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON.")]
        public bool Json { get; set; }

        public override ValidationResult Validate() =>
            string.IsNullOrWhiteSpace(Name) == (Preset is null) ? ValidationResult.Error("Indiquez un nom ou --preset, pas les deux.")
            : All && Preset is not null ? ValidationResult.Error("--all ne va pas avec --preset.")
            : ValidationResult.Success();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var root = HostPaths.ToAbsolute(settings.Image);
        if (!Directory.Exists(Path.Combine(root, "Windows")))
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Pas de Windows dans ce dossier : {root}", "Une image Windows se lit une fois montée : ntlike image mount.");
        }

        var preset = settings.Preset is { } file ? PresetFiles.Load(HostPaths.ToAbsolute(file)).Preset : null;
        var facts = await inventory.ReadDependenciesAsync(root, cancellationToken).ConfigureAwait(false);
        foreach (var (count, kind) in new[] { (facts.UnreadPackages, "de paquets"), (facts.UnreadApps, "d'applications") })
        {
            if (count > 0)
            {
                errors.Console.WriteNote($"{count} manifestes {kind} illisibles : leurs liens manquent.");
            }
        }

        var graph = DependencyGraph.From(facts);
        if (preset is not null)
        {
            WriteBroken(graph.Broken(DependencyGraph.RemovedBy(EffectiveRemovals.Of(preset, services: new ServiceNeeds(facts.Services))), isCut: ServiceDependencies.CutBy(preset)), settings.Json);
            return ExitCodes.Success;
        }

        var items = Find(graph, settings.Name!.Trim());
        if (items.Count == 0)
        {
            throw new CliException(ExitCodes.InvalidArguments, $"« {settings.Name.Trim()} » n'est ni dans l'image ni dans les catalogues.", "Noms possibles : ntlike image inventory.");
        }

        Write(graph, items, settings);
        return ExitCodes.Success;
    }

    /// <summary>Éléments de ce nom exact ; à défaut, ceux dont le nom ou le titre contient ces mots.</summary>
    private static IReadOnlyList<DependencyItem> Find(DependencyGraph graph, string name)
    {
        var exact = Enum.GetValues<DependencyKind>().Where(k => k != DependencyKind.File || name.Contains('\\')).SelectMany(k => graph.Find(k, name)).Distinct().ToList();
        return exact.Count > 0 ? exact : graph.Items.Where(i => i.Kind != DependencyKind.File && TextSearch.Matches(name, [i.Name, i.Title])).ToList();
    }

    private void Write(DependencyGraph graph, IReadOnlyList<DependencyItem> items, Settings settings)
    {
        var results = items.OrderBy(i => i.Kind).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).Select(i => new DependenciesJson(
            i.Kind,
            i.Name,
            i.Title,
            i.IsPresent,
            Sort(Links(graph, i, settings.All, needs: false).Select(l => Of(l.Item, l.Reason, null))),
            Sort(Links(graph, i, settings.All, needs: true).SelectMany(l => l.Needs.Count == 1 ? [Of(l.Needs[0], l.Reason, null)] : l.Needs.Select(n => Of(n, l.Reason, l.Needs.Where(o => o != n).Select(o => o.Name).ToList())))))).ToList();
        if (settings.Json)
        {
            console.WriteJson(results);
            return;
        }

        foreach (var item in results)
        {
            console.WriteMarkupLine($"[bold]{Markup.Escape(item.Name)}[/] ({DependencyItem.KindLabel(item.Kind).ToLowerInvariant()}{(item.Present ? string.Empty : ", absent de l'image")})");
            if (item.RequiredBy.Count + item.DependsOn.Count == 0)
            {
                console.WriteRawLine("Aucun lien.");
                continue;
            }

            var table = ConsoleOutput.CreateTable("Sens", "Type", "Nom", "Titre", "Origine");
            foreach (var (direction, links) in new[] { ("Nécessaire à", item.RequiredBy), ("Dépend de", item.DependsOn) })
            {
                foreach (var link in links)
                {
                    var origin = link.Alternatives is { Count: > 0 } others ? $"{link.Reason} (ou {string.Join(", ", others)})" : link.Reason;
                    table.AddTextRow(direction, DependencyItem.KindLabel(link.Kind), link.Name, link.Title, link.Present ? origin : origin + ", absent");
                }
            }

            console.WriteFull(table);
        }
    }

    private static IEnumerable<DependencyLink> Links(DependencyGraph graph, DependencyItem item, bool all, bool needs)
    {
        if (!all)
        {
            return needs ? graph.DependsOn([item]) : graph.RequiredBy([item]);
        }

        var reached = (needs ? graph.AllNeeds([item]) : graph.AllDependents([item])).Append(item);
        return needs ? graph.DependsOn(reached) : graph.RequiredBy(reached);
    }

    private static DependencyJson Of(DependencyItem item, string reason, IReadOnlyList<string>? alternatives) =>
        new(item.Kind, item.Name, item.Title, item.IsPresent, reason, alternatives);

    private static List<DependencyJson> Sort(IEnumerable<DependencyJson> links) =>
        links.DistinctBy(l => (l.Kind, l.Name)).OrderBy(l => l.Kind).ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ToList();

    private void WriteBroken(IReadOnlyList<BrokenDependency> broken, bool json)
    {
        var sorted = broken.Where(b => b.Item.Kind != DependencyKind.File).OrderBy(b => b.Item.Kind).ThenBy(b => b.Item.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (json)
        {
            console.WriteJson(sorted.Select(b => new BrokenDependencyJson(b.Item.Kind, b.Item.Name, b.Item.Title, b.Cause.Name)).ToList());
            return;
        }

        if (sorted.Count == 0)
        {
            console.WriteRawLine("Rien de ce qui reste n'a besoin de ce qui est retiré.");
            return;
        }

        var table = ConsoleOutput.CreateTable("Type", "Ne fonctionnera plus", "Titre", "Sans");
        foreach (var (item, cause) in sorted)
        {
            table.AddTextRow(DependencyItem.KindLabel(item.Kind), item.Name, item.Title, cause.Name);
        }

        console.WriteFull(table);
    }
}
