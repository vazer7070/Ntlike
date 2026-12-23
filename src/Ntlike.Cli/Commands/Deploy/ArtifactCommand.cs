using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Deploy;

/// <summary>Options communes à la génération des artefacts de déploiement sans construction.</summary>
internal abstract class ArtifactSettings : PresetSourceSettings
{
    [CommandOption("-o|--output <DOSSIER>")]
    [Description("Dossier de sortie. Obligatoire.")]
    public string? Output { get; set; }

    [CommandOption("--no-secrets")]
    [Description("Remplace les secrets par des valeurs fictives.")]
    public bool NoSecrets { get; set; }

    [CommandOption("--strict")]
    [Description("Un avertissement donne aussi le code de sortie 3.")]
    public bool Strict { get; set; }

    protected override bool SourceRequired => false;

    public override ValidationResult Validate() => string.IsNullOrWhiteSpace(Output)
        ? ValidationResult.Error("L'option --output est obligatoire (dossier de sortie).")
        : base.Validate();
}

/// <summary>Déroulement commun : préparation, problèmes, écriture, liste des fichiers.</summary>
internal abstract class ArtifactCommand<TSettings>(IAnsiConsole console, ErrorConsole errors, DeploymentArtifacts generator) : AsyncCommand<TSettings>
    where TSettings : ArtifactSettings
{
    protected IAnsiConsole Console => console;

    protected ErrorConsole Errors => errors;

    protected abstract ArtifactKind Kind { get; }

    /// <summary>Codes sans objet hors construction.</summary>
    protected virtual IReadOnlyCollection<string> HiddenIssueCodes => [];

    public sealed override async Task<int> ExecuteAsync(CommandContext context, TSettings settings, CancellationToken cancellationToken)
    {
        var artifacts = await generator.PrepareAsync(
            settings,
            Kind,
            settings.NoSecrets,
            (preset, notes) => Configure(settings, preset, notes),
            step => Keeps(settings, step),
            errors.ForPrompts(console),
            errors.Console.WriteNote,
            cancellationToken).ConfigureAwait(false);
        foreach (var note in artifacts.Notes)
        {
            console.WriteNote(note);
        }

        var issues = artifacts.Issues.Where(i => !HiddenIssueCodes.Contains(i.Code) && Concerns(settings, i)).Distinct().ToList();
        IssueReport.Write(console, issues, artifacts.Masker);
        var exitCode = IssueReport.ExitCode(issues, settings.Strict);
        if (exitCode != ExitCodes.Success)
        {
            errors.Console.WriteError($"aucun fichier écrit : {IssueCounts.Of(issues).Describe()}.");
            return exitCode;
        }

        if (artifacts.Steps.Count == 0)
        {
            throw new CliException(ExitCodes.ValidationFailed, "Les réglages de ce preset ne produisent aucun fichier.");
        }

        var directory = HostPaths.ToAbsolute(settings.Output!);
        var files = await generator.WriteAsync(artifacts, directory, InstalledDirectory(settings, artifacts, directory), errors.Console.WriteNote, cancellationToken).ConfigureAwait(false);
        foreach (var file in files)
        {
            var path = Path.Combine(directory, file.RelativePath.Replace('\\', Path.DirectorySeparatorChar));
            console.WriteMarkupLine($"{path}[yellow]{(file.Sensitive ? artifacts.HasPlaceholders ? "  (secrets fictifs)" : "  (secrets)" : string.Empty)}[/]");
        }

        return await CompleteAsync(settings, artifacts, directory, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Adapte le preset en mémoire à la génération demandée (le fichier n'est jamais modifié).</summary>
    protected abstract void Configure(TSettings settings, Preset preset, ICollection<string> notes);

    /// <summary>Étape à garder parmi celles de la famille.</summary>
    protected virtual bool Keeps(TSettings settings, PlanStep step) => true;

    /// <summary>Problème à montrer.</summary>
    protected virtual bool Concerns(TSettings settings, ValidationIssue issue) => true;

    /// <summary>Dossier Windows inscrit dans les scripts ; par défaut celui de l'espace de travail.</summary>
    protected virtual string InstalledDirectory(TSettings settings, ArtifactSet artifacts, string directory) => artifacts.Root;

    /// <summary>Suite de l'écriture ; retourne le code de sortie.</summary>
    protected virtual Task<int> CompleteAsync(TSettings settings, ArtifactSet artifacts, string directory, CancellationToken cancellationToken) =>
        Task.FromResult(ExitCodes.Success);
}
