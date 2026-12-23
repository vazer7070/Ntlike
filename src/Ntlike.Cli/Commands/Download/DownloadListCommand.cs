using System.ComponentModel;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Linux;
using Ntlike.Core.Imaging;
using Ntlike.Core.Utilities;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Download;

/// <summary>Image proposée, telle que l'écrit <c>download list --json</c>.</summary>
internal sealed record DownloadImageJson(
    string Id,
    string Name,
    string Version,
    string? Build,
    string Language,
    string Architecture,
    DownloadEditionFamily EditionFamily,
    string Edition,
    IReadOnlyList<string> Editions,
    int? EvaluationDays,
    DownloadFormat Format,
    long? Size,
    string? Sha256,
    string? Sha1,
    string? Address,
    string? PageAddress,
    bool Encrypted)
{
    public static DownloadImageJson Of(DownloadableImage image) => new(
        image.Id,
        image.Name,
        image.Version,
        image.Build,
        image.Language,
        ImageArchitectures.Tag(image.Architecture),
        image.EditionFamily,
        image.EditionText,
        image.Editions,
        image.EvaluationDays,
        image.Format,
        image.Size,
        image.Sha256,
        image.Sha1,
        image.Address,
        image.PageAddress,
        image.IsEncrypted);
}

/// <summary>Liste les images Windows et Linux proposées par leurs éditeurs.</summary>
internal sealed class DownloadListCommand(IAnsiConsole console, ErrorConsole errors, DownloadService downloads) : AsyncCommand<DownloadListCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[famille]")]
        [Description("windows11, windows10, server, ubuntu, debian… (--families).")]
        public string? Family { get; set; }

        [CommandOption("--release <VERSION>")]
        [Description("Version (25H2, 2022, 24.04, noble…).")]
        public string? Release { get; set; }

        [CommandOption("--language <LANGUE>")]
        [Description("Langue (fr-FR).")]
        public string? Language { get; set; }

        [CommandOption("--architecture <ARCHITECTURE>")]
        [Description("x64, arm64 ou x86 ; pour Linux, aussi riscv64, ppc64el, s390x…")]
        public string? Architecture { get; set; }

        [CommandOption("--edition <EDITION>")]
        [Description("Famille (consumer, business, enterprise, ltsc, iotLtsc, server…) ou édition (serveur, bureau, cloud…).")]
        public string? Edition { get; set; }

        [CommandOption("--evaluation")]
        [Description("Versions d'évaluation seulement.")]
        public bool Evaluation { get; set; }

        [CommandOption("--versions")]
        [Description("Noms des versions, anciennes comprises.")]
        public bool Versions { get; set; }

        [CommandOption("--families")]
        [Description("Noms des familles Windows et des distributions Linux.")]
        public bool Families { get; set; }

        [CommandOption("--catalog <ADRESSE>")]
        [Description("Ajoute un catalogue de Microsoft (products.xml ou .cab ; adresse https ou fichier).")]
        public string? Catalog { get; set; }

        [CommandOption("--refresh")]
        [Description("Relit les listes chez l'éditeur.")]
        public bool Refresh { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON.")]
        public bool Json { get; set; }

        public override ValidationResult Validate() =>
            Architecture is not null && ImageArchitectures.Parse(Architecture) is null && LinuxFileNames.ArchitectureIn(Architecture) is null
                ? ValidationResult.Error($"Architecture inconnue : « {Architecture} ». Valeurs : x64, arm64, x86.")
                : ValidationResult.Success();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        if (settings.Families)
        {
            return ListFamilies(settings);
        }

        if (settings.Family is not null && DownloadService.ParseFamily(settings.Family) is null)
        {
            var system = downloads.FindLinux(settings.Family)
                ?? throw new CliException(ExitCodes.InvalidArguments, $"Famille inconnue : « {settings.Family} ».", "Familles : ntlike download list --families");
            return settings switch
            {
                { Language: not null } => throw WindowsOnly("--language"),
                { Catalog: not null } => throw WindowsOnly("--catalog"),
                { Evaluation: true } => throw WindowsOnly("--evaluation"),
                { Versions: true } => await ListVersionsAsync(system, settings, cancellationToken).ConfigureAwait(false),
                _ => await ListFilesAsync(system, settings, cancellationToken).ConfigureAwait(false),
            };
        }

        if (settings.Architecture is not null && ImageArchitectures.Parse(settings.Architecture) is null)
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Architecture absente de Windows : {settings.Architecture}.");
        }

        if (settings.Catalog is not null)
        {
            var imported = await downloads.ImportAsync(settings.Catalog, cancellationToken).ConfigureAwait(false);
            errors.Console.WriteNote($"Catalogue ajouté : {imported.Count} images.");
        }

        var wanted = DownloadService.ParseFamily(settings.Family);
        if (settings.Versions)
        {
            return await ListVersionsAsync(wanted, settings, cancellationToken).ConfigureAwait(false);
        }

        var family = Enum.TryParse<DownloadEditionFamily>(settings.Edition, ignoreCase: true, out var parsed) && !char.IsDigit(settings.Edition![0]) ? parsed : (DownloadEditionFamily?)null;
        var query = new DownloadQuery
        {
            Version = settings.Release,
            Language = settings.Language,
            Architecture = ImageArchitectures.Parse(settings.Architecture),
            EditionFamily = family,
            Edition = family is null ? settings.Edition : null,
            Evaluation = settings.Evaluation ? true : null,
        };
        var (images, problems) = await downloads.ListAsync(wanted, query, settings.Refresh, cancellationToken).ConfigureAwait(false);
        Warn(problems);
        if (settings.Json)
        {
            console.WriteJson(images.Select(DownloadImageJson.Of).ToList());
            return ExitCodes.Success;
        }

        if (images.Count == 0)
        {
            errors.Console.WriteWarning("aucune image.");
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("Identifiant", "Image", "Architecture", "Éditions", "Langues", "Fichier");
        foreach (var group in images.GroupBy(i => (Id: DownloadService.GroupId(i), i.EditionText, State: State(i))))
        {
            var first = group.First();
            var languages = group.Select(i => i.Language).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
            var size = group.Count() == 1 && first.Size is { } bytes ? ", " + DownloadText.Size(bytes) : string.Empty;
            table.AddTextRow(
                group.Count() == 1 ? first.Id : group.Key.Id,
                first.Name + (first.Build is null ? string.Empty : $" ({first.Build})"),
                ImageArchitectures.Tag(first.Architecture),
                first.EditionText,
                string.Join(", ", languages),
                group.Key.State + size);
        }

        console.WriteFull(table);
        return ExitCodes.Success;
    }

    private async Task<int> ListVersionsAsync(WindowsFamily? family, Settings settings, CancellationToken cancellationToken)
    {
        var (versions, problems) = await downloads.ListVersionsAsync(family, settings.Refresh, cancellationToken).ConfigureAwait(false);
        Warn(problems);
        if (settings.Json)
        {
            console.WriteJson(versions);
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("Famille", "Version", "Fichiers");
        foreach (var version in versions)
        {
            table.AddTextRow(WindowsReleases.NameOf(version.Family), version.Version, version.Available ? "oui" : version.PageAddress ?? "non");
        }

        console.WriteFull(table);
        return ExitCodes.Success;
    }

    private int ListFamilies(Settings settings)
    {
        var families = downloads.ListFamilies();
        if (settings.Json)
        {
            console.WriteJson(families);
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("Identifiant", "Famille", "Page");
        foreach (var family in families)
        {
            table.AddTextRow(family.Id, family.Name, family.PageAddress ?? string.Empty);
        }

        console.WriteFull(table);
        return ExitCodes.Success;
    }

    private async Task<int> ListVersionsAsync(LinuxDownloadSystem system, Settings settings, CancellationToken cancellationToken)
    {
        var list = await downloads.ListLinuxVersionsAsync(system, settings.Refresh, cancellationToken).ConfigureAwait(false);
        Warn(list.Errors);
        if (settings.Json)
        {
            console.WriteJson(list.Versions.Select(v => new LinuxVersionJson(system.Id, v.Version, v.Name, v.Codename, v.Date, v.EndOfSupport, v.IsLongTerm)).ToList());
            return ExitCodes.Success;
        }

        if (list.Versions.Count == 0)
        {
            errors.Console.WriteWarning($"aucune version ; page : {system.Page}");
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("Famille", "Version", "Nom de code", "Sortie", "Fin de la maintenance");
        foreach (var version in list.Versions)
        {
            table.AddTextRow(system.Name, version.Name, version.Codename ?? string.Empty, Date(version.Date), Date(version.EndOfSupport));
        }

        console.WriteFull(table);
        return ExitCodes.Success;
    }

    private async Task<int> ListFilesAsync(LinuxDownloadSystem system, Settings settings, CancellationToken cancellationToken)
    {
        var list = await downloads.ListLinuxFilesAsync(system, settings.Release, settings.Refresh, cancellationToken).ConfigureAwait(false);
        Warn(list.Errors);
        var architecture = settings.Architecture is null ? null : LinuxFileNames.ArchitectureIn(settings.Architecture);
        var files = list.Files.Where(f => (architecture is null || f.Architecture == architecture) && (settings.Edition is null || f.Matches(settings.Edition))).ToList();
        if (settings.Json)
        {
            console.WriteJson(files.Select(LinuxFileJson.Of).ToList());
            return ExitCodes.Success;
        }

        if (files.Count == 0)
        {
            errors.Console.WriteWarning("aucune image.");
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("Identifiant", "Architecture", "Édition", "Date", "Taille");
        foreach (var file in files)
        {
            table.AddTextRow(file.Id, file.Architecture ?? string.Empty, file.Edition, Date(file.Date), file.ShownSize is { } size ? DownloadText.Size(size) : string.Empty);
        }

        console.WriteFull(table);
        return ExitCodes.Success;
    }

    private static string Date(DateOnly? date) => date?.ToString("d", FrenchFormat.Culture) ?? string.Empty;

    private static CliException WindowsOnly(string option) => new(ExitCodes.InvalidArguments, $"{option} ne vaut que pour Windows.");

    private void Warn(IReadOnlyList<string> problems)
    {
        foreach (var problem in problems)
        {
            errors.Console.WriteWarning(problem);
        }
    }

    private static string State(DownloadableImage image) =>
        image.IsEncrypted ? "chiffré par Microsoft"
        : image.Address is null ? "adresse à fournir (download page)"
        : image.Format == DownloadFormat.Esd ? "ESD" : "ISO";
}

/// <summary>Affiche les pages officielles de téléchargement.</summary>
internal sealed class DownloadPageCommand(IAnsiConsole console, DownloadService downloads, ErrorConsole errors) : AsyncCommand<DownloadPageCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<image>")]
        [Description("Famille (windows11, server, ubuntu…) ou identifiant d'une image.")]
        public string Image { get; set; } = string.Empty;
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var address = await downloads.PageAsync(settings.Image, errors.Console.WriteWarning, cancellationToken).ConfigureAwait(false);
        if (address is null)
        {
            errors.Console.WriteError("aucune page connue.");
            return ExitCodes.Error;
        }

        console.WriteRawLine(address);
        return ExitCodes.Success;
    }
}
