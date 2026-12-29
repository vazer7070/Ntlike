using System.ComponentModel;
using System.Text.Json;
using Ntlike.Cli.Commands.Download;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Languages;
using Ntlike.Core.Languages.Files;
using Ntlike.Core.Languages.Sources;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Languages;

/// <summary>Langue de Windows en JSON.</summary>
/// <param name="Tag">Étiquette, comme <c>languages.add</c>.</param>
/// <param name="Name">Nom.</param>
/// <param name="Kind"><c>pack</c>, <c>interface</c> ou <c>region</c>.</param>
/// <param name="Bases">Langues de base possibles d'un module d'interface.</param>
/// <param name="Features">Composants, comme <c>languages.features</c>.</param>
internal sealed record LanguageJson(string Tag, string Name, string Kind, IReadOnlyList<string> Bases, IReadOnlyList<string> Features);

/// <summary>Langue d'une image en JSON.</summary>
internal sealed record ImageLanguageJson(string Tag, string Name, bool HasInterface, IReadOnlyList<string> Features);

/// <summary>Fonctionnalité à la demande en JSON.</summary>
internal sealed record FeatureOnDemandJson(string Identity, string Name, string Category, long? Size, IReadOnlyList<string> Requires, bool HasLanguages, bool Preinstalled, string? System, int? MinBuild, int? MaxBuild);

/// <summary>Support de Microsoft en JSON.</summary>
internal sealed record LanguageMediaJson(string Id, string Name, string System, int MinBuild, int MaxBuild, string? Architecture, IReadOnlyList<string> Content, string Address, string Page);

/// <summary>Contenu d'une source en JSON.</summary>
internal sealed record LanguageSourceJson(string Path, int? Build, long Size, IReadOnlyList<string> Languages, IReadOnlyList<string> WinPE, IReadOnlyList<string> Setup, IReadOnlyList<string> LanguageFeatures, int OtherFeatures);

/// <summary>Fichier obtenu en JSON.</summary>
internal sealed record LanguageGetJson(string Path, LanguageMediaJson Media);

/// <summary>Textes et conversions communs.</summary>
internal static class LanguageOutput
{
    public static string Camel<T>(T value)
        where T : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    public static IReadOnlyList<string> Camel<T>(IEnumerable<T> values)
        where T : struct, Enum => [.. values.Select(Camel)];

    public static LanguageMediaJson Of(LanguageMedia media) => new(
        media.Id, media.Name, media.System, media.MinBuild, media.MaxBuild, media.Architecture is { } architecture ? Camel(architecture) : null, Camel(media.Content), media.Address, media.Page);

    public static string Names(IEnumerable<LanguageFeature> features) => string.Join(", ", features.Select(LanguageCapability.LabelOf));
}

/// <summary>Version de Windows dont on veut la liste.</summary>
internal class LanguageVersionSettings : CommandSettings
{
    [CommandOption("--build <NUMERO>")]
    [Description("Build de Windows, ex. 26100. Par défaut : toutes.")]
    public int? Build { get; set; }

    [CommandOption("--windows-server")]
    [Description("Windows Server.")]
    public bool Server { get; set; }

    [CommandOption("--json")]
    [Description("Sortie JSON.")]
    public bool Json { get; set; }

    public override ValidationResult Validate() => Build is <= 0 ? ValidationResult.Error("--build : numéro invalide.") : ValidationResult.Success();
}

