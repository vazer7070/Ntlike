using System.ComponentModel;
using System.Globalization;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Presets;

/// <summary>Résumé d'un preset en JSON.</summary>
internal sealed record PresetSummaryJson
{
    public required string Name { get; init; }

    public string? Description { get; init; }

    public string? Author { get; init; }

    public DateTimeOffset? CreatedAt { get; init; }

    public DateTimeOffset? ModifiedAt { get; init; }

    public required string PresetFile { get; init; }

    /// <summary>Version du format lue dans le fichier.</summary>
    public required int SchemaVersion { get; init; }

    /// <summary>Sections qui changent quelque chose.</summary>
    public required IReadOnlyList<PresetSummarySection> Sections { get; init; }

    /// <summary>Propriétés qui contiennent un secret, et son mode de stockage ; jamais sa valeur.</summary>
    public required IReadOnlyList<PresetSecretJson> Secrets { get; init; }

    /// <summary>Problèmes de lecture (propriétés inconnues, valeurs ignorées, migration).</summary>
    public required IReadOnlyList<IssueJson> Issues { get; init; }
}

/// <summary>Secret d'un preset : propriété, usage et stockage.</summary>
internal sealed record PresetSecretJson(string Path, string Purpose, SecretStorage Storage);

/// <summary>Résume ce que change un preset.</summary>
internal sealed class PresetShowCommand(IAnsiConsole console, ErrorConsole errors) : Command<PresetShowCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<preset>")]
        [Description("Fichier preset (*.ntlike.json).")]
        public string PresetPath { get; set; } = string.Empty;

        [CommandOption("--json")]
        [Description("Sortie JSON (sections actives, réglages, propriétés qui contiennent un secret).")]
        public bool Json { get; set; }
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var loaded = PresetFiles.Load(settings.PresetPath);
        var preset = loaded.Preset;
        var secrets = PresetSecrets.Find(preset);

        // Un secret en clair pourrait aussi se trouver ailleurs dans le preset (argument d'un script, description).
        var masker = new SecretMasker(secrets.Where(s => s.Secret.Storage == SecretStorage.Plain).Select(s => s.Secret.Data ?? string.Empty));
        var sections = PresetSummary.Describe(preset).Select(s => Mask(s, masker)).ToList();
        if (settings.Json)
        {
            console.WriteJson(new PresetSummaryJson
            {
                Name = preset.Name,
                Description = preset.Description,
                Author = preset.Author,
                CreatedAt = preset.CreatedAt,
                ModifiedAt = preset.ModifiedAt,
                PresetFile = settings.PresetPath,
                SchemaVersion = loaded.SourceSchemaVersion,
                Sections = sections,
                Secrets = secrets.Select(s => new PresetSecretJson(s.Path, s.Purpose, s.Secret.Storage)).ToList(),
                Issues = IssueReport.ToJson(loaded.Issues, masker),
            });
            return ExitCodes.Success;
        }

        WriteHeader(preset, settings.PresetPath, loaded.SourceSchemaVersion);
        if (sections.Count == 0)
        {
            console.WriteRawLine("Ce preset ne change rien à l'image.");
        }

        foreach (var section in sections)
        {
            console.WriteMarkupLine($"[bold]{section.Title}[/]");
            foreach (var group in section.Groups)
            {
                console.WriteRawLine(group.Items.Count == 0 ? $"  - {group.Title}" : $"  - {group.Title} ({group.Items.Count}) :");
                foreach (var item in group.Items)
                {
                    console.WriteRawLine($"      {item}");
                }
            }

            console.WriteRawLine();
        }

        if (secrets.Count > 0)
        {
            console.WriteMarkupLine($"[bold]{"Secrets"}[/]");
            foreach (var secret in secrets)
            {
                console.WriteRawLine($"  - {secret.Path} : {SecretStorageLabel(secret.Secret)}");
            }

            console.WriteRawLine();
        }

        IssueReport.Write(errors.Console, loaded.Issues, masker);
        return ExitCodes.Success;
    }

    private void WriteHeader(Preset preset, string path, int schemaVersion)
    {
        var table = ConsoleOutput.CreatePropertyTable();
        table.AddTextRow("Nom", preset.Name);
        Add("Description", preset.Description);
        Add("Auteur", preset.Author);
        Add("Créé le", Date(preset.CreatedAt));
        Add("Modifié le", preset.ModifiedAt == preset.CreatedAt ? null : Date(preset.ModifiedAt));
        table.AddTextRow("Fichier", path);
        table.AddTextRow("Version du format", schemaVersion == Preset.CurrentSchemaVersion
            ? schemaVersion.ToString(CultureInfo.InvariantCulture)
            : $"{schemaVersion} (actuelle : {Preset.CurrentSchemaVersion} ; ntlike preset upgrade)");
        console.WriteFull(table);

        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                table.AddTextRow(label, value);
            }
        }

        static string? Date(DateTimeOffset? date) => date?.ToString("dd/MM/yyyy HH:mm zzz", CultureInfo.InvariantCulture);
    }

    private static PresetSummarySection Mask(PresetSummarySection section, SecretMasker masker) =>
        section with { Groups = section.Groups.Select(g => new PresetSummaryGroup(masker.Apply(g.Title), g.Items.Select(masker.Apply).ToList())).ToList() };

    private static string SecretStorageLabel(SecretValue secret) => secret.Storage switch
    {
        SecretStorage.Prompt => "demandé à la construction",
        SecretStorage.Environment => $"variable d'environnement {secret.Data}",
        SecretStorage.Protected => $"chiffré ({secret.Protector})",
        _ => secret.IsEmpty ? "vide" : "en clair dans le preset",
    };
}

