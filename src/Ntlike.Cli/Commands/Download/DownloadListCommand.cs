using System.ComponentModel;
using Ntlike.Core.Downloads;
using Ntlike.Core.Imaging;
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

/// <summary>Liste les images Windows 10, 11 et Server proposées par Microsoft.</summary>
internal sealed class DownloadListCommand(IAnsiConsole console, ErrorConsole errors, DownloadService downloads) : AsyncCommand<DownloadListCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[famille]")]
        [Description("windows11, windows10 ou server.")]
        public string? Family { get; set; }

        [CommandOption("--release <VERSION>")]
        [Description("Version (25H2, 22H2, 2022…).")]
        public string? Release { get; set; }

        [CommandOption("--language <LANGUE>")]
        [Description("Langue (fr-FR).")]
        public string? Language { get; set; }

        [CommandOption("--arch <ARCHITECTURE>")]
        [Description("x64, arm64 ou x86.")]
        public string? Architecture { get; set; }

        [CommandOption("--edition <EDITION>")]
        [Description("Famille d'éditions (consumer, business, enterprise, ltsc, iotLtsc, server…) ou édition (Professional).")]
        public string? Edition { get; set; }

        [CommandOption("--catalog <ADRESSE>")]
        [Description("Ajoute un catalogue de Microsoft (products.xml ou .cab ; adresse https ou fichier).")]
        public string? Catalog { get; set; }

        [CommandOption("--refresh")]
        [Description("Relit les catalogues de Microsoft.")]
        public bool Refresh { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON.")]
        public bool Json { get; set; }

        public override ValidationResult Validate() =>
            Family is not null && DownloadService.ParseFamily(Family) is null ? ValidationResult.Error($"Famille inconnue : « {Family} ». Valeurs : windows11, windows10, server.")
            : Architecture is not null && ImageArchitectures.Parse(Architecture) is null ? ValidationResult.Error($"Architecture inconnue : « {Architecture} ». Valeurs : x64, arm64, x86.")
            : ValidationResult.Success();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        if (settings.Catalog is not null)
        {
            var imported = await downloads.ImportAsync(settings.Catalog, cancellationToken).ConfigureAwait(false);
            errors.Console.WriteNote($"Catalogue ajouté : {imported.Count} images.");
        }

        var (all, problems) = await downloads.ListAsync(DownloadService.ParseFamily(settings.Family), settings.Refresh, cancellationToken).ConfigureAwait(false);
        foreach (var problem in problems)
        {
            errors.Console.WriteWarning(problem);
        }

        var family = Enum.TryParse<DownloadEditionFamily>(settings.Edition, ignoreCase: true, out var parsed) && !char.IsDigit(settings.Edition![0]) ? parsed : (DownloadEditionFamily?)null;
        var query = new DownloadQuery
        {
            Version = settings.Release,
            Language = settings.Language,
            Architecture = ImageArchitectures.Parse(settings.Architecture),
            EditionFamily = family,
            Edition = family is null ? settings.Edition : null,
        };
        var images = all.Where(query.Matches).ToList();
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
        [Description("windows11, windows10, server, ou identifiant d'une image.")]
        public string Image { get; set; } = string.Empty;
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var family = DownloadService.ParseFamily(settings.Image);
        var address = family is { } known ? downloads.PageOf(known) : null;
        if (family is null)
        {
            var (images, _) = await downloads.ListAsync(DownloadService.ParseFamily(settings.Image.Split('-')[0]), refresh: false, cancellationToken).ConfigureAwait(false);
            var image = images.FirstOrDefault(i => i.Id.Equals(settings.Image.Trim(), StringComparison.OrdinalIgnoreCase) || DownloadService.GroupId(i).Equals(settings.Image.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw new CliException(ExitCodes.InvalidArguments, $"Image inconnue : {settings.Image}.", "Identifiants : ntlike download list");
            address = image.PageAddress ?? downloads.PageOf(image.Family);
        }

        if (address is null)
        {
            errors.Console.WriteError("aucune page connue.");
            return ExitCodes.Error;
        }

        console.WriteRawLine(address);
        return ExitCodes.Success;
    }
}
