using System.ComponentModel;
using System.Globalization;
using Ntlike.Core.Conversion;
using Ntlike.Core.Utilities;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Conversion;

/// <summary>Renomme, range, copie et supprime les éditions d'une image, sur le fichier lui-même ou sur une copie.</summary>
internal sealed class ImageEditCommand(ConversionRunner conversions) : AsyncCommand<ImageEditCommand.Settings>
{
    internal sealed class Settings : ConversionSettings
    {
        [CommandArgument(0, "<image>")]
        [Description("WIM, ESD, SWM ou dossier de support.")]
        public string Image { get; set; } = string.Empty;

        [CommandOption("-n|--name <INDEX=NOM>")]
        [Description("Nom d'une édition, et celui que montre l'installation ; répétable.")]
        public string[] Rename { get; set; } = [];

        [CommandOption("--describe <INDEX=TEXTE>")]
        [Description("Description d'une édition ; répétable.")]
        public string[] Describe { get; set; } = [];

        [CommandOption("--display-name <INDEX=NOM>")]
        [Description("Nom montré par l'installation, s'il diffère ; répétable.")]
        public string[] DisplayName { get; set; } = [];

        [CommandOption("--display-description <INDEX=TEXTE>")]
        [Description("Description montrée par l'installation, si elle diffère ; répétable.")]
        public string[] DisplayDescription { get; set; } = [];

        [CommandOption("--edition-id <INDEX=ID>")]
        [Description("Identifiant d'édition (Professional, Enterprise…) ; répétable.")]
        public string[] EditionId { get; set; } = [];

        [CommandOption("--duplicate <INDEX=NOM>")]
        [Description("Copie une édition à la fin, sous un autre nom ; répétable.")]
        public string[] Duplicate { get; set; } = [];

        [CommandOption("--delete <INDEX>")]
        [Description("Supprime une édition ; répétable.")]
        public int[] Delete { get; set; } = [];

        [CommandOption("--order <INDEX>")]
        [Description("Éditions en tête, dans cet ordre ; répétable. Les autres suivent.")]
        public int[] Order { get; set; } = [];

        [CommandOption("-o|--output <CHEMIN>")]
        [Description("Copie à écrire, selon son extension comme image convert. Par défaut : l'image elle-même, après confirmation.")]
        public string? Output { get; set; }

        internal IEnumerable<(string Option, string[] Values)> Texts =>
            [("--name", Rename), ("--describe", Describe), ("--display-name", DisplayName), ("--display-description", DisplayDescription), ("--edition-id", EditionId), ("--duplicate", Duplicate)];

        public override ValidationResult Validate()
        {
            if (string.IsNullOrWhiteSpace(Image))
            {
                return ValidationResult.Error("Indiquez l'image à modifier.");
            }

            if (Texts.SelectMany(t => t.Values.Select(v => (t.Option, Value: v))).FirstOrDefault(t => Parse(t.Value) is null) is { Option: { } option, Value: var wrong })
            {
                return ValidationResult.Error($"{option} {wrong} : attendu INDEX=TEXTE, par exemple 2=Atelier.");
            }

            return Texts.All(t => t.Values.Length == 0) && Delete.Length == 0 && Order.Length == 0
                ? ValidationResult.Error("Rien à modifier : --name, --describe, --edition-id, --duplicate, --delete ou --order.")
                : base.Validate();
        }

        internal static (int Index, string Text)? Parse(string value) =>
            value.IndexOf('=') is > 0 and var at && int.TryParse(value[..at], NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? (index, value[(at + 1)..].Trim()) : null;
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        conversions.Demand(settings);
        var source = conversions.Read(settings.Image, cancellationToken);
        if (source.Kind is not (ConversionSourceKind.Image or ConversionSourceKind.MediaFolder))
        {
            throw new CliException(ExitCodes.InvalidArguments, "Un ISO ou un disque virtuel ne se modifie pas sur place.", "« ntlike image convert » en fait une autre image.");
        }

        var output = settings.Output is null ? source.Path : HostPaths.ToAbsolute(settings.Output);
        var isSame = WinPath.EqualsPath(output, source.Path);
        var known = ConversionNames.FromExtension(output);
        var result = isSame ? source.IsMedia ? ConversionResult.Folder : ConversionResult.Image : known?.Result ?? ConversionResult.Folder;
        var request = new ConversionRequest
        {
            Sources = [source],
            Editions = Edit(settings, source),
            Result = result,
            Destination = output,
            Format = result == ConversionResult.Image ? known?.Format : null,
            Compression = settings.CompressionChoice,
            PartSizeMb = ConversionRequest.PartSizeOf(source),
            CheckIntegrity = !settings.NoIntegrity,
            Overwrite = settings.Force || isSame,
            WorkspaceRoot = HostPaths.ToAbsolute(settings.Workspace),
            Timestamp = conversions.Now,
        };
        var image = source.IsMedia ? Path.Combine(source.Path, "sources", source.MediaImage!) : source.Path;
        return await conversions.RunAsync(settings, request, isSame ? $"Remplacer {string.Join(", ", conversions.FindForeignParts(request).Prepend(image))} ?" : null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Éditions du résultat ; les numéros des options sont ceux de l'image avant la commande.</summary>
    internal static IReadOnlyList<ConversionEdition> Edit(Settings settings, ConversionSource source)
    {
        var editions = source.Images.ToDictionary(i => i.Info.Index, i => new ConversionEdition(0, i.Info.Index));
        Change(settings.Rename, (e, text) => e with { Name = text });
        Change(settings.Describe, (e, text) => e with { Description = text });
        Change(settings.DisplayName, (e, text) => e with { DisplayName = text });
        Change(settings.DisplayDescription, (e, text) => e with { DisplayDescription = text });
        Change(settings.EditionId, (e, text) => e with { Flags = text });
        var copies = settings.Duplicate.Select(d => Settings.Parse(d)!.Value).Select(d => Find(d.Index) with { Name = d.Text }).ToList();
        foreach (var index in settings.Order.Concat(settings.Delete))
        {
            Find(index);
        }

        return [.. settings.Order.Distinct().Concat(source.Images.Select(i => i.Info.Index).Except(settings.Order)).Except(settings.Delete).Select(i => editions[i]), .. copies];

        ConversionEdition Find(int index) => editions.GetValueOrDefault(index)
            ?? throw new CliException(ExitCodes.InvalidArguments, $"Aucune édition {index} dans {source.Path}.", $"Éditions : {string.Join(", ", source.Images.Select(i => $"{i.Info.Index} ({i.AsShown().Name})"))}.");

        void Change(string[] values, Func<ConversionEdition, string, ConversionEdition> change)
        {
            foreach (var value in values)
            {
                var (index, text) = Settings.Parse(value)!.Value;
                editions[index] = change(Find(index), text);
            }
        }
    }
}
