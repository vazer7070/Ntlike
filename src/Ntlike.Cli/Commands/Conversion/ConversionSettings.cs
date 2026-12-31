using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Conversion;
using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Conversion;

/// <summary>Options communes aux commandes qui écrivent une image sans preset.</summary>
internal abstract class ConversionSettings : CommandSettings
{
    [CommandOption("--compression <CHOIX>")]
    [Description("WIM et SWM : none, fast ou max. Par défaut : celle de la source pour une copie, sinon max.")]
    public string? Compression { get; set; }

    [CommandOption("--no-integrity")]
    [Description("N'écrit ni ne relit la table d'intégrité.")]
    public bool NoIntegrity { get; set; }

    [CommandOption("--force")]
    [Description("Remplace un résultat existant.")]
    public bool Force { get; set; }

    [CommandOption("-w|--workspace <DOSSIER>")]
    [Description("Espace de travail (fichiers temporaires, journaux).")]
    [DefaultValue(@"C:\NTLike")]
    public string Workspace { get; set; } = @"C:\NTLike";

    [CommandOption("-y|--yes")]
    [Description("Sans confirmation.")]
    public bool Yes { get; set; }

    [CommandOption("--what-if")]
    [Description("Affiche les actions, sans les exécuter.")]
    public bool WhatIf { get; set; }

    [CommandOption("--verbose")]
    [Description("Affiche les actions et la sortie des programmes.")]
    public bool Verbose { get; set; }

    [CommandOption("--log <FICHIER>")]
    [Description("Journal. Par défaut : Logs\\ntlike-<date>.log dans l'espace de travail.")]
    public string? LogFile { get; set; }

    internal CompressionKind? CompressionChoice => Compression?.Trim().ToLowerInvariant() switch
    {
        "none" => CompressionKind.None,
        "fast" => CompressionKind.Fast,
        "max" => CompressionKind.Maximum,
        _ => null,
    };

    public override ValidationResult Validate() =>
        Compression is not null && CompressionChoice is null ? ValidationResult.Error($"Compression inconnue : « {Compression} ». Valeurs : none, fast, max.")
        : string.IsNullOrWhiteSpace(Workspace) ? ValidationResult.Error("L'espace de travail (--workspace) ne peut pas être vide.")
        : ValidationResult.Success();
}

/// <summary>Options d'un résultat : fichier, dossier, ISO ou disque.</summary>
internal abstract class ConversionResultSettings : ConversionSettings
{
    [CommandOption("-o|--output <CHEMIN>")]
    [Description("Résultat, selon son extension : .wim, .esd, .swm, .vhdx, .iso ; sans extension : dossier d'un support. Obligatoire.")]
    public string? Output { get; set; }

    [CommandOption("--format <FORMAT>")]
    [Description("Image d'installation d'un dossier ou d'un ISO : wim, esd ou swm. Par défaut : celle de la source.")]
    public string? Format { get; set; }

    [CommandOption("--part-size <MO>")]
    [Description("Taille d'une partie .swm.")]
    [DefaultValue(ConversionRequest.DefaultPartSizeMb)]
    public int PartSize { get; set; } = ConversionRequest.DefaultPartSizeMb;

    [CommandOption("--keep-edition-files")]
    [Description("Laisse ei.cfg et PID.txt comme ils sont, même s'ils cachent des éditions.")]
    public bool KeepEditionFiles { get; set; }

    [CommandOption("--label <ETIQUETTE>")]
    [Description("Étiquette de l'ISO. Par défaut : celle de l'ISO source, sinon NTLIKE_WIN.")]
    public string? Label { get; set; }

    [CommandOption("--boot <MODE>")]
    [Description("Démarrage de l'ISO : bios-uefi (BIOS et UEFI) ou uefi (UEFI seul).")]
    [DefaultValue("bios-uefi")]
    public string Boot { get; set; } = "bios-uefi";

    [CommandOption("--certificate <CHOIX>")]
    [Description("Démarrage UEFI de l'ISO : auto (2023 si le support le permet), pca2011, uefica2023 ou both.")]
    [DefaultValue("auto")]
    public string Certificate { get; set; } = "auto";

    [CommandOption("--no-prompt")]
    [Description("L'ISO démarre sans attendre l'appui sur une touche (UEFI).")]
    public bool NoPrompt { get; set; }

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
        "both" => IsoBootCertificate.Both,
        _ => null,
    };

    internal InstallImageFormat? ImageFormat => Format?.Trim().ToLowerInvariant() switch
    {
        "wim" => InstallImageFormat.Wim,
        "esd" => InstallImageFormat.Esd,
        "swm" => InstallImageFormat.Swm,
        _ => null,
    };

    public override ValidationResult Validate()
    {
        if (base.Validate() is { Successful: false } error)
        {
            return error;
        }

        if (string.IsNullOrWhiteSpace(Output))
        {
            return ValidationResult.Error("L'option --output est obligatoire : fichier ou dossier à créer.");
        }

        if (Format is not null && ImageFormat is null)
        {
            return ValidationResult.Error($"Format inconnu : « {Format} ». Valeurs : wim, esd, swm.");
        }

        if (Label is not null && IsoVolumeLabel.Validate(Label.Trim()) is { } problem)
        {
            return ValidationResult.Error($"Étiquette « {Label} » non valide : {problem}.");
        }

        return BootMode is null ? ValidationResult.Error($"Mode de démarrage inconnu : « {Boot} ». Valeurs : bios-uefi, uefi.")
            : BootCertificate is null ? ValidationResult.Error($"Certificat inconnu : « {Certificate} ». Valeurs : auto, pca2011, uefica2023, both.")
            : ValidationResult.Success();
    }

    /// <summary>Demande sans éditions choisies : toutes.</summary>
    internal ConversionRequest ToRequest(IReadOnlyList<ConversionSource> sources, DateTimeOffset now)
    {
        var output = HostPaths.ToAbsolute(Output!);
        var known = ConversionNames.FromExtension(output);
        var result = known?.Result ?? ConversionResult.Folder;
        return new ConversionRequest
        {
            Sources = sources,
            Result = result,
            Destination = output,
            Format = result == ConversionResult.Image ? known!.Value.Format : ImageFormat,
            Compression = CompressionChoice,
            PartSizeMb = PartSize,
            CheckIntegrity = !NoIntegrity,
            Overwrite = Force,
            KeepEditionFiles = KeepEditionFiles,
            IsoLabel = Label,
            IsoBootMode = BootMode!.Value,
            IsoBootCertificate = BootCertificate!.Value,
            IsoNoPrompt = NoPrompt,
            WorkspaceRoot = HostPaths.ToAbsolute(Workspace),
            Timestamp = now,
        };
    }
}