/// <summary>Liste les langues de Windows.</summary>
internal sealed class LanguageListCommand(IAnsiConsole console) : Command<LanguageVersionSettings>
{
    public override int Execute(CommandContext context, LanguageVersionSettings settings, CancellationToken cancellationToken)
    {
        var languages = LanguageCatalog.ForImage(settings.Build, settings.Server);
        if (settings.Json)
        {
            console.WriteJson(languages.Select(l => new LanguageJson(l.Tag, l.Name, LanguageOutput.Camel(l.Kind), l.Bases, LanguageOutput.Camel(l.Capabilities(Enum.GetValues<LanguageFeature>()).Select(c => c.Feature)))));
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("Langue", "Nom", "Dépend de", "Composants");
        foreach (var language in languages)
        {
            table.AddTextRow(language.Tag, language.Name, string.Join(" ou ", language.Bases), LanguageOutput.Names(language.Capabilities(Enum.GetValues<LanguageFeature>()).Select(c => c.Feature)));
        }

        console.WriteFull(table);
        return ExitCodes.Success;
    }
}

/// <summary>Liste les fonctionnalités à la demande hors langues.</summary>
internal sealed class LanguageFeaturesCommand(IAnsiConsole console) : Command<LanguageVersionSettings>
{
    public override int Execute(CommandContext context, LanguageVersionSettings settings, CancellationToken cancellationToken)
    {
        var features = FeatureOnDemandCatalog.ForImage(settings.Build, settings.Server ? "Server Core" : "Client");
        if (settings.Json)
        {
            console.WriteJson(features.Select(f => new FeatureOnDemandJson(
                f.Identity, f.Label, f.Category, f.Size, [.. FeatureOnDemandCatalog.Requirements(f.Identity)], f.Satellites, f.Preinstalled, f.System, f.MinBuild, f.MaxBuild)));
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("Fonctionnalité", "Nom", "Catégorie", "Taille", "Dépend de");
        foreach (var feature in features.OrderBy(f => f.Category, StringComparer.CurrentCulture).ThenBy(f => f.Label, StringComparer.CurrentCulture))
        {
            table.AddTextRow(feature.Identity, feature.Label, feature.Category, feature.Size is { } size ? FrenchFormat.Size(size) : null, string.Join(", ", feature.Requires.Select(r => FeatureOnDemandCatalog.Find(r)?.Label ?? r)));
        }

        console.WriteFull(table);
        return ExitCodes.Success;
    }
}

/// <summary>Langues d'un Windows monté.</summary>
internal sealed class LanguageImageCommand(IAnsiConsole console, IImageInventory inventory) : AsyncCommand<LanguageImageCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<image>")]
        [Description("Dossier de montage d'une édition, de WinRE ou de boot.wim.")]
        public string Image { get; set; } = string.Empty;

        [CommandOption("--json")]
        [Description("Sortie JSON.")]
        public bool Json { get; set; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var root = HostPaths.ToAbsolute(settings.Image);
        if (!Directory.Exists(Path.Combine(root, "Windows")))
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Pas de Windows dans ce dossier : {root}", "Une image se lit une fois montée : ntlike image mount.");
        }

        var languages = ImageLanguage.Of(await inventory.GetPackagesAsync(root, cancellationToken).ConfigureAwait(false));
        if (settings.Json)
        {
            console.WriteJson(languages.Select(l => new ImageLanguageJson(l.Tag, LanguageCatalog.NameOf(l.Tag), l.HasInterface, LanguageOutput.Camel(l.Features))));
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("Langue", "Nom", "Interface", "Composants");
        foreach (var language in languages)
        {
            table.AddTextRow(language.Tag, LanguageCatalog.NameOf(language.Tag), language.HasInterface ? "oui" : "non", LanguageOutput.Names(language.Features));
        }

        console.WriteFull(table);
        return ExitCodes.Success;
    }
}

/// <summary>Contenu d'un dossier ou d'un ISO de langues, ou sources connues.</summary>
internal sealed class LanguageSourcesCommand(IAnsiConsole console, ErrorConsole errors, LanguageSourceMemory memory) : Command<LanguageSourcesCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[sources]")]
        [Description("Dossiers ou ISO. Par défaut : ceux déjà employés.")]
        public string[] Paths { get; set; } = [];

