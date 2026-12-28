using System.ComponentModel;
using System.Globalization;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Dism;
using Ntlike.Core.Dism.Parsing;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Image;

/// <summary>Monte une image d'un fichier WIM.</summary>
internal sealed class ImageMountCommand(IAnsiConsole console, ErrorConsole errors, IHostEnvironment host, IDismService dism, IFileSystem files) : AsyncCommand<ImageMountCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<image>")]
        [Description("Fichier image (.wim, .vhd, .vhdx).")]
        public string ImageFile { get; set; } = string.Empty;

        [CommandOption("-i|--index <INDEX>")]
        [Description("Index à monter. Facultatif si le fichier ne contient qu'une image.")]
        public int? Index { get; set; }

        [CommandOption("-d|--dir <DOSSIER>")]
        [Description("Dossier de montage, vide (créé au besoin). Obligatoire.")]
        public string? Directory { get; set; }

        [CommandOption("-r|--read-only")]
        [Description("Lecture seule.")]
        public bool ReadOnly { get; set; }

        public override ValidationResult Validate()
        {
            if (string.IsNullOrWhiteSpace(Directory))
            {
                return ValidationResult.Error("L'option --dir est obligatoire (dossier de montage).");
            }

            return Index is < 1 ? ValidationResult.Error("Les index commencent à 1.") : ValidationResult.Success();
        }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var file = HostPaths.ToAbsolute(settings.ImageFile);
        LinuxImages.Refuse(host, file, "Une image Linux se lit sans montage : ntlike image inventory.", cancellationToken);
        host.RequireElevatedWindows("Le montage d'une image", ImageArguments.OtherSystemAdvice);
        var directory = HostPaths.ToAbsolute(settings.Directory!);
        EnsureCanBeMounted(file, settings.Index ?? 1);

        if (files.DirectoryExists(directory) && files.EnumerateFiles(directory, "*", recurse: true).Any())
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Le dossier de montage n'est pas vide : {directory}", "Indiquez un dossier vide, ou démontez l'image qui s'y trouve (« ntlike image mounted »).");
        }

        var index = settings.Index ?? await SingleIndexAsync(file, cancellationToken).ConfigureAwait(false);
        files.CreateDirectory(directory);
        try
        {
            await DismProgress.RunAsync(
                console,
                $"Montage de {WinPath.GetFileName(file)}, index {index}",
                progress => dism.MountAsync(file, index, directory, settings.ReadOnly, progress, cancellationToken)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            errors.Console.WriteWarning($"montage interrompu : ntlike image unmount --dir {CommandLine.Quote(directory)} --discard, puis ntlike image cleanup.");
            throw;
        }

        console.WriteMarkupLine($"[green]Image montée[/]{(settings.ReadOnly ? " en lecture seule" : string.Empty)} : {directory}");
        return ExitCodes.Success;
    }

    /// <summary>DISM ne monte ni les fichiers compressés en LZMS (.esd), ni les images découpées (.swm) : il faut d'abord les exporter.</summary>
    private static void EnsureCanBeMounted(string file, int index)
    {
        const string destination = "install.wim";
        (string Reason, string Export)? refusal = WinPath.GetExtension(file).ToLowerInvariant() switch
        {
            ".esd" => ("Un fichier .esd (compression LZMS) ne peut pas être monté.", DismArgs.ExportImage(file, index, destination)),
            ".swm" => ("Une image découpée (.swm) ne peut pas être montée.", DismArgs.ExportImageFromSwm(file, SwmPattern(file), index, destination)),
            _ => null,
        };
        if (refusal is { } found)
        {
            throw new CliException(ExitCodes.InvalidArguments, found.Reason, $"Exportez d'abord l'index voulu dans un fichier .wim : dism {found.Export}");
        }

        static string SwmPattern(string firstPart) =>
            WinPath.Combine(WinPath.GetDirectoryName(firstPart) ?? string.Empty, WinPath.GetFileNameWithoutExtension(firstPart) + "*.swm");
    }

    private async Task<int> SingleIndexAsync(string file, CancellationToken cancellationToken)
    {
        var images = await dism.GetImageInfoAsync(file, cancellationToken).ConfigureAwait(false);
        return images.Count == 1
            ? images[0].Index
            : throw new CliException(
                ExitCodes.InvalidArguments,
                $"{file} contient {images.Count} images : indiquez l'index à monter avec --index.",
                $"Index disponibles : {string.Join(", ", images.Select(i => i.DisplayName))}.");
    }
}

/// <summary>Démonte une image, en enregistrant ou en abandonnant les modifications.</summary>
internal sealed class ImageUnmountCommand(IAnsiConsole console, ErrorConsole errors, IHostEnvironment host, IDismService dism) : AsyncCommand<ImageUnmountCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandOption("-d|--dir <DOSSIER>")]
        [Description("Dossier de montage. Obligatoire.")]
        public string? Directory { get; set; }

        [CommandOption("--commit")]
        [Description("Enregistre les modifications dans le fichier image.")]
        public bool Commit { get; set; }

        [CommandOption("--discard")]
        [Description("Abandonne les modifications.")]
        public bool Discard { get; set; }

        public override ValidationResult Validate()
        {
            if (string.IsNullOrWhiteSpace(Directory))
            {
                return ValidationResult.Error("L'option --dir est obligatoire (dossier de montage).");
            }

            return Commit == Discard
                ? ValidationResult.Error("Indiquez --commit (enregistrer) ou --discard (abandonner), et une seule des deux options.")
                : ValidationResult.Success();
        }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        host.RequireElevatedWindows("Le démontage d'une image", ImageArguments.OtherSystemAdvice);
        var directory = HostPaths.ToAbsolute(settings.Directory!);
        try
        {
            await DismProgress.RunAsync(
                console,
                settings.Commit ? "Enregistrement et démontage" : "Démontage sans enregistrer",
                progress => dism.UnmountAsync(directory, settings.Commit, progress, cancellationToken)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            errors.Console.WriteWarning($"démontage interrompu : {directory}.");
            throw;
        }

        console.WriteMarkupLine($"[green]Image démontée[/] ({(settings.Commit ? "modifications enregistrées" : "modifications abandonnées")}) : {directory}");
        return ExitCodes.Success;
    }
}

