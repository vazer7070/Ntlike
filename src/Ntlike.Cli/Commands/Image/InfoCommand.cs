using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Image;

/// <summary>Éditions d'une source en JSON.</summary>
internal sealed record SourceInfoJson
{
    public required string Source { get; init; }

    public SourceKind? Kind { get; init; }

    public required string ImageFile { get; init; }

    public string? IsoLabel { get; init; }

    public required IReadOnlyList<EditionJson> Editions { get; init; }
}

/// <summary>Affiche les éditions d'une source : ISO, dossier de support, WIM, ESD ou SWM.</summary>
internal sealed class InfoCommand(IAnsiConsole console, ErrorConsole errors, IHostEnvironment host, SourceInspector inspector) : AsyncCommand<InfoCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<source>")]
        [Description("ISO, dossier de support Windows, ou fichier .wim, .esd ou .swm.")]
        public string Source { get; set; } = string.Empty;

        [CommandOption("-i|--index <INDEX>")]
        [Description("Ne détaille que cette édition ; option répétable. Par défaut : toutes.")]
        public int[] Indexes { get; set; } = [];

        [CommandOption("--json")]
        [Description("Sortie JSON (nature de la source, fichier image, éditions).")]
        public bool Json { get; set; }

        public override ValidationResult Validate() => ImageArguments.ValidateIndexes(Indexes);
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        host.RequireElevatedWindows("La lecture des éditions d'une source", ImageArguments.OtherSystemAdvice);
        var source = HostPaths.ToAbsolute(settings.Source);
        var inspection = await inspector.InspectAsync(source, settings.Indexes, errors.Console.WriteNote, cancellationToken).ConfigureAwait(false);
        var images = ImageArguments.Select(inspection.Images, settings.Indexes, inspection.ImageFile);
        if (settings.Json)
        {
            console.WriteJson(new SourceInfoJson
            {
                Source = source,
                Kind = inspection.Kind,
                ImageFile = inspection.ImageFile,
                IsoLabel = inspection.IsoLabel,
                Editions = images.Select(EditionJson.Of).ToList(),
            });
            return ExitCodes.Success;
        }

        var properties = ConsoleOutput.CreatePropertyTable();
        properties.AddTextRow("Source", source);
        properties.AddTextRow("Nature", KindLabel(inspection.Kind));
        if (inspection.IsoLabel is not null)
        {
            properties.AddTextRow("Étiquette", inspection.IsoLabel);
        }

        properties.AddTextRow("Fichier image", inspection.ImageFile);
        console.WriteFull(properties);
        EditionReport.Write(console, images);
        return ExitCodes.Success;
    }

    private static string KindLabel(SourceKind kind) => kind switch
    {
        SourceKind.Iso => "ISO",
        SourceKind.MediaFolder => "support d'installation",
        _ => "fichier image",
    };
}

/// <summary>Affiche les images d'un fichier WIM, ESD, SWM, VHD ou VHDX (boot.wim et Winre.wim compris).</summary>
internal sealed class ImageListCommand(IAnsiConsole console, IHostEnvironment host, IDismService dism) : AsyncCommand<ImageListCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<image>")]
        [Description("Fichier image (.wim, .esd, .swm, .vhd, .vhdx).")]
        public string ImageFile { get; set; } = string.Empty;

        [CommandOption("-i|--index <INDEX>")]
        [Description("N'affiche que cet index, avec ses détails ; option répétable.")]
        public int[] Indexes { get; set; } = [];

        [CommandOption("-d|--details")]
        [Description("Lit aussi l'édition, l'architecture, la version et les langues de chaque index (une commande DISM par index).")]
        public bool Details { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON (fichier image, éditions).")]
        public bool Json { get; set; }

        public override ValidationResult Validate() => ImageArguments.ValidateIndexes(Indexes);
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        host.RequireElevatedWindows("La lecture d'un fichier image", ImageArguments.OtherSystemAdvice);
        var file = HostPaths.ToAbsolute(settings.ImageFile);
        var images = ImageArguments.Select(await dism.GetImageInfoAsync(file, cancellationToken).ConfigureAwait(false), settings.Indexes, file).ToList();
        if (settings.Details || settings.Indexes.Length > 0)
        {
            for (var i = 0; i < images.Count; i++)
            {
                images[i] = await dism.GetImageInfoAsync(file, images[i].Index, cancellationToken).ConfigureAwait(false);
            }
        }

        if (settings.Json)
        {
            console.WriteJson(new SourceInfoJson { Source = file, ImageFile = file, Editions = images.Select(EditionJson.Of).ToList() });
            return ExitCodes.Success;
        }

        EditionReport.Write(console, images);
        return ExitCodes.Success;
    }
}

/// <summary>Contrôles communs aux commandes qui lisent un fichier image.</summary>
internal static class ImageArguments
{
    public const string OtherSystemAdvice = "DISM n'existe que sous Windows : exécutez cette commande sur un ordinateur Windows, dans une console administrateur.";

    public static ValidationResult ValidateIndexes(IEnumerable<int> indexes) =>
        indexes.Any(i => i < 1) ? ValidationResult.Error("Les index commencent à 1.") : ValidationResult.Success();

    /// <summary>Images demandées (toutes si aucun index n'est indiqué).</summary>
    /// <exception cref="CliException">Un index demandé n'existe pas.</exception>
    public static IReadOnlyList<WimImageInfo> Select(IReadOnlyList<WimImageInfo> images, IReadOnlyCollection<int> indexes, string imageFile)
    {
        ArgumentNullException.ThrowIfNull(images);
        ArgumentNullException.ThrowIfNull(indexes);
        if (indexes.Count == 0)
        {
            return images;
        }

        var missing = indexes.Except(images.Select(i => i.Index)).ToList();
        return missing.Count == 0
            ? images.Where(i => indexes.Contains(i.Index)).ToList()
            : throw new CliException(
                ExitCodes.InvalidArguments,
                $"Index absent de {imageFile} : {string.Join(", ", missing)}.",
                $"Index disponibles : {string.Join(", ", images.Select(i => i.DisplayName))}.");
    }
}