/// <summary>Lit les sources, montre le plan d'une conversion, le confirme s'il remplace quelque chose, puis l'exécute.</summary>
internal sealed class ConversionRunner(IAnsiConsole console, ErrorConsole errors, IHostEnvironment host, IToolLocator tools, PlanRunner runner)
{
    /// <summary>Lit une source sans DISM ni droits.</summary>
    /// <exception cref="CliException">Source absente, illisible, ou image Linux.</exception>
    public ConversionSource Read(string source, CancellationToken cancellationToken)
    {
        var path = HostPaths.ToAbsolute(source);
        LinuxImages.Refuse(host, path, "Une image Linux se convertit par « ntlike image convert ».", cancellationToken);
        try
        {
            // Le plan, lui, garde le chemin donné.
            return ConversionSourceReader.Read(host.ToLocalPath(path) ?? path);
        }
        catch (ConversionSourceException ex)
        {
            throw new CliException(ExitCodes.InvalidArguments, ex.Message, inner: ex);
        }
    }

    /// <summary>Refuse avant toute lecture ce qui demande Windows et ses droits.</summary>
    public void Demand(ConversionSettings settings)
    {
        if (!settings.WhatIf)
        {
            host.RequireElevatedWindows("L'écriture d'une image Windows", "Ailleurs, ajoutez --what-if pour simuler.");
        }
    }

    public DateTimeOffset Now => host.Now;

    /// <summary>Fichiers d'une autre image que le résultat peut remplacer.</summary>
    public IReadOnlyList<string> FindForeignParts(ConversionRequest request) => ConversionPlanner.FindForeignParts(request, InputsFor(request));

    private IPlanInputs InputsFor(ConversionRequest request) =>
        host.ToLocalPath(request.Destination) is null ? NoPlanInputs.Instance : new HostPlanInputs(host, mappedDirectory: null, localDirectory: null, assumedSource: null);

    /// <param name="settings">Options.</param>
    /// <param name="request">Demande.</param>
    /// <param name="question">Question posée avant d'écrire ; null = aucune.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public async Task<int> RunAsync(ConversionSettings settings, ConversionRequest request, string? question, CancellationToken cancellationToken)
    {
        var plan = ConversionPlanner.BuildPlan(request, tools, InputsFor(request));
        IssueReport.Write(console, plan.Issues, SecretMasker.Default);
        if (plan.HasErrors)
        {
            errors.Console.WriteError($"{IssueCounts.Of(plan.Issues).Describe()} ; rien n'a été écrit.");
            return ExitCodes.ValidationFailed;
        }

        var table = ConsoleOutput.CreatePropertyTable();
        table.AddTextRow("Résultat", request.Destination);
        table.AddTextRow("Éditions", string.Join(", ", ConversionNames.Resolve(request).Select(e => $"{e.Index} — {e.ShownName}")));
        console.WriteFull(table);
        if (!settings.WhatIf && !settings.Yes && question is not null)
        {
            Confirmation.EnsurePossible(console, yes: false, "Ajoutez --yes pour écrire sans confirmation.");
            if (!await Confirmation.AskAsync(console, question, cancellationToken).ConfigureAwait(false))
            {
                errors.Console.WriteWarning("conversion abandonnée : rien n'a été écrit.");
                return ExitCodes.Cancelled;
            }
        }

        var logFile = runner.ResolveLogFile(settings.LogFile, plan, settings.WhatIf);
        var result = await runner.RunAsync(
            plan,
            new ExecutionOptions { WhatIf = settings.WhatIf, LogFile = logFile, LockFile = runner.LockFile },
            new ConsoleExecutionObserver(console, settings.Verbose, simulation: settings.WhatIf),
            cancellationToken).ConfigureAwait(false);
        if (result.ErrorCode == ExecutionErrorCodes.AlreadyRunning)
        {
            errors.Console.WriteError(result.Error!);
            return ExitCodes.Busy;
        }

        console.WriteRawLine();
        ExecutionReport.Write(console, result, SecretMasker.Default, "Conversion");
        if (logFile is not null)
        {
            console.WriteMarkupLine($"Journal : {logFile}");
        }

        return ExecutionReport.ExitCode(result);
    }
}