/// <summary>Image montée en JSON.</summary>
internal sealed record MountedImageJson(string Directory, string ImageFile, int Index, bool ReadWrite, MountStatus Status, string? Advice);

/// <summary>Affiche les images montées.</summary>
internal sealed class ImageMountedCommand(IAnsiConsole console, IHostEnvironment host, IDismService dism) : AsyncCommand<ImageMountedCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandOption("--json")]
        [Description("Sortie JSON (liste des images montées ; liste vide si aucune).")]
        public bool Json { get; set; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        host.RequireElevatedWindows("La liste des images montées", ImageArguments.OtherSystemAdvice);
        var mounted = await dism.GetMountedImagesAsync(cancellationToken).ConfigureAwait(false);
        if (settings.Json)
        {
            console.WriteJson(mounted.Select(m => new MountedImageJson(m.MountDir, m.ImageFile, m.Index, m.ReadWrite, m.GetStatus(), m.GetRecoveryAdvice())).ToList());
            return ExitCodes.Success;
        }

        if (mounted.Count == 0)
        {
            console.WriteRawLine("Aucune image montée.");
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("Dossier", "Fichier image", "Index", "Accès", "État");
        foreach (var image in mounted)
        {
            table.AddTextRow(image.MountDir, image.ImageFile, image.Index.ToString(CultureInfo.InvariantCulture), image.ReadWrite ? "lecture et écriture" : "lecture seule", StatusLabel(image));
        }

        console.WriteFull(table);
        foreach (var advice in mounted.Select(m => m.GetRecoveryAdvice()).OfType<string>())
        {
            console.WriteWarning(advice);
        }

        return ExitCodes.Success;
    }

    private static string StatusLabel(MountedImageInfo image) => image.GetStatus() switch
    {
        MountStatus.Ok => "sain",
        MountStatus.NeedsRemount => "à remonter",
        MountStatus.Invalid => "invalide",
        _ => image.Status.Length == 0 ? "inconnu" : image.Status,
    };
}

/// <summary>Remonte une image après un redémarrage de l'ordinateur.</summary>
internal sealed class ImageRemountCommand(IAnsiConsole console, IHostEnvironment host, IDismService dism) : AsyncCommand<ImageRemountCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandOption("-d|--dir <DOSSIER>")]
        [Description("Dossier de montage. Obligatoire.")]
        public string? Directory { get; set; }

        public override ValidationResult Validate() => string.IsNullOrWhiteSpace(Directory)
            ? ValidationResult.Error("L'option --dir est obligatoire (dossier de montage).")
            : ValidationResult.Success();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        host.RequireElevatedWindows("Le remontage d'une image", ImageArguments.OtherSystemAdvice);
        var directory = HostPaths.ToAbsolute(settings.Directory!);
        await dism.RemountAsync(directory, cancellationToken).ConfigureAwait(false);
        console.WriteMarkupLine($"[green]Image remontée :[/] {directory}");
        return ExitCodes.Success;
    }
}

/// <summary>Supprime les points de montage orphelins ou endommagés.</summary>
internal sealed class ImageCleanupCommand(IAnsiConsole console, IHostEnvironment host, IDismService dism, PlanRunner runner) : AsyncCommand<ImageCleanupCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandOption("-w|--workspace <DOSSIER>")]
        [Description("Espace de travail dont la construction interrompue est abandonnée. Par défaut : C:\\NTLike, ou ~/NTLike sous Linux.")]
        public string? Workspace { get; set; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var workspace = HostPaths.Workspace(settings.Workspace, host.IsWindows ? null : new Preset { System = PresetSystem.Linux }, host.IsWindows);
        var interrupted = runner.Journals.Interrupted(workspace);
        if (interrupted?.System != PresetSystem.Linux)
        {
            host.RequireElevatedWindows("Le nettoyage des points de montage", ImageArguments.OtherSystemAdvice);
        }

        if (interrupted is not null)
        {
            console.WriteRawLine(interrupted.StopText);
            var result = await runner.AbandonAsync(interrupted, new ConsoleExecutionObserver(console), cancellationToken).ConfigureAwait(false);
            if (!result.Success)
            {
                throw new CliException(ExecutionReport.ExitCode(result), result.Error ?? "La construction interrompue n'a pas pu être abandonnée.");
            }

            console.WriteMarkupLine($"[green]Construction abandonnée[/] : {interrupted.Preset}");
        }

        if (host.IsWindows)
        {
            await dism.CleanupMountpointsAsync(cancellationToken).ConfigureAwait(false);
            console.WriteMarkupLine($"[green]Points de montage orphelins nettoyés.[/]");
        }

        return ExitCodes.Success;
    }
}
