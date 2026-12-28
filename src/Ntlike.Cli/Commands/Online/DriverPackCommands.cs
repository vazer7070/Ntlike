using System.ComponentModel;
using Ntlike.Cli.Commands.Download;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Online;

/// <summary>Pack de pilotes en JSON.</summary>
internal sealed record DriverPackJson
{
    public required string Manufacturer { get; init; }

    public string? Model { get; init; }

    public required IReadOnlyList<string> Identifiers { get; init; }

    /// <summary>Système, comme <c>drivers.packs[].osVersion</c>.</summary>
    public string? OsVersion { get; init; }

    public string? Version { get; init; }

    public DateOnly? Date { get; init; }

    public long? Size { get; init; }

    public required string Address { get; init; }

    public string? Sha256 { get; init; }

    public string? Sha1 { get; init; }

    public string? Md5 { get; init; }

    public static DriverPackJson Of(DriverPack pack) => new()
    {
        Manufacturer = pack.Manufacturer, Model = pack.Model.Length == 0 ? null : pack.Model, Identifiers = pack.Identifiers, OsVersion = pack.Os?.ShortText,
        Version = pack.Version, Date = pack.Date, Size = pack.Size, Address = pack.Address, Sha256 = pack.Sha256, Sha1 = pack.Sha1, Md5 = pack.Md5,
    };
}

/// <summary>État d'un catalogue en JSON.</summary>
internal sealed record DriverCatalogJson(string Manufacturer, DateTimeOffset? ReadAt, string? Error);

/// <summary>Résultats d'une recherche en JSON.</summary>
internal sealed record DriverPackSearchJson(IReadOnlyList<DriverPackJson> Packs, IReadOnlyList<DriverCatalogJson> Catalogs);

/// <summary>Pack obtenu en JSON.</summary>
internal sealed record DriverPackGetJson(string Path, DriverPackJson Pack);

/// <summary>Options communes à la recherche et au téléchargement d'un pack.</summary>
internal abstract class DriverPackSettings : CommandSettings
{
    [CommandOption("--os <SYSTEME>")]
    [Description("Système (« 11 24H2 », « 10 », « PE 11 ») ; à défaut d'un pack pour lui, le plus proche avant.")]
    public string? Os { get; set; }

    [CommandOption("--manufacturer <NOM>")]
    [Description("Dell, HP ou Lenovo. Par défaut : tous.")]
    public string? Manufacturer { get; set; }

    [CommandOption("--this-computer")]
    [Description("Cherche le modèle de cet ordinateur (Windows).")]
    public bool ThisComputer { get; set; }

    [CommandOption("--refresh")]
    [Description("Relit les catalogues même si une copie récente est gardée.")]
    public bool Refresh { get; set; }

    public override ValidationResult Validate() => Os is not null && DriverPackOs.Parse(Os) is null
        ? ValidationResult.Error($"Système inconnu : « {Os} ». Exemples : 11 24H2, 10, PE 11.")
        : ValidationResult.Success();
}

/// <summary>Lecture des catalogues, commune aux deux commandes.</summary>
internal static class DriverPackSearch
{
    /// <summary>Lit les catalogues et signale ceux qui manquent ; échoue s'il n'y a rien.</summary>
    public static async Task<DriverPackCatalog> LoadAsync(IDriverPackCatalog catalog, bool refresh, IAnsiConsole errors, CancellationToken cancellationToken)
    {
        var known = await catalog.LoadAsync(refresh ? DriverPackRead.Refresh : DriverPackRead.Normal, cancellationToken).ConfigureAwait(false);
        var failures = known.Sources.Where(s => s.Error is not null).ToList();
        if (known.Packs.Count == 0)
        {
            throw new CliException(ExitCodes.RemoteServiceFailed, "Aucun catalogue de pilotes lu.", string.Join("\n", failures.Select(f => f.Error)));
        }

        foreach (var failure in failures)
        {
            errors.WriteWarning($"catalogue {failure.Manufacturer} non relu" + (failure.ReadAt is { } date ? $", copie du {FrenchFormat.DateAndTime(date)} utilisée." : "."));
            errors.WriteNote(failure.Error!);
        }

        return known;
    }

    public static ComputerIdentity ReadComputer(IComputerIdentityReader reader) =>
        reader.Read() ?? throw new CliException(ExitCodes.InvalidArguments, "Modèle de cet ordinateur introuvable.");

    public static void Write(IAnsiConsole console, IEnumerable<DriverPack> packs)
    {
        var table = ConsoleOutput.CreateTable("Fabricant", "Modèle", "Système", "Version", "Date", "Taille", "Identifiants");
        foreach (var pack in packs)
        {
            table.AddTextRow(
                pack.Manufacturer,
                pack.Model.Length == 0 ? "tous" : pack.Model,
                pack.Os?.Text,
                pack.Version,
                UpdateSource.Date(pack.Date),
                UpdateSource.Size(pack.Size),
                string.Join(", ", pack.Identifiers));
        }

        console.WriteFull(table);
    }
}

