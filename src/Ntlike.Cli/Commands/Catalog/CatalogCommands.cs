using System.ComponentModel;
using System.Globalization;
using Ntlike.Core.Catalog;
using Ntlike.Core.Catalog.Linux;
using Ntlike.Core.Components;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Services;
using Ntlike.Core.Linux.Settings;
using Ntlike.Core.Linux.Software;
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
    internal const string DistributionHelp = "Catalogues Linux : système visé, version comprise au besoin (« debian », « ubuntu 24.04 »).";

    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<catalogue>")]
        [Description("tweaks, services, appx, capabilities, features, packages, software, protections, linux-settings, linux-services, linux-remove, linux-install, linux-repositories ou linux-software.")]
        public string Kind { get; set; } = string.Empty;

        [CommandOption("--search <TEXTE>")]
        [Description("Entrées qui contiennent ces mots.")]
        public string? Search { get; set; }

        [CommandOption("--category <CATEGORIE>")]
        [Description("Catégorie, ou une partie de son nom (casse et accents ignorés).")]
        public string? Category { get; set; }

        [CommandOption("--build <NUMERO>")]
        [Description("Ne garde que les entrées qui concernent cette build de Windows (ex. 26100).")]
        public int? Build { get; set; }

        [CommandOption("--distribution <NOM>")]
        [Description(DistributionHelp)]
        public string? Distribution { get; set; }

        [CommandOption("--recommended")]
        [Description("Réglages recommandés seulement (tweaks, linux-settings).")]
        public bool Recommended { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON (liste des entrées, avec la valeur à écrire dans un preset).")]
        public bool Json { get; set; }
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var kind = CatalogItem.ParseKind(settings.Kind);
        if (settings.Recommended && kind is not (CatalogKind.Tweaks or CatalogKind.LinuxSettings))
        {
            throw new CliException(ExitCodes.InvalidArguments, "--recommended ne concerne que les catalogues tweaks et linux-settings.");
        }

        if (settings.Build is not null && LinuxCatalogs.IsLinux(kind))
        {
            throw new CliException(ExitCodes.InvalidArguments, "--build ne concerne que les catalogues Windows.", "Pour Linux : --distribution.");
        }

        var system = System(kind, settings.Distribution);
        var all = CatalogItem.List(kind, system);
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
        var table = kind == CatalogKind.Protections ? ConsoleOutput.CreateTable("Identifiant", "Nom", "Catégorie", "Description")
            : hasReference
            ? ConsoleOutput.CreateTable("Identifiant", "Nom", ReferenceTitle(kind), "Catégorie", "Risque")
            : ConsoleOutput.CreateTable("Identifiant", "Nom", "Catégorie", "Risque");
        foreach (var item in items)
        {
            var risk = ConsoleOutput.Styled($"[{CatalogItem.RiskColor(item.Entry.Risk)}]{RiskText(item)}[/]");
            Text[] start = [new(item.Entry.Id), new(item.Entry.Name)];
            Text category = new(item.Entry.Category ?? string.Empty);
            if (kind == CatalogKind.Protections)
            {
                table.AddTextRow(item.Entry.Id, item.Entry.Name, item.Entry.Category, item.Entry.Description);
                continue;
            }

            table.AddRow(hasReference ? [.. start, new Text(item.Reference ?? string.Empty), category, risk] : [.. start, category, risk]);
        }

        console.WriteFull(table);
        console.WriteRawLine(items.Count == all.Count
            ? $"{items.Count} entrées."
            : $"{items.Count} entrée(s) sur {all.Count}.");
        return ExitCodes.Success;
    }

    /// <summary>Système demandé pour un catalogue Linux.</summary>
    internal static LinuxImageInfo? System(CatalogKind kind, string? distribution) => distribution is not null && !LinuxCatalogs.IsLinux(kind)
        ? throw new CliException(ExitCodes.InvalidArguments, "--distribution ne concerne que les catalogues linux-….")
        : LinuxCatalogs.ParseDistribution(distribution);

    internal static string ReferenceTitle(CatalogKind kind) => kind switch
    {
        CatalogKind.Services => "Service",
        CatalogKind.Appx => "Application",
        CatalogKind.Capabilities => "Capacité",
        CatalogKind.Features => "Fonctionnalité",
        CatalogKind.Packages => "Paquet",
        CatalogKind.LinuxServices => "Unités",
        CatalogKind.LinuxRepositories => "Adresse",
        CatalogKind.LinuxSoftware => "Paquets ou source",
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
        [Description("tweaks, services, appx, capabilities, features, packages, software, protections, linux-settings, linux-services, linux-remove, linux-install, linux-repositories ou linux-software.")]
        public string Kind { get; set; } = string.Empty;

        [CommandArgument(1, "<id>")]
        [Description("Identifiant ou nom technique (service, application…).")]
        public string Id { get; set; } = string.Empty;

        [CommandOption("--distribution <NOM>")]
        [Description(CatalogListCommand.DistributionHelp)]
        public string? Distribution { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON (entrée complète du catalogue et valeur à écrire dans un preset).")]
        public bool Json { get; set; }
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var kind = CatalogItem.ParseKind(settings.Kind);
        var system = CatalogListCommand.System(kind, settings.Distribution);
        var item = CatalogItem.Find(kind, settings.Id, system) ?? throw NotFound(kind, settings.Id, system);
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
        AddOptional(table, "Risque", kind == CatalogKind.Protections ? null : CatalogItem.RiskLabel(entry.Risk) + (item.Protected ? LinuxCatalogs.IsLinux(kind) ? " — le système en dépend" : " — Windows en dépend" : string.Empty));
        AddOptional(table, CatalogListCommand.ReferenceTitle(kind), item.Reference);
        AddSpecific(table, entry);
        AddLinux(table, entry, system);
        AddOptional(table, "Builds", DescribeBuilds(entry));
        AddOptional(table, "Étiquettes", string.Join(", ", entry.Tags));
        AddOptional(table, "Remarques", entry.Notes);
        console.WriteFull(table);

        if (entry is TweakEntry tweak)
        {
            WriteOperations(tweak);
        }

        if (entry is ProtectedFunction protectedFunction)
        {
            WriteNeeds(protectedFunction);
        }

        foreach (var write in item.Also.Prepend(new CatalogWrite(item.PresetPath, item.PresetValues)).Where(w => w.Values.Count > 0))
        {
            console.WriteMarkupLine($"À ajouter à la liste [bold]{write.Path}[/] du preset :");
            foreach (var value in write.Values)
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

    private static CliException NotFound(CatalogKind kind, string id, LinuxImageInfo? system)
    {
        var close = CatalogItem.List(kind, system).Where(i => i.Matches(id.Replace('.', ' ').Replace('-', ' '), null, null)).Select(i => i.Entry.Id).Take(5).ToList();
        return new CliException(
            ExitCodes.InvalidArguments,
            $"Entrée inconnue dans le catalogue {CatalogItem.Argument(kind)} : « {id} ».",
            close.Count > 0
                ? $"Entrées proches : {string.Join(", ", close)}."
                : $"Liste des entrées : ntlike catalog list {CatalogItem.Argument(kind)}");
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
            case ProtectedFunction function:
                AddOptional(table, "Avec", string.Join(", ", ProtectionCatalog.Default.RequiredBy(function).Select(f => f.Id)));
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

    private static void AddLinux(Table table, CatalogEntry entry, LinuxImageInfo? system)
    {
        AddOptional(table, entry is LinuxRemovalGroup ? "Paquets retirés" : "Paquets ajoutés", string.Join(", ", LinuxCatalogs.Packages(entry, system)));
        switch (entry)
        {
            case LinuxSetting setting:
                table.AddTextRow("Recommandé", setting.Recommended ? "oui" : "non");
                AddOptional(table, "Distributions", string.Join(", ", setting.Families));
                AddOptional(table, "Bureaux", string.Join(", ", setting.Desktops));
                AddOptional(table, "Valeur", setting.Input is { } input ? DescribeInput(input) : null);
                break;
            case LinuxServiceInfo service:
                table.AddTextRow("Conseil", service.Advice switch
                {
                    LinuxServiceAdvice.Keep => "à garder",
                    LinuxServiceAdvice.Disable => "à arrêter",
                    _ => "selon l'usage",
                });
                break;
            case LinuxRemovalGroup group:
                AddOptional(table, "Snaps", string.Join(", ", group.Snaps));
                AddOptional(table, "Flatpaks", string.Join(", ", group.Flatpaks));
                AddOptional(table, "Fichiers effacés", string.Join(", ", group.Files.Concat(group.Exclude)));
                AddOptional(table, "Distributions", string.Join(", ", group.Only));
                break;
            case LinuxInstallGroup group:
                AddOptional(table, "Version complète", group.Full.Count > 0 ? $"{group.Id}:full" : null);
                AddOptional(table, "Services activés", string.Join(", ", group.Services.For(system?.Family ?? LinuxFamily.Debian, system is null ? "ubuntu" : system.Distribution)));
                break;
            case LinuxVendorRepository repository:
                AddOptional(table, "Systèmes", string.Join(", ", repository.Versions));
                break;
            case LinuxSoftwareEntry software:
                table.AddTextRow("Installation", string.Join(", ", LinuxSoftwareCatalog.Methods(software, system).Select(LinuxCatalogs.MethodLabel)));
                break;
        }
    }

    private static string DescribeInput(LinuxSettingInput input) => input switch
    {
        { Choices.Count: > 0 } => string.Join(", ", input.Choices.Select(c => c.Value)),
        { Min: { } min, Max: { } max } => string.Create(CultureInfo.InvariantCulture, $"{min} à {max}") + (input.Unit is { } unit ? " " + unit : string.Empty),
        _ => string.Join(" ", new[] { input.Default ?? (input.Example is { } example ? "ex. " + example : null), input.Unit }.OfType<string>()),
    };

    /// <summary>Ce qu'une fonction garde, et d'où vient cette connaissance.</summary>
    private void WriteNeeds(ProtectedFunction function)
    {
        var table = ConsoleOutput.CreateTable("Garde", "Éléments", "Source");
        foreach (var (title, key, items) in new (string, string, IReadOnlyList<string>)[]
        {
            ("Applications", "appx", function.Appx), ("Applications système", "systemApps", function.SystemApps), ("Capacités", "capabilities", function.Capabilities),
            ("Fonctionnalités", "features", function.Features), ("Paquets", "packages", function.Packages), ("Fichiers", "paths", function.Paths),
            ("Dossiers", "folders", function.Folders), ("Tâches", "tasks", function.Tasks), ("Services", "services", function.Services),
            ("Pilotes", "inboxDrivers", function.InboxDrivers), ("Registre", "registry", function.Registry), ("WinSxS", "componentStore", function.ComponentStore ? ["entier"] : []),
        })
        {
            if (items.Count > 0)
            {
                table.AddTextRow(title, string.Join(", ", items), function.Sources.GetValueOrDefault(key));
            }
        }

        console.WriteFull(table);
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
