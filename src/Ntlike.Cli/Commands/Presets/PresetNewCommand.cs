using System.ComponentModel;
using Ntlike.Core.Presets;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Presets;

/// <summary>Modèle de preset en JSON.</summary>
internal sealed record PresetTemplateJson(string Id, string FileName, string Name, string? Description);

/// <summary>Liste les modèles de presets fournis.</summary>
internal sealed class PresetTemplatesCommand(IAnsiConsole console) : Command<PresetTemplatesCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandOption("--json")]
        [Description("Sortie JSON (identifiant, nom de fichier, nom et description).")]
        public bool Json { get; set; }
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var templates = PresetTemplates.List();
        if (settings.Json)
        {
            console.WriteJson(templates.Select(t => new PresetTemplateJson(t.Id, t.FileName, t.Name, t.Description)).ToList());
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("Modèle", "Nom", "Description");
        foreach (var template in templates)
        {
            table.AddTextRow(template.Id, template.Name, template.Description);
        }

        console.WriteFull(table);
        console.WriteNote("Nouveau preset : ntlike preset new --template <MODELE> -o <FICHIER>.");
        return ExitCodes.Success;
    }
}

/// <summary>Crée un preset, vide ou à partir d'un modèle.</summary>
internal sealed class PresetNewCommand(IAnsiConsole console, ErrorConsole errors, IHostEnvironment host) : Command<PresetNewCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandOption("-o|--output <FICHIER>")]
        [Description("Fichier à créer (.ntlike.json ajouté si le nom n'a pas d'extension). Sans cette option, le preset est écrit sur la sortie standard.")]
        public string? Output { get; set; }

        [CommandOption("-t|--template <MODELE>")]
        [Description("Modèle de départ (« ntlike preset templates ») ; sans modèle, le preset ne change rien à l'image.")]
        public string? Template { get; set; }

        [CommandOption("-n|--name <NOM>")]
        [Description("Nom du preset (affiché, et utilisé pour nommer l'ISO). Par défaut : celui du modèle, ou celui du fichier.")]
        public string? Name { get; set; }

        [CommandOption("--description <TEXTE>")]
        [Description("Description du preset.")]
        public string? Description { get; set; }

        [CommandOption("--author <AUTEUR>")]
        [Description("Auteur du preset.")]
        public string? Author { get; set; }

        [CommandOption("--force")]
        [Description("Remplace le fichier s'il existe déjà.")]
        public bool Force { get; set; }

        public override ValidationResult Validate() => Force && string.IsNullOrWhiteSpace(Output)
            ? ValidationResult.Error("--force n'a de sens qu'avec -o|--output.")
            : Name is not null && string.IsNullOrWhiteSpace(Name)
                ? ValidationResult.Error("Le nom du preset (--name) est vide.")
                : ValidationResult.Success();
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var output = string.IsNullOrWhiteSpace(settings.Output) ? null : WithExtension(settings.Output.Trim());
        var preset = Create(settings, output);
        if (output is null)
        {
            console.WriteRaw(PresetSerializer.Save(preset));
            return ExitCodes.Success;
        }

        OutputFiles.EnsureCanWrite(output, settings.Force);
        var path = OutputFiles.WriteBytes(output, PresetSerializer.SaveToUtf8Bytes(preset));
        console.WriteMarkupLine($"Preset créé : [bold]{path}[/]");
        var secrets = PresetSecrets.Find(preset);
        if (secrets.Count > 0)
        {
            console.WriteNote($"Secrets à fournir : {string.Join(", ", secrets.Select(s => s.Path))} (détail : ntlike secret check \"{path}\").");
        }

        errors.Console.WriteNote(settings.Template is null
            ? "Complétez-le avec un éditeur ou avec l'interface graphique (réglages disponibles : ntlike catalog list tweaks), puis contrôlez-le : ntlike validate."
            : "Adaptez les noms de serveurs, de domaines et les chemins du modèle, puis contrôlez le preset : ntlike validate.");
        return ExitCodes.Success;
    }

    private Preset Create(Settings settings, string? output)
    {
        // À la seconde près : le fichier reste lisible.
        var now = host.Now;
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond));
        Preset preset;
        if (string.IsNullOrWhiteSpace(settings.Template))
        {
            preset = new Preset { CreatedAt = now, ModifiedAt = now };
            if (output is not null)
            {
                preset.Name = NameFromFile(output);
            }
        }
        else if (PresetTemplates.Find(settings.Template) is { } template)
        {
            preset = PresetTemplates.Create(template.Id, now);
        }
        else
        {
            throw new CliException(
                ExitCodes.InvalidArguments,
                $"Modèle de preset inconnu : « {settings.Template} ».",
                $"Modèles disponibles : {string.Join(", ", PresetTemplates.List().Select(t => t.Id))}.");
        }

        preset.Name = settings.Name?.Trim() ?? preset.Name;
        preset.Description = string.IsNullOrWhiteSpace(settings.Description) ? preset.Description : settings.Description.Trim();
        preset.Author = string.IsNullOrWhiteSpace(settings.Author) ? preset.Author : settings.Author.Trim();
        return preset;
    }

    /// <summary>Ajoute l'extension des presets à un nom qui n'en a pas (« poste » -> « poste.ntlike.json »).</summary>
    internal static string WithExtension(string path) => Path.HasExtension(path) ? path : path + PresetSerializer.FileExtension;

    private static string NameFromFile(string path)
    {
        var name = Path.GetFileName(path);
        return name.EndsWith(PresetSerializer.FileExtension, StringComparison.OrdinalIgnoreCase) && name.Length > PresetSerializer.FileExtension.Length
            ? name[..^PresetSerializer.FileExtension.Length]
            : Path.GetFileNameWithoutExtension(path);
    }
}
