using System.ComponentModel;
using System.Globalization;
using Ntlike.Core.Catalog;
using Ntlike.Core.Components;
using Ntlike.Core.Execution;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Serialization;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Catalog;

/// <summary>Liste les entrées d'un catalogue.</summary>
internal sealed class CatalogListCommand(IAnsiConsole console, ErrorConsole errors) : Command<CatalogListCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<catalogue>")]
        [Description("tweaks (réglages du registre), services, appx (applications), capabilities (capacités), features (fonctionnalités), packages (paquets) ou software (logiciels).")]
        public string Kind { get; set; } = string.Empty;

        [CommandOption("-s|--search <TEXTE>")]
        [Description("Mots recherchés dans l'identifiant, le nom, la description, la catégorie, les remarques et les étiquettes (casse et accents ignorés).")]
        public string? Search { get; set; }

        [CommandOption("-c|--category <CATEGORIE>")]
        [Description("Catégorie, ou une partie de son nom (casse et accents ignorés).")]
        public string? Category { get; set; }

        [CommandOption("--build <BUILD>")]
        [Description("Ne garde que les entrées qui concernent cette build de Windows (ex. 26100).")]
        public int? Build { get; set; }

        [CommandOption("--recommended")]
        [Description("Réglages recommandés seulement (catalogue tweaks).")]
        public bool Recommended { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON (liste des entrées, avec la valeur à écrire dans un preset).")]
        public bool Json { get; set; }
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var kind = CatalogItem.ParseKind(settings.Kind);
        if (settings.Recommended && kind != CatalogKind.Tweaks)
        {
            throw new CliException(ExitCodes.InvalidArguments, "--recommended ne concerne que le catalogue tweaks.");
        }

        var all = CatalogItem.List(kind);
        var items = all.Where(i => i.Matches(settings.Search, settings.Category, settings.Build) && (!settings.Recommended || i.Recommended)).ToList();
        if (settings.Json)
        {
            console.WriteJson(items.Select(i => CatalogItemJson.Of(i, complete: false)).ToList());
            return ExitCodes.Success;
        }

        if (items.Count == 0)
        {
            errors.Console.WriteWarning("aucune entrée ne correspond aux filtres.");
            errors.Console.WriteNote($"Catégories : {string.Join(", ", all.Select(i => i.Entry.Category).OfType<string>().Distinct(StringComparer.Ordinal))}.");
            return ExitCodes.Success;
        }

        var hasReference = items.Exists(i => i.Reference is not null);
        var table = hasReference
            ? ConsoleOutput.CreateTable("Identifiant", "Nom", ReferenceTitle(kind), "Catégorie", "Risque")
            : ConsoleOutput.CreateTable("Identifiant", "Nom", "Catégorie", "Risque");
        foreach (var item in items)
        {
            var risk = new Markup($"[{CatalogItem.RiskColor(item.Entry.Risk)}]{Markup.Escape(RiskText(item))}[/]");
            Text[] start = [new(item.Entry.Id), new(item.Entry.Name)];
            Text category = new(item.Entry.Category ?? string.Empty);
            table.AddRow(hasReference ? [.. start, new Text(item.Reference ?? string.Empty), category, risk] : [.. start, category, risk]);
        }

        console.WriteFull(table);
        console.WriteRawLine(items.Count == all.Count
            ? $"{items.Count} entrées."
            : $"{items.Count} entrée(s) sur {all.Count}.");
        return ExitCodes.Success;
    }

    internal static string ReferenceTitle(CatalogKind kind) => kind switch
    {
        CatalogKind.Services => "Service",
        CatalogKind.Appx => "Application",
        CatalogKind.Capabilities => "Capacité",
        CatalogKind.Features => "Fonctionnalité",
        CatalogKind.Packages => "Paquet",
        _ => "Paquet winget",
    };

    private static string RiskText(CatalogItem item) =>
        CatalogItem.RiskLabel(item.Entry.Risk) + (item.Recommended ? " (recommandé)" : item.Protected ? " (protégé)" : string.Empty);
}

