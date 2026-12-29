using System.ComponentModel;
using System.Globalization;
using Ntlike.Core.Conversion;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Conversion;

/// <summary>Réunit les éditions de plusieurs sources dans une image ou sur un support.</summary>
internal sealed class ImageMergeCommand(ConversionRunner conversions) : AsyncCommand<ImageMergeCommand.Settings>
{
    internal sealed class Settings : ConversionResultSettings
    {
        [CommandArgument(0, "<sources>")]
        [Description("ISO, dossiers de support, WIM, ESD, SWM, VHD ou VHDX.")]
        public string[] Sources { get; set; } = [];

        [CommandOption("-i|--index <SOURCE:INDEX>")]
        [Description("Édition à garder, dans l'ordre du résultat ; répétable. 2:6 : édition 6 de la deuxième source. Par défaut : toutes.")]
        public string[] Editions { get; set; } = [];

        [CommandOption("--media <SOURCE>")]
        [Description("Rang de la source qui donne boot.wim et les autres fichiers. Par défaut : la plus récente.")]
        public int? Media { get; set; }

        public override ValidationResult Validate() =>
            Sources.Length < 2 ? ValidationResult.Error("Indiquez au moins deux sources.")
            : Editions.FirstOrDefault(e => Parse(e) is null) is { } wrong ? ValidationResult.Error($"--index {wrong} : attendu SOURCE:INDEX, par exemple 2:6.")
            : Editions.FirstOrDefault(e => Parse(e)!.Value.Source > Sources.Length) is { } far ? ValidationResult.Error($"--index {far} : {Sources.Length} sources seulement.")
            : Media < 1 || Media > Sources.Length ? ValidationResult.Error($"--media {Media} : {Sources.Length} sources seulement.")
            : base.Validate();

        internal static (int Source, int Index)? Parse(string value) =>
            value.Split(':') is [var left, var right] && int.TryParse(left, NumberStyles.None, CultureInfo.InvariantCulture, out var source) && source > 0
            && int.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index > 0 ? (source, index) : null;
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        conversions.Demand(settings);
        var sources = settings.Sources.Select(s => conversions.Read(s, cancellationToken)).ToList();
        var request = settings.ToRequest(sources, conversions.Now) with
        {
            Editions = settings.Editions.Select(e => Settings.Parse(e)!.Value).Select(e => new ConversionEdition(e.Source - 1, e.Index)).ToList(),
            MediaSource = settings.Media - 1,
        };
        return await conversions.RunAsync(settings, request, question: null, cancellationToken).ConfigureAwait(false);
    }
}
