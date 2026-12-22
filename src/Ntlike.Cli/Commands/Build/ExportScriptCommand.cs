using System.ComponentModel;
using System.Globalization;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Build;

/// <summary>Exporte le plan d'un preset en script Windows PowerShell 5.1 autonome.</summary>
internal sealed class ExportScriptCommand(IAnsiConsole console, ErrorConsole errors, IHostEnvironment host, PlanPreparer preparer, IToolLocator tools) : AsyncCommand<ExportScriptCommand.Settings>
{
    internal sealed class Settings : PlanPreparationSettings
    {
        [CommandOption("-o|--output <FICHIER>")]
        [Description("Script à créer (.ps1, UTF-8 avec BOM) ; un fichier existant est remplacé. Obligatoire.")]
        public string? Output { get; set; }

        [CommandOption("--portable")]
        [Description("Utilise les outils du PATH (dism.exe, reg.exe, powershell.exe) au lieu des chemins de cet ordinateur : script à exécuter sur un autre ordinateur. Toujours le cas hors Windows.")]
        public bool Portable { get; set; }

        [CommandOption("--sensitive-dir <DOSSIER>")]
        [Description("Écrit aussi les fichiers sensibles (mots de passe en clair) dans ce dossier, à fournir au script avec -SensitiveContentDirectory. Dossier à protéger, puis à supprimer.")]
        public string? SensitiveDirectory { get; set; }

        [CommandOption("--include-secrets")]
        [Description("Inclut les contenus sensibles dans le script, en Base64 (ce n'est pas un chiffrement). À éviter : le script doit alors être protégé comme un mot de passe.")]
        public bool IncludeSecrets { get; set; }

        [CommandOption("--no-comments")]
        [Description("N'écrit pas les commentaires (titres des étapes et des actions, problèmes de planification).")]
        public bool NoComments { get; set; }

        [CommandOption("--no-admin-check")]
        [Description("N'ajoute pas « #Requires -RunAsAdministrator » (lecture ou analyse du script sans élévation).")]
        public bool NoAdminCheck { get; set; }

        [CommandOption("--allow-errors")]
        [Description("Exporte malgré les erreurs de planification ; le script refusera de s'exécuter sans son paramètre -AllowPlanErrors.")]
        public bool AllowErrors { get; set; }

        [CommandOption("--strict")]
        [Description("Les avertissements de planification donnent aussi le code de sortie 3 (le script n'est pas écrit).")]
        public bool Strict { get; set; }

        public override ValidationResult Validate()
        {
            if (string.IsNullOrWhiteSpace(Output))
            {
                return ValidationResult.Error("L'option --output est obligatoire (ex. -o construction.ps1).");
            }

            if (!Output.Trim().EndsWith(PowerShellScriptExporter.FileExtension, StringComparison.OrdinalIgnoreCase))
            {
                return ValidationResult.Error("Le script doit avoir l'extension .ps1.");
            }

            return IncludeSecrets && SensitiveDirectory is not null
                ? ValidationResult.Error("--include-secrets et --sensitive-dir s'excluent : les contenus sensibles sont soit dans le script, soit dans un dossier.")
                : base.Validate();
        }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        // Sans contenu sensible à écrire, aucun secret n'est lu : le script les demandera à son lancement.
        var needsSecrets = settings.IncludeSecrets || settings.SensitiveDirectory is not null;
        var scriptTools = settings.Portable ? DefaultToolLocator.Instance : tools;
        var options = new PlanPreparationOptions(needsSecrets ? SecretMode.Resolve : SecretMode.Placeholder, !settings.NoSourceInfo, RequireInspection: false)
        {
            Tools = scriptTools,
            OnlineUpdates = settings.OnlineUpdates(host.IsWindows ? OnlineUpdateMode.Download : OnlineUpdateMode.Search),
        };
        var prepared = await preparer.PrepareAsync(settings, options, errors.ForPrompts(console), errors.Console.WriteNote, cancellationToken).ConfigureAwait(false);
        foreach (var note in prepared.Notes)
        {
            console.WriteNote(note);
        }

        var masker = prepared.Masker;
        IssueReport.Write(console, prepared.Issues, masker);
        var exitCode = IssueReport.ExitCode(prepared.Issues, settings.Strict);
        if (exitCode != ExitCodes.Success && !settings.AllowErrors)
        {
            errors.Console.WriteError($"script non exporté : {IssueCounts.Of(prepared.Issues).Describe()}.");
            return exitCode;
        }

        if (prepared.Secrets.Mode == SecretMode.Placeholder && PlanSecretUsage.FindOutsideSensitiveFiles(prepared.Plan, PlaceholderSecretResolver.Placeholder) is { Count: > 0 } uses)
        {
            throw new CliException(
                ExitCodes.Error,
                $"Ce plan utilise un secret en dehors des fichiers sensibles (étapes : {string.Join(", ", uses)}) : le script exporté serait incomplet.",
                "Relancez avec --include-secrets, puis protégez le script.");
        }

        var script = new PowerShellScriptExporter().Export(prepared.Plan, new ScriptExportOptions
        {
            IncludeComments = !settings.NoComments,
            RequireAdministrator = !settings.NoAdminCheck,
            IncludeSensitiveContent = settings.IncludeSecrets,
            Tools = scriptTools,
            SensitiveValues = prepared.Secrets.Values,
        });
        var path = OutputFiles.WriteText(settings.Output!, script, PowerShellScriptExporter.FileEncoding, sensitive: settings.IncludeSecrets);
        WriteNextSteps(prepared.Plan, settings, path);
        if (prepared.Issues.Any(i => i.Code == UpdateIssueCodes.OnlineToDownload))
        {
            errors.Console.WriteWarning("mises à jour en ligne non téléchargées : placez-les dans l'espace de travail avant de lancer le script, avec « ntlike updates get ».");
        }