        [CommandOption("--forget")]
        [Description("Oublie ces sources ; leurs fichiers restent.")]
        public bool Forget { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON.")]
        public bool Json { get; set; }

        public override ValidationResult Validate() => Forget && Paths.Length == 0 ? ValidationResult.Error("--forget : indiquez une source.") : ValidationResult.Success();
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var paths = settings.Paths.Select(HostPaths.ToAbsolute).ToList();
        if (settings.Forget)
        {
            foreach (var path in paths.Where(p => !memory.Forget(p)))
            {
                errors.Console.WriteWarning($"source inconnue : {path}");
            }

            return ExitCodes.Success;
        }

        var result = new List<LanguageSource>();
        foreach (var path in paths.Count > 0 ? paths : memory.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = LanguageSource.Read(PhysicalPlanInputs.Instance, path);
            if (source is { IsUseful: true })
            {
                result.Add(source);
                if (paths.Count > 0)
                {
                    memory.Remember(path);
                }
            }
            else
            {
                errors.Console.WriteWarning(source is null ? $"source illisible : {path}" : $"aucune langue ni fonctionnalité : {path}");
            }
        }

        if (settings.Json)
        {
            console.WriteJson(result.Select(s => new LanguageSourceJson(
                s.Path, s.Build, s.Size, s.Languages, [.. s.WinPE.Select(f => f.Tag).Distinct(StringComparer.OrdinalIgnoreCase)], s.Setup,
                [.. s.Features.SelectMany(f => f.Value.Select(x => new LanguageCapability(f.Key, x.Tag).Identity)).Distinct(StringComparer.OrdinalIgnoreCase)], s.OtherFeatures.Count)));
        }
        else if (result.Count > 0)
        {
            var table = ConsoleOutput.CreateTable("Source", "Build", "Contenu", "Langues", "Taille");
            foreach (var source in result)
            {
                table.AddTextRow(source.Path, source.Build?.ToString(System.Globalization.CultureInfo.InvariantCulture), source.Summary, string.Join(", ", source.Languages), FrenchFormat.Size(source.Size));
            }

            console.WriteFull(table);
        }

        return paths.Count > 0 && result.Count < paths.Count ? ExitCodes.InvalidArguments : ExitCodes.Success;
    }
}

/// <summary>Supports de Microsoft dont l'adresse est publique.</summary>
internal sealed class LanguageMediaCommand(IAnsiConsole console) : Command<LanguageVersionSettings>
{
    public override int Execute(CommandContext context, LanguageVersionSettings settings, CancellationToken cancellationToken)
    {
        var media = LanguageCatalog.Media
            .Where(m => (settings.Build is not { } build || (m.MinBuild <= build && build <= m.MaxBuild)) && (!settings.Server || m.System == "server"))
            .ToList();
        if (settings.Json)
        {
            console.WriteJson(media.Select(LanguageOutput.Of));
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("Identifiant", "Support", "Builds", "Contenu", "Adresse");
        foreach (var item in media)
        {
            table.AddTextRow(item.Id, item.Name, item.MinBuild == item.MaxBuild ? $"{item.MinBuild}" : $"{item.MinBuild} à {item.MaxBuild}", string.Join(", ", item.Content.Select(Core.Languages.Planning.LanguageNeeds.Label)), item.Address);
        }

        console.WriteFull(table);
        return ExitCodes.Success;
    }
}

/// <summary>Télécharge un support de Microsoft.</summary>
internal sealed class LanguageGetCommand(IAnsiConsole console, ErrorConsole errors, LanguageFileStore store, LanguageSourceMemory memory) : AsyncCommand<LanguageGetCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<support>")]
        [Description("Identifiant donné par « languages media ».")]
        public string Id { get; set; } = string.Empty;

        [CommandOption("-o|--output <DOSSIER>")]
        [Description("Dossier de destination. Obligatoire.")]
        public string? Output { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON (chemin, support).")]
        public bool Json { get; set; }

        public override ValidationResult Validate() => string.IsNullOrWhiteSpace(Output) ? ValidationResult.Error("Indiquez le dossier de destination avec --output.") : ValidationResult.Success();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var media = LanguageCatalog.Media.FirstOrDefault(m => m.Id.Equals(settings.Id.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new CliException(ExitCodes.InvalidArguments, $"Support inconnu : « {settings.Id} ».", "Liste : ntlike languages media.");
        errors.Console.WriteNote($"Téléchargement : {media.Name}");
        var target = LanguageFileStore.PathOf(HostPaths.ToAbsolute(settings.Output!), media);
        string? last = null;
        var path = await store.GetAsync(media, target, new Steps(p =>
        {
            var step = p.Text.Split(" : ", 2)[0] + (p.Percent is { } percent ? $" ({(int)percent / 10 * 10} %)" : string.Empty);
            if (step != last)
            {
                errors.Console.WriteNote(last = step);
            }
        }), cancellationToken).ConfigureAwait(false);
        if (LanguageSource.IsImagePath(path))
        {
            memory.Remember(path);
        }

        if (settings.Json)
        {
            console.WriteJson(new LanguageGetJson(path, LanguageOutput.Of(media)));
        }
        else
        {
            console.WriteRawLine(path);
        }

        return ExitCodes.Success;
    }

    private sealed class Steps(Action<OnlineUpdateProgress> report) : IProgress<OnlineUpdateProgress>
    {
        public void Report(OnlineUpdateProgress value) => report(value);
    }
}