/// <summary>Cherche dans les catalogues des constructeurs.</summary>
internal sealed class DriverPackSearchCommand(IAnsiConsole console, ErrorConsole errors, IDriverPackCatalog catalog, IComputerIdentityReader computer)
    : AsyncCommand<DriverPackSearchCommand.Settings>
{
    internal sealed class Settings : DriverPackSettings
    {
        [CommandArgument(0, "[texte]")]
        [Description("Modèle ou identifiant (SKU Dell, carte mère HP, type de machine Lenovo), entre guillemets s'il a plusieurs mots.")]
        public string? Text { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON (packs, état des catalogues).")]
        public bool Json { get; set; }

        public override ValidationResult Validate() =>
            string.IsNullOrWhiteSpace(Text) == !ThisComputer ? ValidationResult.Error("Indiquez un texte, ou --this-computer.") : base.Validate();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var identity = settings.ThisComputer ? DriverPackSearch.ReadComputer(computer) : null;
        var known = await DriverPackSearch.LoadAsync(catalog, settings.Refresh, errors.Console, cancellationToken).ConfigureAwait(false);
        var packs = known.Packs.Where(p => settings.Manufacturer is null || p.Manufacturer.Equals(DriverPackSources.Default.Find(settings.Manufacturer)?.Name ?? settings.Manufacturer, StringComparison.OrdinalIgnoreCase)).ToList();
        var found = identity is null ? DriverPackFinder.Search(packs, settings.Text) : DriverPackFinder.Sort(DriverPackFinder.OfModel(packs, identity.ToQuery()));
        if (DriverPackOs.Parse(settings.Os) is { } os)
        {
            // Un pack Windows PE vaut pour tous les modèles de son constructeur.
            found = found
                .Concat(os.IsWinPE ? found.Select(p => p.Manufacturer).Distinct().SelectMany(m => DriverPackFinder.ForWinPE(packs, m)) : [])
                .GroupBy(p => (p.Manufacturer, p.Model))
                .Select(g => DriverPackFinder.Choose(g, os)?.Pack)
                .OfType<DriverPack>()
                .ToList();
        }

        if (settings.Json)
        {
            console.WriteJson(new DriverPackSearchJson(
                found.Select(DriverPackJson.Of).ToList(), known.Sources.Select(s => new DriverCatalogJson(s.Manufacturer, s.ReadAt, s.Error)).ToList()));
        }
        else if (found.Count == 0)
        {
            errors.Console.WriteWarning($"aucun pack pour « {identity?.Display ?? settings.Text} ».");
        }
        else
        {
            DriverPackSearch.Write(console, found);
        }

        return ExitCodes.Success;
    }
}

/// <summary>Télécharge et extrait un pack.</summary>
internal sealed class DriverPackGetCommand(IAnsiConsole console, ErrorConsole errors, IDriverPackCatalog catalog, IComputerIdentityReader computer, DriverPackStore store)
    : AsyncCommand<DriverPackGetCommand.Settings>
{
    internal sealed class Settings : DriverPackSettings
    {
        [CommandArgument(0, "[modele]")]
        [Description("Modèle, identifiant, ou adresse https d'un pack hors catalogue.")]
        public string? Model { get; set; }

        [CommandOption("-o|--output <DOSSIER>")]
        [Description("Dossier de destination ; les pilotes vont dans « constructeur\\modèle\\système ». Obligatoire.")]
        public string? Output { get; set; }

        [CommandOption("--archive")]
        [Description("Garde le fichier du constructeur sans l'extraire.")]
        public bool Archive { get; set; }

        [CommandOption("--sha256 <EMPREINTE>")]
        [Description("Empreinte attendue d'une adresse.")]
        public string? Sha256 { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON (chemin, pack).")]
        public bool Json { get; set; }

        /// <summary>Le modèle est une adresse.</summary>
        internal bool IsAddress => Model?.Contains("://", StringComparison.Ordinal) == true;

        public override ValidationResult Validate() =>
            string.IsNullOrWhiteSpace(Model) == !ThisComputer && !IsWinPE ? ValidationResult.Error("Indiquez un modèle, ou --this-computer.")
            : string.IsNullOrWhiteSpace(Output) ? ValidationResult.Error("Indiquez le dossier de destination avec --output.")
            : Sha256 is not null && !IsAddress ? ValidationResult.Error("--sha256 accompagne une adresse.")
            : base.Validate();

        /// <summary>Pack Windows PE d'un constructeur : aucun modèle n'est nécessaire.</summary>
        private bool IsWinPE => string.IsNullOrWhiteSpace(Model) && !ThisComputer && Manufacturer is not null && DriverPackOs.Parse(Os) is { IsWinPE: true };
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var folder = HostPaths.ToAbsolute(settings.Output!);
        var pack = settings.IsAddress ? FromAddress(settings) : await ChooseAsync(settings, cancellationToken).ConfigureAwait(false);
        if (!settings.Archive && store.Check(pack) is { } refusal)
        {
            throw new CliException(ExitCodes.InvalidArguments, refusal, "--archive garde le fichier sans l'extraire.");
        }

        errors.Console.WriteNote($"Téléchargement : {pack.FullName}" + (pack.Size is { } size ? $" ({FrenchFormat.Size(size)})" : string.Empty));
        Task<string> ReceiveAsync() => DownloadProgressView.RunAsync(errors.Console, progress => settings.Archive
            ? ArchiveAsync(Path.Combine(folder, FileNameOf(pack)), pack, progress, cancellationToken)
            : store.GetAsync(folder, pack, progress, cancellationToken));
        var path = await (settings.IsAddress ? ChecksumAdvice.RunAsync(ReceiveAsync) : ReceiveAsync()).ConfigureAwait(false);
        if (settings.Json)
        {
            console.WriteJson(new DriverPackGetJson(path, DriverPackJson.Of(pack)));
        }
        else
        {
            console.WriteRawLine(path);
        }

        return ExitCodes.Success;
    }

    private static DriverPack FromAddress(Settings settings)
    {
        var reference = new DriverPackReference { Manufacturer = settings.Manufacturer, Address = settings.Model, Sha256 = settings.Sha256, OsVersion = settings.Os };
        var preset = new Preset();
        preset.Drivers.Packs.Add(reference);
        return PresetValidator.Validate(preset).FirstOrDefault(i => i.Severity == IssueSeverity.Error && i.Path?.StartsWith("drivers.packs", StringComparison.Ordinal) == true) is { } issue
            ? throw new CliException(ExitCodes.InvalidArguments, issue.Message, issue.Detail)
            : DriverPackResolver.FromAddress(reference)!;
    }

    private async Task<DriverPack> ChooseAsync(Settings settings, CancellationToken cancellationToken)
    {
        var identity = settings.ThisComputer ? DriverPackSearch.ReadComputer(computer) : null;
        var query = identity?.ToQuery() ?? new DriverPackQuery { Manufacturer = settings.Manufacturer, Model = settings.Model };
        var name = identity?.Display ?? settings.Model ?? settings.Manufacturer;
        var os = DriverPackOs.Parse(settings.Os);
        var known = await DriverPackSearch.LoadAsync(catalog, settings.Refresh, errors.Console, cancellationToken).ConfigureAwait(false);
        var found = DriverPackFinder.OfModel(known.Packs, query);
        if (found.Count == 0 && string.IsNullOrWhiteSpace(query.Model))
        {
            found = DriverPackFinder.ForWinPE(known.Packs, query.Manufacturer);
        }

        if (found.Count == 0)
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Aucun pack pour « {name} ».", "Cherchez le modèle : « ntlike drivers packs search ».");
        }

        var choice = DriverPackFinder.Choose(found, os);
        if (choice is null && os is { IsWinPE: true })
        {
            var makers = found.Select(p => p.Manufacturer).Distinct().ToList();
            choice = makers.Count == 1 ? DriverPackFinder.Choose(DriverPackFinder.ForWinPE(known.Packs, makers[0]), os) : null;
        }

        if (choice is null)
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Aucun pack {os?.Text ?? "pour Windows"} pour « {name} ».", "Cherchez le modèle : « ntlike drivers packs search ».");
        }

        // Des modèles différents qui partagent la même archive ne sont pas une ambiguïté.
        var chosen = choice.Pack.Model.Length == 0
            ? [choice.Pack]
            : found.GroupBy(p => p.Model, StringComparer.OrdinalIgnoreCase).Select(g => DriverPackFinder.Choose(g, os)?.Pack).OfType<DriverPack>().ToList();
        if (chosen.Exists(p => !p.IsSameArchive(choice.Pack)))
        {
            DriverPackSearch.Write(errors.Console, chosen);
            throw new CliException(ExitCodes.InvalidArguments, $"Plusieurs modèles pour « {name} ».", "Indiquez le nom complet ou un identifiant.");
        }

        if (DriverPackFinder.IsApproaching(choice.Pack, query))
        {
            errors.Console.WriteWarning($"pack de {choice.Pack.Name} utilisé pour « {name} ».");
        }

        if (choice.Fit == DriverPackFit.Closest)
        {
            errors.Console.WriteWarning($"pas de pack {os!.Text} : celui de {choice.Pack.Os!.Text} est utilisé.");
        }

        return choice.Pack;
    }

    private async Task<string> ArchiveAsync(string path, DriverPack pack, IProgress<DownloadProgress> progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await store.DownloadArchiveAsync(path, pack, progress, cancellationToken).ConfigureAwait(false);
        return path;
    }

    /// <summary>Nom du fichier chez le constructeur, sans caractère interdit.</summary>
    private static string FileNameOf(DriverPack pack)
    {
        var name = Uri.UnescapeDataString(new Uri(pack.Address).Segments[^1]);
        name = string.Concat(name.Split("<>:\"/\\|?*".ToCharArray())).Trim(' ', '.');
        return name.Length == 0 ? "pack" + pack.Extension : name;
    }
}
