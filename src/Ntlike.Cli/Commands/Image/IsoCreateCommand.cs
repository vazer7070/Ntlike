using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Image;

/// <summary>Crée un ISO amorçable à partir d'un dossier de support Windows, avec oscdimg (ADK) ou IMAPI2.</summary>
internal sealed class IsoCreateCommand(
    IAnsiConsole console,
    ErrorConsole errors,
    IHostEnvironment host,
    IToolLocator tools,
    PlanPreparer preparer,
    SourceInspector inspector,
    PlanRunner runner) : AsyncCommand<IsoCreateCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<dossier>")]
        [Description("Dossier de support Windows : contenu d'un ISO d'installation (boot, efi, sources…).")]
        public string Folder { get; set; } = string.Empty;

        [CommandOption("-o|--output <FICHIER>")]
        [Description("ISO à créer (remplacé s'il existe). Obligatoire.")]
        public string? Output { get; set; }

        [CommandOption("--label <ETIQUETTE>")]
        [Description("Étiquette du volume : 32 caractères au plus, lettres sans accent, chiffres, « _ » et « - » (15 caractères sans l'ADK).")]
        [DefaultValue("NTLIKE_WIN")]
        public string Label { get; set; } = "NTLIKE_WIN";

        [CommandOption("--boot <MODE>")]
        [Description("Démarrage : bios-uefi (BIOS et UEFI) ou uefi (UEFI seul).")]
        [DefaultValue("bios-uefi")]
        public string Boot { get; set; } = "bios-uefi";

        [CommandOption("--certificate <CHOIX>")]
        [Description("Fichiers de démarrage UEFI : auto (certificat 2023 si boot.wim les fournit), pca2011 (fichiers d'origine) ou uefica2023 (imposé). Sauf avec pca2011, les fichiers 2023 sont copiés dans le dossier de support.")]
        [DefaultValue("auto")]
        public string Certificate { get; set; } = "auto";

        [CommandOption("--no-prompt")]
        [Description("Démarre en UEFI sans attendre l'appui sur une touche (« Press any key to boot from CD or DVD »).")]
        public bool NoPrompt { get; set; }

        [CommandOption("-w|--workspace <DOSSIER>")]
        [Description("Espace de travail (montage de boot.wim, journaux).")]
        [DefaultValue(@"C:\NTLike")]
        public string Workspace { get; set; } = @"C:\NTLike";

        [CommandOption("--what-if")]
        [Description("Simule la création : chaque action est décrite, aucune n'est exécutée. Possible sur tout système.")]
        public bool WhatIf { get; set; }

        [CommandOption("--verbose")]
        [Description("Affiche les actions et la sortie des programmes.")]
        public bool Verbose { get; set; }

        [CommandOption("--log <FICHIER>")]
        [Description("Journal de l'exécution. Par défaut : Logs\\ntlike-<date>.log dans l'espace de travail ; aucun pour une simulation.")]
        public string? LogFile { get; set; }

        internal IsoBootMode? BootMode => Boot?.Trim().ToLowerInvariant() switch
        {
            "bios-uefi" => IsoBootMode.BiosAndUefi,
            "uefi" => IsoBootMode.UefiOnly,
            _ => null,
        };

        internal IsoBootCertificate? BootCertificate => Certificate?.Trim().ToLowerInvariant() switch
        {
            "auto" => IsoBootCertificate.Auto,
            "pca2011" => IsoBootCertificate.Pca2011,
            "uefica2023" => IsoBootCertificate.UefiCa2023,
            _ => null,
        };

        public override ValidationResult Validate()
        {
            if (string.IsNullOrWhiteSpace(Folder))
            {
                return ValidationResult.Error("Indiquez le dossier de support Windows.");
            }

            if (string.IsNullOrWhiteSpace(Output) || !Output.Trim().EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
            {
                return ValidationResult.Error("L'option --output est obligatoire : fichier .iso à créer.");
            }

            if (IsoVolumeLabel.Validate(Label?.Trim()) is { } problem)
            {
                return ValidationResult.Error($"Étiquette « {Label} » non valide : {problem}.");
            }

            if (BootMode is null)
            {
                return ValidationResult.Error($"Mode de démarrage inconnu : « {Boot} ». Valeurs : bios-uefi, uefi.");
            }

            if (BootCertificate is null)
            {
                return ValidationResult.Error($"Certificat inconnu : « {Certificate} ». Valeurs : auto, pca2011, uefica2023.");
            }

            return string.IsNullOrWhiteSpace(Workspace)
                ? ValidationResult.Error("L'espace de travail (--workspace) ne peut pas être vide.")
                : ValidationResult.Success();
        }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        if (!settings.WhatIf)
        {
            const string operation = "La création d'un ISO";
            const string advice = "Sur un autre système, ajoutez --what-if pour simuler.";
            if (settings.BootCertificate == IsoBootCertificate.Pca2011)
            {
                host.RequireWindows(operation, advice);
            }
            else
            {
                // Les fichiers de démarrage 2023 sont lus dans boot.wim, que DISM ne monte qu'avec les droits d'administrateur.
                host.RequireElevatedWindows(operation + " avec les fichiers de démarrage 2023 (--certificate auto ou uefica2023)", advice);
            }
        }

        var folder = HostPaths.ToAbsolute(settings.Folder);
        var output = HostPaths.ToAbsolute(settings.Output!);
        var plan = await BuildPlanAsync(settings, folder, output, cancellationToken).ConfigureAwait(false);
        IssueReport.Write(console, plan.Issues, SecretMasker.Default);
        if (plan.HasErrors)
        {
            errors.Console.WriteError($"l'ISO n'est pas créé : {IssueCounts.Of(plan.Issues).Describe()}.");
            return ExitCodes.ValidationFailed;
        }

        var logFile = runner.ResolveLogFile(settings.LogFile, plan, settings.WhatIf);
        var result = await runner.RunAsync(
            plan,
            new ExecutionOptions { WhatIf = settings.WhatIf, LogFile = logFile },
            new ConsoleExecutionObserver(console, settings.Verbose, simulation: settings.WhatIf),
            cancellationToken).ConfigureAwait(false);
        console.WriteRawLine();
        ExecutionReport.Write(console, result, SecretMasker.Default, "Création de l'ISO");
        if (logFile is not null)
        {
            console.WriteMarkupLine($"Journal : {logFile}");
        }

        if (result.Success && !settings.WhatIf)
        {
            console.WriteMarkupLine($"[green]ISO créé :[/] {output}");
        }

        return ExecutionReport.ExitCode(result);
    }

    private async Task<BuildPlan> BuildPlanAsync(Settings settings, string folder, string output, CancellationToken cancellationToken)
    {
        var preset = new Preset
        {
            Name = Path.GetFileNameWithoutExtension(settings.Output!.Trim().Replace('\\', '/')),
            Output =
            {
                CreateIso = true,
                IsoLabel = settings.Label.Trim(),
                IsoBootMode = settings.BootMode!.Value,
                IsoBootCertificate = settings.BootCertificate!.Value,
                IsoNoPrompt = settings.NoPrompt,
            },
        };
        var images = await ReadArchitectureAsync(folder, cancellationToken).ConfigureAwait(false);
        var workspace = HostPaths.ToAbsolute(settings.Workspace);
        var directory = Directory.GetCurrentDirectory();
        var inputs = preparer.CreateInputs(new BuildRequest { SourcePath = folder, PresetDirectory = directory }, directory);
        var plan = MediaPlanner.BuildIsoPlan(preset, folder, output, workspace, tools, inputs, images);
        if (inputs is HostPlanInputs { UnverifiablePaths.Count: > 0 })
        {
            console.WriteNote($"Dossier de support inaccessible depuis ce système, non vérifié : {folder}.");
            plan = MediaPlanner.BuildIsoPlan(preset, folder, output, workspace, tools, NoPlanInputs.Instance, images);
        }

        // Codes inscrits par le plan complet : remarque sur le dossier modifié sur place sans objet quand rien n'y est écrit.
        if (settings.BootCertificate == IsoBootCertificate.Pca2011)
        {
            plan.Issues.RemoveAll(i => i.Code == MediaIssues.MediaFolderInPlace && i.Severity == IssueSeverity.Info);
        }

        return plan;
    }

    /// <summary>Architecture du support (un support ARM64 ne démarre qu'en UEFI) ; vide si elle ne peut pas être lue ici.</summary>
    private async Task<IReadOnlyList<WimImageInfo>> ReadArchitectureAsync(string folder, CancellationToken cancellationToken)
    {
        if (!host.IsWindows || !host.Elevation.IsElevated)
        {
            return [];
        }

        try
        {
            return (await inspector.InspectAsync(folder, [1], progress: null, cancellationToken).ConfigureAwait(false)).Images;
        }
        catch (Exception ex) when (ex is CliException or DismException)
        {
            console.WriteNote($"Architecture du support non lue : {ex.Message}");
            return [];
        }
    }
}