        if (!host.IsWindows && FindLocalPaths(prepared.Request, script) is { Count: > 0 } paths)
        {
            errors.Console.WriteWarning($"le script désigne des emplacements de ce système, absents de l'ordinateur de construction : {string.Join(", ", paths)}. Relancez l'export en donnant à ces options leur chemin sous Windows.");
        }

        return exitCode;
    }

    /// <summary>
    /// Emplacements inscrits dans le script qui n'existent que sur ce système (<c>/home/admin/presets</c>), avec l'option qui les
    /// remplace. Le moteur les écrit au format Windows : <c>\home\admin\presets</c>.
    /// </summary>
    internal static IReadOnlyList<string> FindLocalPaths(BuildRequest request, string script)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(script);
        (string? Path, string Option)[] locations =
        [
            (request.SourcePath, "--source"),
            (request.PresetDirectory, "--preset-dir"),
            (request.WorkspaceRoot, "--workspace"),
            (request.ExistingMountDirectory, "--mounted"),
            (request.IsoOutputPath, "--iso"),
        ];
        return locations
            .Where(l => !string.IsNullOrWhiteSpace(l.Path) && !l.Path.StartsWith('{') && !HostPaths.IsWindowsAbsolute(l.Path))
            .Where(l => script.Contains(WinPath.TrimTrailingSeparator(WinPath.Normalize(l.Path!)).Replace("'", "''", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase))
            .Select(l => $"{l.Path} ({l.Option})")
            .ToList();
    }

    private void WriteNextSteps(BuildPlan plan, Settings settings, string path)
    {
        console.WriteMarkupLine($"[green]Script exporté :[/] {path}");
        var command = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File " + CommandLine.Quote(OnBuildComputer(path));
        var toCopy = Path.GetFileName(path);
        var parameters = settings.IncludeSecrets ? [] : PowerShellScriptExporter.GetSensitiveParameters(plan);
        if (parameters.Count > 0)
        {
            console.WriteRawLine();
            console.WriteMarkupLine($"Contenus sensibles demandés par le script ({parameters.Count}) :");
            var table = ConsoleOutput.CreateTable("Paramètre", "Étape", "Fichier écrit par le script", "Nom dans -SensitiveContentDirectory");
            foreach (var parameter in parameters)
            {
                table.AddTextRow("-" + parameter.Name, parameter.StepNumber.ToString(CultureInfo.InvariantCulture), parameter.Path, parameter.FileName);
            }

            console.WriteFull(table);
            if (settings.SensitiveDirectory is not null)
            {
                var directory = HostPaths.ToAbsolute(settings.SensitiveDirectory);
                foreach (var parameter in parameters)
                {
                    // Le moteur remplace le contenu d'un fichier existant sans changer ses droits : hors Windows, seul son propriétaire peut le lire.
                    OutputFiles.WriteBytes(Path.Combine(directory, parameter.FileName), [], sensitive: true);
                }

                var files = PowerShellScriptExporter.WriteSensitiveContentFiles(plan, directory);
                console.WriteMarkupLine($"[yellow]{files.Count} fichier(s) contenant des mots de passe en clair écrit(s) dans :[/] {directory}");
                console.WriteNote("Protégez ce dossier (droits d'accès, support chiffré) et supprimez-le après la construction.");
                command += " -SensitiveContentDirectory " + CommandLine.Quote(OnBuildComputer(directory));
                toCopy += " et le dossier " + OnBuildComputer(directory);
            }
            else
            {
                console.WriteNote("Un contenu de plusieurs lignes (fichier de réponses) ne peut pas être saisi au clavier : relancez l'export avec --sensitive-dir <DOSSIER> pour obtenir ces fichiers.");
            }
        }
        else if (settings.IncludeSecrets)
        {
            console.WriteWarning("le script contient des mots de passe (Base64, sans chiffrement) : protégez-le et supprimez-le après usage.");
        }

        console.WriteRawLine();
        console.WriteMarkupLine($"Étapes suivantes, sur l'ordinateur de construction (Windows, console administrateur) :");
        List<string> steps =
        [
            "Vérifier le script et les chemins (source, espace de travail, fichiers du preset).",
            command,
            "Après un échec : relancer avec -StartAtStep <identifiant> (affiché par le script).",
        ];
        if (!host.IsWindows)
        {
            steps.Insert(0, $"Copier {toCopy} dans un dossier, puis ouvrir la console dans ce dossier.");
        }

        for (var i = 0; i < steps.Count; i++)
        {
            console.WriteRawLine($"  {i + 1}. {steps[i]}");
        }

        console.WriteRawLine("Codes de sortie du script : 0 = succès ; 1 = arrêt ou annulation ; 2 = terminé avec des étapes en échec ; 3 = exécution refusée.");
    }

    /// <summary>
    /// Chemin à écrire dans la commande à lancer : hors Windows, le fichier devra d'abord être copié sur l'ordinateur de
    /// construction, où le chemin de ce système n'existe pas ; seul son nom est utile.
    /// </summary>
    private string OnBuildComputer(string path) => host.IsWindows ? path : Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
}
