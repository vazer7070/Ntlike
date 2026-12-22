using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Deploy;

/// <summary>Options communes à la génération des artefacts de déploiement sans construction.</summary>
internal abstract class ArtifactSettings : PresetSourceSettings
{
    [CommandOption("-o|--output <DOSSIER>")]
    [Description("Dossier où écrire les fichiers (créé au besoin ; les fichiers de même nom sont remplacés). Obligatoire.")]
    public string? Output { get; set; }

    [CommandOption("--no-secrets")]
    [Description("Remplace les secrets par des valeurs fictives, sans rien lire ni demander : relecture des fichiers, qui ne sont alors pas utilisables tels quels.")]
    public bool NoSecrets { get; set; }

    [CommandOption("--strict")]
    [Description("Les avertissements donnent aussi le code de sortie 3 (aucun fichier n'est écrit).")]
    public bool Strict { get; set; }

    protected override bool SourceRequired => false;

    public override ValidationResult Validate() => string.IsNullOrWhiteSpace(Output)
        ? ValidationResult.Error("L'option --output est obligatoire (dossier où écrire les fichiers).")
        : base.Validate();
}

/// <summary>Déroulement commun : préparation, problèmes, écriture, liste des fichiers et marche à suivre.</summary>
internal abstract class ArtifactCommand<TSettings>(IAnsiConsole console, ErrorConsole errors, DeploymentArtifacts generator) : AsyncCommand<TSettings>
    where TSettings : ArtifactSettings
{
    protected IAnsiConsole Console => console;

    protected abstract ArtifactKind Kind { get; }

    /// <summary>Codes sans objet hors construction, remplacés par une remarque de <see cref="Configure"/>.</summary>
    protected virtual IReadOnlyCollection<string> HiddenIssueCodes => [];

    public sealed override async Task<int> ExecuteAsync(CommandContext context, TSettings settings, CancellationToken cancellationToken)
    {
        var artifacts = await generator.PrepareAsync(
            settings,
            Kind,
            settings.NoSecrets,
            (preset, notes) => Configure(settings, preset, notes),
            errors.ForPrompts(console),
            errors.Console.WriteNote,
            cancellationToken).ConfigureAwait(false);
        foreach (var note in artifacts.Notes)
        {
            console.WriteNote(note);
        }

        var issues = artifacts.Issues.Where(i => !HiddenIssueCodes.Contains(i.Code)).Distinct().ToList();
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
        var files = DeploymentArtifacts.Write(artifacts, directory, InstalledDirectory(settings, artifacts, directory));
        console.WriteMarkupLine($"[green]{files.Count} fichier(s) écrit(s) dans :[/] {directory}");
        foreach (var file in files)
        {
            console.WriteMarkupLine($"  {file.RelativePath.Replace('\\', Path.DirectorySeparatorChar)}[yellow]{(file.Sensitive ? artifacts.HasPlaceholders ? "  (secrets fictifs)" : "  (peut contenir des secrets)" : string.Empty)}[/]");
        }

        if (artifacts.HasPlaceholders)
        {
            console.WriteWarning("les secrets sont remplacés par des valeurs fictives : ces fichiers ne sont pas utilisables tels quels.");
        }
        else if (files.Any(f => f.Sensitive))
        {
            console.WriteWarning("les fichiers signalés contiennent des mots de passe, au mieux encodés mais jamais chiffrés : protégez ce dossier et supprimez-le après usage.");
        }

        console.WriteRawLine();
        console.WriteMarkupLine($"Étapes suivantes :");
        foreach (var step in NextSteps(settings, artifacts, files))
        {
            console.WriteRawLine("  - " + step);
        }

        return ExitCodes.Success;
    }

    /// <summary>Adapte le preset en mémoire à la génération demandée (le fichier n'est jamais modifié).</summary>
    protected abstract void Configure(TSettings settings, Preset preset, ICollection<string> notes);

    /// <summary>Dossier Windows inscrit dans les scripts ; par défaut celui de l'espace de travail.</summary>
    protected virtual string InstalledDirectory(TSettings settings, ArtifactSet artifacts, string directory) => artifacts.Root;

    protected abstract IEnumerable<string> NextSteps(TSettings settings, ArtifactSet artifacts, IReadOnlyList<ArtifactFile> files);
}