/// <summary>Met un preset à la version actuelle du format.</summary>
internal sealed class PresetUpgradeCommand(IAnsiConsole console, ErrorConsole errors) : Command<PresetUpgradeCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<preset>")]
        [Description("Fichier preset (*.ntlike.json).")]
        public string PresetPath { get; set; } = string.Empty;

        [CommandOption("-o|--output <FICHIER>")]
        [Description("Fichier à écrire. Sans cette option, le preset est remplacé s'il doit être converti ; l'original est conservé avec l'extension .bak.")]
        public string? Output { get; set; }

        [CommandOption("--force")]
        [Description("Remplace le fichier indiqué par -o s'il existe déjà.")]
        public bool Force { get; set; }

        public override ValidationResult Validate() => Force && string.IsNullOrWhiteSpace(Output)
            ? ValidationResult.Error("--force n'a de sens qu'avec -o|--output.")
            : ValidationResult.Success();
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var loaded = PresetFiles.Load(settings.PresetPath);
        IssueReport.Write(errors.Console, loaded.Issues, SecretMasker.Default);
        if (string.IsNullOrWhiteSpace(settings.Output))
        {
            return UpgradeInPlace(settings.PresetPath, loaded.Preset, loaded.SourceSchemaVersion, loaded.WasMigrated);
        }

        var output = PresetNewCommand.WithExtension(settings.Output.Trim());
        OutputFiles.EnsureCanWrite(output, settings.Force);
        var path = Save(output, loaded.Preset);
        console.WriteMarkupLine($"Preset enregistré à la version {Preset.CurrentSchemaVersion} du format : [bold]{path}[/]");
        WriteLosses(errors.Console);
        return ExitCodes.Success;
    }

    /// <summary>
    /// Remplace le fichier s'il a été converti ; un preset déjà à jour n'est pas touché (ses commentaires sont conservés).
    /// </summary>
    internal int UpgradeInPlace(string presetPath, Preset preset, int sourceVersion, bool migrated)
    {
        if (!migrated)
        {
            console.WriteMarkupLine($"Rien à faire : le preset utilise déjà la version {Preset.CurrentSchemaVersion} du format.");
            return ExitCodes.Success;
        }

        var path = HostPaths.ToAbsolute(presetPath);
        var backup = FreeBackupName(path);
        try
        {
            File.Copy(path, backup, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CliException(ExitCodes.Error, $"Copie de sauvegarde impossible : {backup} ({ex.Message})", "Le preset n'a pas été modifié. Indiquez un autre fichier avec -o.", ex);
        }

        // Réécriture du même fichier, dont les droits d'accès sont ainsi conservés ; la copie .bak protège d'une interruption.
        Save(path, preset);
        console.WriteMarkupLine($"Preset converti de la version {sourceVersion} à la version {Preset.CurrentSchemaVersion} du format : [bold]{path}[/]");
        console.WriteMarkupLine($"Original conservé : {backup}");
        WriteLosses(errors.Console);
        return ExitCodes.Success;
    }

    private static string Save(string path, Preset preset) =>
        OutputFiles.WriteBytes(path, PresetSerializer.SaveToUtf8Bytes(preset), sensitive: PresetSecrets.HasPlainSecrets(preset));

    private static void WriteLosses(IAnsiConsole errors) =>
        errors.WriteNote("Les commentaires, la propriété $schema et les propriétés inconnues ne sont pas repris dans le fichier enregistré.");

    private static string FreeBackupName(string path)
    {
        var name = path + ".bak";
        for (var i = 2; File.Exists(name); i++)
        {
            name = string.Create(CultureInfo.InvariantCulture, $"{path}.{i}.bak");
        }

        return name;
    }
}

/// <summary>Produit le schéma JSON des presets.</summary>
internal sealed class PresetSchemaCommand(IAnsiConsole console, ErrorConsole errors) : Command<PresetSchemaCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandOption("-o|--output <FICHIER>")]
        [Description("Fichier à écrire (remplacé s'il existe). Sans cette option, le schéma est écrit sur la sortie standard.")]
        public string? Output { get; set; }
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var schema = PresetSchema.Generate();
        if (string.IsNullOrWhiteSpace(settings.Output))
        {
            console.WriteRaw(schema);
            return ExitCodes.Success;
        }

        var path = OutputFiles.WriteText(settings.Output, schema);
        console.WriteMarkupLine($"Schéma JSON des presets : [bold]{path}[/]");
        errors.Console.WriteNote("Ajoutez au preset la propriété \"$schema\" avec le chemin de ce fichier pour profiter de la saisie assistée dans un éditeur.");
        return ExitCodes.Success;
    }
}