/// <summary>Affiche une entrée de catalogue et la façon de l'utiliser dans un preset.</summary>
internal sealed class CatalogShowCommand(IAnsiConsole console) : Command<CatalogShowCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<catalogue>")]
        [Description("tweaks, services, appx, capabilities, features, packages ou software.")]
        public string Kind { get; set; } = string.Empty;

        [CommandArgument(1, "<id>")]
        [Description("Identifiant de l'entrée (« ntlike catalog list »), ou son nom technique (nom du service, de l'application…).")]
        public string Id { get; set; } = string.Empty;

        [CommandOption("--json")]
        [Description("Sortie JSON (entrée complète du catalogue et valeur à écrire dans un preset).")]
        public bool Json { get; set; }
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var kind = CatalogItem.ParseKind(settings.Kind);
        var item = CatalogItem.Find(kind, settings.Id) ?? throw NotFound(kind, settings.Id);
        if (settings.Json)
        {
            console.WriteJson(CatalogItemJson.Of(item, complete: true));
            return ExitCodes.Success;
        }

        var entry = item.Entry;
        var table = ConsoleOutput.CreatePropertyTable();
        table.AddTextRow("Identifiant", entry.Id);
        table.AddTextRow("Nom", entry.Name);
        AddOptional(table, "Description", entry.Description);
        AddOptional(table, "Catégorie", entry.Category);
        table.AddTextRow("Risque", CatalogItem.RiskLabel(entry.Risk) + (item.Protected ? " — composant protégé : NTLike refuse de le supprimer" : string.Empty));
        AddOptional(table, CatalogListCommand.ReferenceTitle(kind), item.Reference);
        AddSpecific(table, entry);
        AddOptional(table, "Builds", DescribeBuilds(entry));
        AddOptional(table, "Étiquettes", string.Join(", ", entry.Tags));
        AddOptional(table, "Remarques", entry.Notes);
        console.WriteFull(table);

        if (entry is TweakEntry tweak)
        {
            WriteOperations(tweak);
        }

        if (item.PresetValues.Count > 0)
        {
            console.WriteMarkupLine($"À ajouter à la liste [bold]{item.PresetPath}[/] du preset :");
            foreach (var value in item.PresetValues)
            {
                console.WriteRawLine("  " + NtlikeJson.Serialize(value, indented: false));
            }
        }

        if (entry is CapabilityCatalogEntry { CanAdd: true, Identity: { } identity })
        {
            console.WriteMarkupLine($"Pour l'ajouter à l'image : [bold]features.addCapabilities[/] = {NtlikeJson.Serialize(identity, indented: false)}");
        }
        else if (entry is FeatureCatalogEntry { CanEnable: true } feature)
        {
            console.WriteMarkupLine($"Pour l'activer dans l'image : [bold]features.enableFeatures[/] = {NtlikeJson.Serialize(feature.FeatureName, indented: false)}");
        }

        return ExitCodes.Success;
    }

    private static CliException NotFound(CatalogKind kind, string id)
    {
        var close = CatalogItem.List(kind).Where(i => i.Matches(id.Replace('.', ' ').Replace('-', ' '), null, null)).Select(i => i.Entry.Id).Take(5).ToList();
        return new CliException(
            ExitCodes.InvalidArguments,
            $"Entrée inconnue dans le catalogue {kind.ToString().ToLowerInvariant()} : « {id} ».",
            close.Count > 0
                ? $"Entrées proches : {string.Join(", ", close)}."
                : $"Liste des entrées : ntlike catalog list {kind.ToString().ToLowerInvariant()}");
    }

    private static void AddSpecific(Table table, CatalogEntry entry)
    {
        switch (entry)
        {
            case TweakEntry tweak:
                table.AddTextRow("Recommandé", tweak.Recommended ? "oui" : "non");
                AddOptional(table, "Éditions", string.Join(", ", tweak.Editions));
                AddOptional(table, "Avertissement", tweak.ApplyWarning);
                AddOptional(table, "Incompatible avec", string.Join(", ", tweak.Conflicts));
                AddOptional(table, "Après installation", tweak.HasOnlinePart ? "une partie du réglage est appliquée par un script au premier démarrage" : null);
                break;
            case ServiceEntry service:
                AddOptional(table, "Nom affiché", service.DisplayName);
                AddOptional(table, "Démarrage par défaut (client)", StartModeLabel(service.ClientDefault));
                AddOptional(table, "Démarrage par défaut (serveur)", StartModeLabel(service.ServerDefault));
                AddOptional(table, "Démarrage suggéré", StartModeLabel(service.SuggestedStartMode));
                AddOptional(table, "Nature", service.IsDriver ? "pilote" : service.IsUserServiceTemplate ? "service par utilisateur" : null);
                break;
            case AppxCatalogEntry { RequiredByWinget: true }:
                table.AddTextRow("Dépendance", "indispensable à winget");
                break;
            case CapabilityCatalogEntry capability:
                AddOptional(table, "Identité", capability.Identity);
                AddOptional(table, "Par langue", capability.PerLanguage ? "oui" : null);
                break;
            case FeatureCatalogEntry feature:
                table.AddTextRow("État par défaut", feature.DefaultState switch
                {
                    FeatureDefaultState.Enabled => "activée",
                    FeatureDefaultState.Disabled => "désactivée",
                    FeatureDefaultState.DisabledWithPayloadRemoved => "désactivée, fichiers absents de l'image (source nécessaire)",
                    _ => "variable selon l'édition",
                });
                AddOptional(table, "Fonctionnalités dépendantes", string.Join(", ", feature.Children));
                break;
            case SoftwareCatalogEntry software:
                AddOptional(table, "Paquet Chocolatey", software.ChocolateyId);
                AddOptional(table, "Installateur officiel", software.InstallerKind is null ? null : $"{software.InstallerKind} {software.SilentArguments}".TrimEnd());
                AddOptional(table, "Site", software.Homepage);
                AddOptional(table, "À installer avant", string.Join(", ", software.Requires));
                break;
        }

        if (entry is ComponentCatalogEntry { AlternateNames.Count: > 0 } component)
        {
            table.AddTextRow("Autres noms", string.Join(", ", component.AlternateNames));
        }
    }

    private void WriteOperations(TweakEntry tweak)
    {
        Write("Opérations de registre", tweak.Operations);
        foreach (var variant in tweak.Variants)
        {
            Write($"Variante ({string.Join(", ", variant.Editions)})", variant.Operations);
        }

        void Write(string title, IReadOnlyList<RegistryOperation> operations)
        {
            if (operations.Count == 0)
            {
                return;
            }

            console.WriteRawLine(title + " :");
            foreach (var line in PlanTextRenderer.DescribeActionDetails(new Core.Planning.ApplyRegistryAction(operations)))
            {
                console.WriteRawLine("  " + line);
            }
        }
    }

    private static void AddOptional(Table table, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            table.AddTextRow(label, value);
        }
    }

    private static string? DescribeBuilds(CatalogEntry entry)
    {
        var min = entry.MinBuild?.ToString(CultureInfo.InvariantCulture);
        var max = entry.MaxBuild?.ToString(CultureInfo.InvariantCulture);
        return (min, max) switch
        {
            (null, null) => null,
            (_, null) => $"{min} et ultérieures",
            (null, _) => $"{max} et antérieures",
            _ => $"{min} à {max}",
        };
    }

    /// <summary>Libellé français d'un mode de démarrage.</summary>
    internal static string? StartModeLabel(ServiceStartMode? mode) => mode switch
    {
        null => null,
        ServiceStartMode.Boot => "démarrage (boot)",
        ServiceStartMode.System => "système",
        ServiceStartMode.Automatic => "automatique",
        ServiceStartMode.AutomaticDelayed => "automatique (différé)",
        ServiceStartMode.Manual => "manuel",
        ServiceStartMode.Disabled => "désactivé",
        _ => mode.ToString(),
    };
}
