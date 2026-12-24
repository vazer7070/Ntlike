using System.ComponentModel;
using System.Globalization;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Execution;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Build;

/// <summary>Exporte le plan d'un preset en script Windows PowerShell 5.1 autonome.</summary>
internal sealed class ExportScriptCommand(IAnsiConsole console, ErrorConsole errors, IHostEnvironment host, PlanPreparer preparer, IToolLocator tools, ILinuxHost linux) : AsyncCommand<ExportScriptCommand.Settings>
{
    internal sealed class Settings : PlanPreparationSettings
    {
        [CommandOption("-o|--output <FICHIER>")]
        [Description("Script à créer. Obligatoire.")]
        public string? Output { get; set; }

        [CommandOption("--portable")]
        [Description("Utilise les outils du PATH au lieu des chemins de cet ordinateur.")]
        public bool Portable { get; set; }

        [CommandOption("--sensitive-dir <DOSSIER>")]
        [Description("Écrit les secrets, en clair, dans ce dossier (-SensitiveContentDirectory ou --secrets du script).")]
        public string? SensitiveDirectory { get; set; }

        [CommandOption("--include-secrets")]
        [Description("Inclut les secrets dans le script, en Base64 (non chiffrés).")]
        public bool IncludeSecrets { get; set; }

        [CommandOption("--no-comments")]
        [Description("Sans commentaires.")]
        public bool NoComments { get; set; }

        [CommandOption("--no-admin-check")]
        [Description("Sans « #Requires -RunAsAdministrator ».")]
        public bool NoAdminCheck { get; set; }

        [CommandOption("--allow-errors")]
        [Description("Exporte malgré les erreurs du plan.")]
        public bool AllowErrors { get; set; }

        [CommandOption("--strict")]
        [Description("Un avertissement donne aussi le code de sortie 3.")]
        public bool Strict { get; set; }

        public override ValidationResult Validate()
        {
            if (string.IsNullOrWhiteSpace(Output))
            {
                return ValidationResult.Error("L'option --output est obligatoire (ex. -o construction.ps1).");
            }

            return IncludeSecrets && SensitiveDirectory is not null
                ? ValidationResult.Error("--include-secrets et --sensitive-dir s'excluent.")
                : base.Validate();
        }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        // Sans contenu sensible à écrire, aucun secret n'est lu : le script les demandera à son lancement.
        var needsSecrets = settings.IncludeSecrets || settings.SensitiveDirectory is not null;
        var scriptTools = settings.Portable ? DefaultToolLocator.Instance : tools;
        var online = host.IsWindows ? OnlineUpdateMode.Download : OnlineUpdateMode.Search;
        var options = new PlanPreparationOptions(needsSecrets ? SecretMode.Resolve : SecretMode.Placeholder, !settings.NoSourceInfo, RequireInspection: false)
        {
            ForScript = true,
            Tools = scriptTools,
            OnlineUpdates = settings.OnlineUpdates(online),
            DriverPacks = online,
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

        if (prepared.Plan.System == PresetSystem.Linux)
        {
            WriteLinuxScript(prepared, settings);
            return exitCode;
        }

        if (prepared.Secrets.Mode == SecretMode.Placeholder && PlanSecretUsage.FindOutsideSensitiveFiles(prepared.Plan, PlaceholderSecretResolver.Placeholder) is { Count: > 0 } uses)
        {
            throw new CliException(
                ExitCodes.Error,
                $"Secret nécessaire dans le script (étapes : {string.Join(", ", uses)}).",
                "Relancez avec --include-secrets.");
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
        WriteResult(prepared.Plan, settings, path);
        if (prepared.Issues.Any(i => i.Code == UpdateIssueCodes.OnlineToDownload))
        {
            errors.Console.WriteWarning("mises à jour en ligne non téléchargées : placez-les dans l'espace de travail avant de lancer le script, avec « ntlike updates get ».");
        }

        if (!host.IsWindows && FindLocalPaths(prepared.Request, script) is { Count: > 0 } paths)
        {
            errors.Console.WriteWarning($"chemins de ce système inscrits dans le script : {string.Join(", ", paths)}.");
        }

        return exitCode;
    }

    /// <summary>Script bash : il demande ses secrets, ou les lit dans le dossier de <c>--sensitive-dir</c>.</summary>
    private void WriteLinuxScript(PreparedPlan prepared, Settings settings)
    {
        var plan = prepared.Script ?? prepared.Plan;
        if (settings.IncludeSecrets)
        {
            throw new CliException(ExitCodes.InvalidArguments, "--include-secrets : un script Linux ne contient jamais de secret.", "Utilisez --sensitive-dir <DOSSIER>.");
        }

        // .ps1 : le même script, lancé dans WSL depuis Windows.
        var isWindows = settings.Output!.Trim().EndsWith(WslScriptExporter.FileExtension, StringComparison.OrdinalIgnoreCase);
        var name = Path.GetFileName(settings.Output!.Trim());
        string script;
        try
        {
            if (prepared.Script is not null)
            {
                BashScriptExporter.Compare(prepared.Plan, prepared.Script);
            }

            script = isWindows ? WslScriptExporter.Export(plan, name, prepared.Deferred) : new BashScriptExporter().Export(plan, name, prepared.Deferred);
        }
        catch (NotSupportedException ex)
        {
            throw new CliException(ExitCodes.Error, ex.Message);
        }

        var file = OutputFiles.WriteText(settings.Output!, script, isWindows ? WslScriptExporter.FileEncoding : new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false), sensitive: false);
        console.WriteMarkupLine($"[green]Script exporté :[/] {file}");
        string? directory = null;
        if (settings.SensitiveDirectory is not null)
        {
            directory = HostPaths.ToAbsolute(settings.SensitiveDirectory);
            var count = BashScriptExporter.WriteSecrets(plan, directory).Count;
            console.WriteMarkupLine($"[yellow]Mots de passe en clair ({count} fichier(s)) :[/] {directory}");
        }

        console.WriteRawLine(isWindows ? WslScriptExporter.Command(OnBuildComputer(file), directory is null ? null : OnBuildComputer(directory)) : linux.ScriptCommand(file, directory));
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

    private void WriteResult(BuildPlan plan, Settings settings, string path)
    {
        console.WriteMarkupLine($"[green]Script exporté :[/] {path}");
        var command = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File " + CommandLine.Quote(OnBuildComputer(path));
        var parameters = settings.IncludeSecrets ? [] : PowerShellScriptExporter.GetSensitiveParameters(plan);
        if (parameters.Count > 0)
        {
            var table = ConsoleOutput.CreateTable("Contenu sensible", "Étape", "Fichier écrit par le script", "Nom dans -SensitiveContentDirectory");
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
                console.WriteMarkupLine($"[yellow]Mots de passe en clair ({files.Count} fichier(s)) :[/] {directory}");
                command += " -SensitiveContentDirectory " + CommandLine.Quote(OnBuildComputer(directory));
            }
        }

        console.WriteRawLine(command);
    }

    /// <summary>
    /// Chemin à écrire dans la commande à lancer : hors Windows, le fichier devra d'abord être copié sur l'ordinateur de
    /// construction, où le chemin de ce système n'existe pas ; seul son nom est utile.
    /// </summary>
    private string OnBuildComputer(string path) => host.IsWindows ? path : Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
}
