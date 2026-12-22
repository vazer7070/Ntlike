using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Build;

/// <summary>Contrôle d'un preset en JSON.</summary>
internal sealed record ValidationJson
{
    public required string Preset { get; init; }

    public required string PresetFile { get; init; }

    /// <summary>Version de schéma lue dans le fichier.</summary>
    public required int SchemaVersion { get; init; }

    /// <summary>Le preset a été converti depuis une version antérieure du schéma (à réenregistrer : <c>ntlike preset upgrade</c>).</summary>
    public required bool Migrated { get; init; }

    /// <summary>Source utilisée pour les contrôles de planification ; absente si seul le preset a été contrôlé.</summary>
    public string? Source { get; init; }

    public required bool Valid { get; init; }

    public required IssueCounts IssueCounts { get; init; }

    public required IReadOnlyList<IssueJson> Issues { get; init; }

    public required IReadOnlyList<string> Notes { get; init; }
}

/// <summary>Contrôle un preset, et le plan si une source est indiquée.</summary>
internal sealed class ValidateCommand(IAnsiConsole console, ErrorConsole errors, PlanPreparer preparer) : AsyncCommand<ValidateCommand.Settings>
{
    internal sealed class Settings : PlanPreparationSettings
    {
        [CommandOption("--json")]
        [Description("Sortie JSON (validité, nombre de problèmes par gravité, liste des problèmes).")]
        public bool Json { get; set; }

        [CommandOption("--strict")]
        [Description("Les avertissements donnent aussi le code de sortie 3.")]
        public bool Strict { get; set; }

        [CommandOption("--resolve-secrets")]
        [Description("Avec --source : lit réellement les secrets du preset au lieu de valeurs fictives, pour vérifier qu'ils sont disponibles.")]
        public bool ResolveSecrets { get; set; }

        /// <summary>Sans source, seul le preset est contrôlé.</summary>
        protected override bool SourceRequired => false;
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        PresetLoadResult loaded;
        IReadOnlyList<ValidationIssue> issues;
        IReadOnlyList<string> notes = [];
        var masker = SecretMasker.Default;
        if (string.IsNullOrWhiteSpace(settings.Source))
        {
            loaded = PresetFiles.Load(settings.PresetPath);
            issues = [.. loaded.Issues, .. PresetValidator.Validate(loaded.Preset, PresetValidationContexts.FromCatalogs())];
        }
        else
        {
            var options = new PlanPreparationOptions(settings.ResolveSecrets ? SecretMode.Resolve : SecretMode.Placeholder, !settings.NoSourceInfo, RequireInspection: false)
            {
                OnlineUpdates = settings.OnlineUpdates(OnlineUpdateMode.Offline),
            };
            var prepared = await preparer.PrepareAsync(settings, options, errors.ForPrompts(console), errors.Console.WriteNote, cancellationToken).ConfigureAwait(false);
            loaded = prepared.Loaded;
            issues = prepared.Issues;
            notes = prepared.Notes;
            masker = prepared.Masker;
        }

        var exitCode = IssueReport.ExitCode(issues, settings.Strict);
        if (settings.Json)
        {
            console.WriteJson(new ValidationJson
            {
                Preset = loaded.Preset.Name,
                PresetFile = settings.PresetPath,
                SchemaVersion = loaded.SourceSchemaVersion,
                Migrated = loaded.WasMigrated,
                Source = string.IsNullOrWhiteSpace(settings.Source) ? null : settings.Source,
                Valid = exitCode == ExitCodes.Success,
                IssueCounts = IssueCounts.Of(issues),
                Issues = IssueReport.ToJson(issues, masker),
                Notes = notes,
            });
            return exitCode;
        }

        foreach (var note in notes)
        {
            console.WriteNote(note);
        }

        IssueReport.Write(console, issues, masker);
        var (color, verdict) = exitCode == ExitCodes.Success ? ("green", "Preset valide") : ("red", "Preset non valide");
        console.WriteFull(new Markup($"[bold {color}]{verdict}[/] : {Markup.Escape(loaded.Preset.Name)} ({Markup.Escape(IssueCounts.Of(issues).Describe())})."));
        console.WriteRawLine();
        if (string.IsNullOrWhiteSpace(settings.Source))
        {
            console.WriteNote("Seul le preset a été contrôlé : ajoutez --source pour contrôler aussi le plan (fichiers d'entrée, édition, outils).");
        }

        return exitCode;
    }
}
