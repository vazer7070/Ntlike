using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Core.Presets;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Presets;

/// <summary>Modèle de preset en JSON.</summary>
internal sealed record PresetTemplateJson(string Id, string FileName, PresetSystem System, string Name, string? Description);

/// <summary>Liste les modèles de presets fournis.</summary>
internal sealed class PresetTemplatesCommand(IAnsiConsole console, IHostEnvironment host) : Command<PresetTemplatesCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandOption("-s|--source <IMAGE>")]
        [Description("Image à modifier : les modèles qui lui conviennent d'abord.")]
        public string? Source { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON (identifiant, nom de fichier, système, nom et description).")]
        public bool Json { get; set; }
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var templates = PresetTemplates.For(string.IsNullOrWhiteSpace(settings.Source) ? PresetSystem.Windows : LinuxImages.SystemOf(host, settings.Source, cancellationToken));
        if (settings.Json)
        {
            console.WriteJson(templates.Select(t => new PresetTemplateJson(t.Id, t.FileName, t.System, t.Name, t.Description)).ToList());
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("Modèle", "Système", "Nom", "Description");
        foreach (var template in templates)
        {
            table.AddTextRow(template.Id, template.System.ToString(), template.Name, template.Description);
        }

        console.WriteFull(table);
        return ExitCodes.Success;
    }
}

/// <summary>Crée un preset, vide ou à partir d'un modèle.</summary>
internal sealed class PresetNewCommand(IAnsiConsole console, IHostEnvironment host) : Command<PresetNewCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandOption("-o|--output <FICHIER>")]
        [Description("Fichier à créer. Par défaut : sortie standard.")]
        public string? Output { get; set; }

        [CommandOption("-t|--template <MODELE>")]
        [Description("Modèle de départ (« ntlike preset templates »).")]
        public string? Template { get; set; }

        [CommandOption("--system <SYSTEME>")]
        [Description("Système d'un preset vide : windows (par défaut) ou linux.")]
        public string? System { get; set; }

        [CommandOption("-s|--source <IMAGE>")]
        [Description("Image à modifier : elle donne le système du preset.")]
        public string? Source { get; set; }

        [CommandOption("-n|--name <NOM>")]
        [Description("Nom du preset. Par défaut : celui du modèle ou du fichier.")]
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
                : System is not null && ParseSystem(System) is null
                    ? ValidationResult.Error($"Système inconnu : « {System} ». Valeurs : windows, linux.")
                    : System is not null && Source is not null
                        ? ValidationResult.Error("--system et --source s'excluent.")
                        : ValidationResult.Success();

        internal static PresetSystem? ParseSystem(string value) => value.Trim().ToLowerInvariant() switch
        {
            "windows" => PresetSystem.Windows,
            "linux" => PresetSystem.Linux,
            _ => null,
        };
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var output = string.IsNullOrWhiteSpace(settings.Output) ? null : WithExtension(settings.Output.Trim());
        PresetSystem? system = settings.System is { } name ? Settings.ParseSystem(name)
            : string.IsNullOrWhiteSpace(settings.Source) ? null : LinuxImages.SystemOf(host, settings.Source, cancellationToken);
        var preset = Create(settings, output, system);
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
            console.WriteNote($"Secrets à fournir : {string.Join(", ", secrets.Select(s => s.Path))}.");
        }

        return ExitCodes.Success;
    }

    private Preset Create(Settings settings, string? output, PresetSystem? system)
    {
        // À la seconde près : le fichier reste lisible.
        var now = host.Now;
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond));
        Preset preset;
        if (string.IsNullOrWhiteSpace(settings.Template))
        {
            preset = new Preset { System = system ?? PresetSystem.Windows, CreatedAt = now, ModifiedAt = now };
            if (output is not null)
            {
                preset.Name = NameFromFile(output);
            }
        }
        else if (PresetTemplates.Find(settings.Template) is { } template)
        {
            preset = system is null || template.System == system
                ? PresetTemplates.Create(template.Id, now)
                : throw new CliException(ExitCodes.InvalidArguments, $"Le modèle « {template.Id} » est pour {template.System}.", Available(system));
        }
        else
        {
            throw new CliException(
                ExitCodes.InvalidArguments,
                $"Modèle de preset inconnu : « {settings.Template} ».",
                Available(system));
        }

        preset.Name = settings.Name?.Trim() ?? preset.Name;
        preset.Description = string.IsNullOrWhiteSpace(settings.Description) ? preset.Description : settings.Description.Trim();
        preset.Author = string.IsNullOrWhiteSpace(settings.Author) ? preset.Author : settings.Author.Trim();
        return preset;
    }

    private static string Available(PresetSystem? system) =>
        $"Modèles disponibles : {string.Join(", ", PresetTemplates.For(system ?? PresetSystem.Windows).Select(t => t.Id))}.";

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
