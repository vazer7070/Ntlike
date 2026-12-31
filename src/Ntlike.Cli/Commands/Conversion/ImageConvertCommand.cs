using System.ComponentModel;
using Ntlike.Cli.Commands.Image;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Conversion;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Planning;
using Ntlike.Core.Security;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Conversion;

/// <summary>Change le format d'une image, d'un support ou d'un disque ; capture un disque virtuel.</summary>
internal sealed class ImageConvertCommand(
    IAnsiConsole console, ErrorConsole errors, IHostEnvironment host, IToolLocator tools, ConversionRunner conversions, PlanRunner runner, LinuxHostTrust linux) : AsyncCommand<ImageConvertCommand.Settings>
{
    internal sealed class Settings : ConversionResultSettings, ILinuxHostOptions
    {
        [CommandArgument(0, "<source>")]
        [Description("ISO, dossier de support, WIM, ESD, SWM, VHD, VHDX ou image Linux.")]
        public string Source { get; set; } = string.Empty;

        [CommandOption("-i|--index <INDEX>")]
        [Description("Édition à garder, dans l'ordre du résultat ; répétable. Linux : numéro, identifiant ou nom de la variante. Par défaut : toutes.")]
        public string[] Editions { get; set; } = [];

        [CommandOption("-n|--name <NOM>")]
        [Description("Nom de l'édition, quand le résultat n'en a qu'une.")]
        public string? Name { get; set; }

        [CommandOption("--disk-size <GO>")]
        [Description("Taille d'un disque virtuel.")]
        [DefaultValue(64)]
        public int DiskSize { get; set; } = 64;

        [CommandOption("--fixed")]
        [Description("Disque virtuel de taille fixe.")]
        public bool Fixed { get; set; }

        [CommandOption("--no-recovery")]
        [Description("Disque virtuel sans partition de récupération.")]
        public bool NoRecovery { get; set; }

        [CommandOption("--linux-host <HOTE>")]
        [Description(LinuxHostTexts.Host)]
        public string? LinuxHost { get; set; }

        [CommandOption("--linux-key <FICHIER>")]
        [Description(LinuxHostTexts.Key)]
        public string? LinuxKey { get; set; }

        [CommandOption("--linux-host-key <EMPREINTE>")]
        [Description(LinuxHostTexts.HostKey)]
        public string? LinuxHostKey { get; set; }

        public override ValidationResult Validate() =>
            string.IsNullOrWhiteSpace(Source) ? ValidationResult.Error("Indiquez l'image à convertir.")
            : ImageArguments.ValidateIndexes(Editions) is { Successful: false } index ? index
            : Name is not null && Editions.Length > 1 ? ValidationResult.Error("--name demande une seule édition ; « ntlike image edit » en renomme plusieurs.")
            : base.Validate();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        if (LinuxImages.Read(host, HostPaths.ToAbsolute(settings.Source), cancellationToken) is { } image)
        {
            return await ConvertLinuxAsync(settings, image, cancellationToken).ConfigureAwait(false);
        }

        conversions.Demand(settings);
        var source = conversions.Read(settings.Source, cancellationToken);
        var editions = Choose(settings, source);
        var request = settings.ToRequest([source], conversions.Now) with
        {
            Editions = editions,
            DiskSizeGb = settings.DiskSize,
            FixedSizeDisk = settings.Fixed,
            RecoveryPartition = !settings.NoRecovery,
        };
        return await conversions.RunAsync(settings, request, question: null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Éditions demandées, dans l'ordre demandé.</summary>
    private static IReadOnlyList<ConversionEdition> Choose(Settings settings, ConversionSource source)
    {
        // L'ordre des options est celui du résultat : pas de tri.
        var indexes = settings.Editions.SelectMany(e => ImageArguments.ToIndexes([e])).ToList();
        ImageArguments.Select(source.Images.Select(i => i.AsShown()).ToList(), indexes, source.Path);
        var editions = (indexes.Count == 0 ? source.Images.Select(i => i.Info.Index) : indexes).Select(i => new ConversionEdition(0, i)).ToList();
        if (string.IsNullOrWhiteSpace(settings.Name))
        {
            return editions;
        }

        return editions is [var only]
            ? [only with { Name = settings.Name.Trim() }]
            : throw new CliException(ExitCodes.InvalidArguments, "--name demande une seule édition.", "Choisissez-la avec --index.");
    }

    /// <summary>Même travail qu'une construction dont le preset ne change rien, sur le système Linux des constructions.</summary>
    private async Task<int> ConvertLinuxAsync(Settings settings, LinuxImageInfo image, CancellationToken cancellationToken)
    {
        var source = HostPaths.ToAbsolute(settings.Source);
        var output = HostPaths.ToAbsolute(settings.Output!);
        var variants = LinuxImages.Select(image, settings.Editions, source);
        var preset = LinuxConversion.CreatePreset(image, output, settings.Editions.Length == 0 ? [] : variants.Select(v => v.Id).ToList())
            ?? throw new CliException(ExitCodes.InvalidArguments, "Ce résultat n'existe pas pour une image Linux.", $"Extensions : {string.Join(", ", LinuxConversion.Formats(image).Select(f => f.Extension))}.");
        var workspace = settings.Workspace == @"C:\NTLike" ? HostPaths.Workspace(null, preset, host.IsWindows) : HostPaths.ToAbsolute(settings.Workspace);
        var request = new BuildRequest
        {
            SourcePath = source,
            LinuxImage = image,
            WorkspaceRoot = workspace,
            Timestamp = conversions.Now,
            BuildsOnWindows = HostPaths.ReadsWindowsPaths(host.IsWindows),
        };
        var outputs = LinuxConversion.OutputsOf(preset, request).Select(o => host.IsWindows ? o : o.Replace('\\', '/')).ToList();
        if (!settings.Force && outputs.FirstOrDefault(Path.Exists) is { } existing)
        {
            throw new CliException(ExitCodes.ValidationFailed, $"Ce résultat existe déjà : {existing}", "--force le remplace.");
        }

        var plan = new PlanBuilder(tools, new HostPlanInputs(host, mappedDirectory: null, localDirectory: null, assumedSource: null)).Build(preset, request);
        var masker = SecretMasker.Default.WithLocalPaths(plan, source, output);
        IssueReport.Write(console, plan.Issues, masker);
        if (plan.HasErrors)
        {
            errors.Console.WriteError($"{IssueCounts.Of(plan.Issues).Describe()} ; rien n'a été écrit.");
            return ExitCodes.ValidationFailed;
        }

        if (!settings.WhatIf)
        {
            await linux.EnsureAsync(errors.ForPrompts(console), cancellationToken).ConfigureAwait(false);
        }

        var logFile = runner.ResolveLogFile(settings.LogFile, plan, settings.WhatIf);
        var result = await runner.RunAsync(
            plan,
            new ExecutionOptions { WhatIf = settings.WhatIf, LogFile = logFile, LockFile = runner.LockFile },
            new ConsoleExecutionObserver(console, settings.Verbose, masker, settings.WhatIf),
            cancellationToken).ConfigureAwait(false);
        if (result.ErrorCode == ExecutionErrorCodes.AlreadyRunning)
        {
            errors.Console.WriteError(result.Error!);
            return ExitCodes.Busy;
        }

        console.WriteRawLine();
        ExecutionReport.Write(console, result, masker, "Conversion");
        if (result.Success && !settings.WhatIf)
        {
            outputs.ForEach(o => console.WriteRawLine(o));
        }

        return ExecutionReport.ExitCode(result);
    }
}
