using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Cli.Commands.SecureBoot;
using Ntlike.Core.Execution;
using Ntlike.Core.Media.Usb;
using Ntlike.Core.Planning;
using Ntlike.Core.Security;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Usb;

/// <summary>Crée une clé USB amorçable à partir d'un ISO ou d'un dossier de support.</summary>
internal sealed class UsbCreateCommand(
    IAnsiConsole console,
    ErrorConsole errors,
    IHostEnvironment host,
    IToolLocator tools,
    IUsbDiskReader reader,
    PlanRunner runner) : AsyncCommand<UsbCreateCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<image>")]
        [Description("Fichier ISO, ou dossier de support (contenu d'un ISO d'installation ou de WinPE).")]
        public string Image { get; set; } = string.Empty;

        [CommandOption("--disk <NUMERO>")]
        [Description("Numéro du disque à effacer, donné par « ntlike usb list ». Obligatoire.")]
        public int? Disk { get; set; }

        [CommandOption("--label <ETIQUETTE>")]
        [Description("Étiquette du volume : 11 caractères au plus.")]
        [DefaultValue(UsbVolumeLabel.Fallback)]
        public string Label { get; set; } = UsbVolumeLabel.Fallback;

        [CommandOption("--layout <PARTITIONS>")]
        [Description("mbr (FAT32, UEFI et BIOS), gpt (FAT32, UEFI), ntfs (FAT32 et NTFS, UEFI et BIOS, fichiers de plus de 4 Go) ou raw (copie de l'ISO telle quelle, pour Linux). Par défaut : raw pour une ISO Linux, sinon mbr.")]
        public string? Layout { get; set; }

        [CommandOption("--persistent")]
        [Description("La session live d'Ubuntu garde ses changements sur la clé.")]
        public bool Persistent { get; set; }

        [CommandOption("--loader <CHOIX>")]
        [Description("Chargeur UEFI, pris dans boot.wim : auto (2023 s'il y est), 2011, 2023 ou both (2023, et 2011 dans efi\\boot2011). Par défaut : celui de l'image.")]
        public string? Loader { get; set; }

        [CommandOption("-w|--workspace <DOSSIER>")]
        [Description("Espace de travail (fichiers temporaires, journaux).")]
        [DefaultValue(@"C:\NTLike")]
        public string Workspace { get; set; } = @"C:\NTLike";

        [CommandOption("-y|--yes")]
        [Description("Efface le disque sans demander de confirmation.")]
        public bool Yes { get; set; }

        [CommandOption("--what-if")]
        [Description("Simule la création : chaque action est décrite, aucune n'est exécutée.")]
        public bool WhatIf { get; set; }

        [CommandOption("--verbose")]
        [Description("Affiche les actions et la sortie des programmes.")]
        public bool Verbose { get; set; }

        [CommandOption("--log <FICHIER>")]
        [Description("Journal de l'exécution. Par défaut : Logs\\ntlike-<date>.log dans l'espace de travail ; aucun pour une simulation.")]
        public string? LogFile { get; set; }

        /// <summary>Partitions demandées ; null si l'option est absente ou inconnue.</summary>
        internal UsbKeyLayout? KeyLayout => Layout?.Trim().ToLowerInvariant() switch
        {
            "mbr" => UsbKeyLayout.MbrFat32,
            "gpt" => UsbKeyLayout.GptFat32,
            "ntfs" => UsbKeyLayout.Fat32Ntfs,
            "raw" => UsbKeyLayout.Raw,
            _ => null,
        };

        public override ValidationResult Validate()
        {
            if (string.IsNullOrWhiteSpace(Image))
            {
                return ValidationResult.Error("Indiquez l'ISO ou le dossier de support.");
            }

            if (Disk is null or < 0)
            {
                return ValidationResult.Error("L'option --disk est obligatoire : numéro donné par « ntlike usb list ».");
            }

            if (UsbVolumeLabel.Validate(Label) is { } problem)
            {
                return ValidationResult.Error(problem);
            }

            if (Layout is not null && KeyLayout is null)
            {
                return ValidationResult.Error($"Partitions inconnues : « {Layout} ». Valeurs : mbr, gpt, ntfs, raw.");
            }

            if (Loader is not null && LoaderChoice.Parse(Loader) is null)
            {
                return ValidationResult.Error(LoaderChoice.Unknown(Loader));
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
            host.RequireElevatedWindows("La création d'une clé USB");
            Confirmation.EnsurePossible(console, settings.Yes, "Ajoutez --yes pour effacer le disque sans confirmation.");
        }

        var disks = await UsbDisks.ReadAsync(host, reader, cancellationToken).ConfigureAwait(false);
        var disk = disks.FirstOrDefault(d => d.Number == settings.Disk)
            ?? throw new CliException(ExitCodes.InvalidArguments, $"Disque {settings.Disk} introuvable.", "Numéros des disques : ntlike usb list --all");

        var image = HostPaths.ToAbsolute(settings.Image);
        var linux = LinuxImages.Read(host, image, cancellationToken);
        var isIso = image.EndsWith(".iso", StringComparison.OrdinalIgnoreCase);
        var plan = UsbKeyPlanner.BuildPlan(
            new UsbKeyRequest
            {
                Source = image,
                Disk = disk,
                Label = settings.Label,
                Layout = settings.KeyLayout ?? (linux is not null && isIso ? UsbKeyLayout.Raw : UsbKeyLayout.MbrFat32),
                Linux = linux,
                Persistent = settings.Persistent,
                Loader = LoaderChoice.Parse(settings.Loader),
                WorkspaceRoot = HostPaths.ToAbsolute(settings.Workspace),
                Timestamp = host.Now,
            },
            tools,
            host.ToLocalPath(image) is null ? NoPlanInputs.Instance : new HostPlanInputs(host, mappedDirectory: null, localDirectory: null, assumedSource: null));
        IssueReport.Write(console, plan.Issues, SecretMasker.Default);
        if (plan.HasErrors)
        {
            errors.Console.WriteError($"la clé n'est pas créée : {IssueCounts.Of(plan.Issues).Describe()}.");
            return ExitCodes.ValidationFailed;
        }

        if (!settings.WhatIf && !settings.Yes && !await Confirmation.AskAsync(console, $"Effacer le {disk.Identity} ?", cancellationToken).ConfigureAwait(false))
        {
            errors.Console.WriteWarning("création abandonnée : rien n'a été effacé.");
            return ExitCodes.Cancelled;
        }

        var logFile = runner.ResolveLogFile(settings.LogFile, plan, settings.WhatIf);
        var result = await runner.RunAsync(
            plan,
            new ExecutionOptions { WhatIf = settings.WhatIf, LogFile = logFile, LockFile = runner.LockFile },
            new ConsoleExecutionObserver(console, settings.Verbose, simulation: settings.WhatIf),
            cancellationToken).ConfigureAwait(false);
        console.WriteRawLine();
        ExecutionReport.Write(console, result, SecretMasker.Default, "Création de la clé USB");
        if (logFile is not null)
        {
            console.WriteMarkupLine($"Journal : {logFile}");
        }

        return ExecutionReport.ExitCode(result);
    }
}
