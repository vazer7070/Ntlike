using System.ComponentModel;
using System.Globalization;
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

/// <summary>Affiche le contenu d'une source : éditions de Windows, ou système et variantes d'une image Linux.</summary>
internal sealed class InfoCommand(IAnsiConsole console, ErrorConsole errors, IHostEnvironment host, SourceInspector inspector) : AsyncCommand<InfoCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<source>")]
        [Description("ISO, dossier, fichier .wim, .esd ou .swm ; disque, squashfs, archive ou .wsl pour Linux.")]
        public string Source { get; set; } = string.Empty;

        [CommandOption("-i|--index <INDEX>")]
        [Description("Ne détaille que cette édition ; option répétable. Linux : numéro, identifiant ou nom.")]
        public string[] Editions { get; set; } = [];

        [CommandOption("--json")]
        [Description("Sortie JSON.")]
        public bool Json { get; set; }

        public override ValidationResult Validate() => ImageArguments.ValidateIndexes(Editions);
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var source = HostPaths.ToAbsolute(settings.Source);
        if (LinuxImages.Read(host, source, cancellationToken) is { } linux)
        {
            var variants = LinuxImages.Select(linux, settings.Editions, source);
            if (settings.Json)
            {
                console.WriteJson(LinuxImageJson.Of(source, linux, variants));
                return ExitCodes.Success;
            }

            LinuxImageReport.WriteProperties(console, source, linux);
            LinuxImageReport.WriteVariants(console, linux, variants);
            return ExitCodes.Success;
        }

        host.RequireElevatedWindows("La lecture des éditions d'une source", ImageArguments.OtherSystemAdvice);
        var indexes = ImageArguments.ToIndexes(settings.Editions);
        var inspection = await inspector.InspectAsync(source, indexes, errors.Console.WriteNote, cancellationToken).ConfigureAwait(false);
        var images = ImageArguments.Select(inspection.Images, indexes, inspection.ImageFile);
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

/// <summary>Affiche les images d'un fichier WIM, ESD, SWM, VHD ou VHDX (boot.wim et Winre.wim compris), ou les couches d'une image Linux.</summary>
internal sealed class ImageListCommand(IAnsiConsole console, IHostEnvironment host, IDismService dism) : AsyncCommand<ImageListCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<image>")]
        [Description("Fichier image (.wim, .esd, .swm, .vhd, .vhdx) ou image Linux.")]
        public string ImageFile { get; set; } = string.Empty;

        [CommandOption("-i|--index <INDEX>")]
        [Description("N'affiche que cet index, avec ses détails ; option répétable.")]
        public string[] Editions { get; set; } = [];

        [CommandOption("--details")]
        [Description("Édition, architecture, version et langues de chaque index ; couches d'une image Linux.")]
        public bool Details { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON.")]
        public bool Json { get; set; }

        public override ValidationResult Validate() => ImageArguments.ValidateIndexes(Editions);
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var file = HostPaths.ToAbsolute(settings.ImageFile);
        if (LinuxImages.Read(host, file, cancellationToken) is { } linux)
        {
            var variants = LinuxImages.Select(linux, settings.Editions, file);
            if (settings.Json)
            {
                console.WriteJson(LinuxImageJson.Of(file, linux, variants));
                return ExitCodes.Success;
            }

            LinuxImageReport.WriteVariants(console, linux, variants);
            if (settings.Details || settings.Editions.Length > 0 || variants.Count == 0)
            {
                var used = variants.SelectMany(v => v.Layers.Concat(v.Languages.Values)).ToHashSet(StringComparer.Ordinal);
                LinuxImageReport.WriteLayers(console, linux, settings.Editions.Length == 0 ? linux.Layers : linux.Layers.Where(l => used.Contains(l.Name)));
            }

            return ExitCodes.Success;
        }

        host.RequireElevatedWindows("La lecture d'un fichier image", ImageArguments.OtherSystemAdvice);
        var indexes = ImageArguments.ToIndexes(settings.Editions);
        var images = ImageArguments.Select(await dism.GetImageInfoAsync(file, cancellationToken).ConfigureAwait(false), indexes, file).ToList();
        if (settings.Details || indexes.Count > 0)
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

    /// <summary>Même contrôle, pour une option qui accepte aussi le nom d'une variante Linux.</summary>
    public static ValidationResult ValidateIndexes(IEnumerable<string> editions) =>
        ValidateIndexes(editions.Where(e => int.TryParse(e, out _)).Select(e => int.Parse(e, CultureInfo.InvariantCulture)));

    /// <summary>Index d'éditions de Windows.</summary>
    /// <exception cref="CliException">Un nom a été indiqué : seules les variantes d'une image Linux en ont un.</exception>
    public static IReadOnlyList<int> ToIndexes(IEnumerable<string> editions) => editions
        .Select(e => int.TryParse(e, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            ? index
            : throw new CliException(ExitCodes.InvalidArguments, $"Index invalide : {e}.", "Une édition de Windows se désigne par son numéro."))
        .Distinct().Order().ToList();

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
