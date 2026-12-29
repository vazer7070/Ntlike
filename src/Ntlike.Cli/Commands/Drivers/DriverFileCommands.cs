using System.ComponentModel;
using Ntlike.Cli.Planning;
using Ntlike.Core.Dism;
using Ntlike.Core.Drivers;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Drivers.Signing;
using Ntlike.Core.Imaging;
using Ntlike.Core.Utilities;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Drivers;

/// <summary>Résultat d'un export en JSON.</summary>
internal sealed record DriverExportJson(string Folder, IReadOnlyList<DriverExportItemJson> Drivers, int LeftOut);

/// <summary>Pilote exporté en JSON.</summary>
internal sealed record DriverExportItemJson(string InfName, string? Class, string? Provider, string? Version, string Path);

/// <summary>Exporte les pilotes tiers de cet ordinateur ou d'une image.</summary>
internal sealed class DriverExportCommand(IAnsiConsole console, ErrorConsole errors, IHostEnvironment host, IDismService dism, IHardwareCollector collector) : AsyncCommand<DriverExportCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[image]")]
        [Description("Image montée, .wim, .vhd ou .vhdx. Par défaut : cet ordinateur.")]
        public string? Image { get; set; }

        [CommandOption("-o|--output <DOSSIER>")]
        [Description("Dossier des pilotes, rangés par classe. Obligatoire.")]
        public string? Output { get; set; }

        [CommandOption("-i|--index <INDEX>")]
        [Description("Index de l'image d'un fichier. Par défaut : 1.")]
        public int? Index { get; set; }

        [CommandOption("--used")]
        [Description("Seulement les pilotes que le matériel emploie : celui de cet ordinateur, ou de --hardware.")]
        public bool Used { get; set; }

        [CommandOption("--hardware <FICHIER>")]
        [Description("Liste de matériel de --used.")]
        public string? Hardware { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON (dossier, pilotes).")]
        public bool Json { get; set; }

        public override ValidationResult Validate() =>
            string.IsNullOrWhiteSpace(Output) ? ValidationResult.Error("Indiquez le dossier de destination avec --output.")
            : Index is < 1 ? ValidationResult.Error("Les index commencent à 1.")
            : Index is not null && Image is null ? ValidationResult.Error("--index accompagne un fichier image.")
            : Hardware is not null && !Used ? ValidationResult.Error("--hardware accompagne --used.")
            : Used && Image is not null && Hardware is null ? ValidationResult.Error("Pour une image, --used demande --hardware.")
            : ValidationResult.Success();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        host.RequireElevatedWindows("L'export des pilotes");
        var folder = HostPaths.ToAbsolute(settings.Output!);
        var computer = await ComputerAsync(settings, cancellationToken).ConfigureAwait(false);
        DriverExportResult? result = null;
        async Task ExportAsync(DismImageRef image) => await DismProgress.RunAsync(
            errors.Console, "Export des pilotes", async progress => result = await DriverExport.RunAsync(dism, image, folder, computer, progress, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);

        if (settings.Image is null)
        {
            await ExportAsync(DismImageRef.Online).ConfigureAwait(false);
        }
        else if (HostPaths.ToAbsolute(settings.Image) is var image && Directory.Exists(image))
        {
            await ExportAsync(DismImageRef.Offline(image)).ConfigureAwait(false);
        }
        else
        {
            var mount = Directory.CreateTempSubdirectory("ntlike-pilotes-").FullName;
            var mounted = false;
            try
            {
                await DismProgress.RunAsync(errors.Console, $"Montage de {WinPath.GetFileName(image)}", progress => dism.MountAsync(image, settings.Index ?? 1, mount, readOnly: true, progress, cancellationToken)).ConfigureAwait(false);
                mounted = true;
                await ExportAsync(DismImageRef.Offline(mount)).ConfigureAwait(false);
            }
            finally
            {
                // Un montage interrompu est démonté aussi : DISM le garderait jusqu'au prochain nettoyage.
                await ReleaseAsync(mount, mounted).ConfigureAwait(false);
            }
        }

        if (settings.Json)
        {
            console.WriteJson(new DriverExportJson(result!.Folder, [.. result.Drivers.Select(d => new DriverExportItemJson(d.FileName, d.Class, d.Provider, d.DriverVersion, d.Path))], result.LeftOut.Count));
        }
        else
        {
            console.WriteRawLine(result!.Folder);
            errors.Console.WriteNote($"{result.Drivers.Count} pilote{(result.Drivers.Count > 1 ? "s" : string.Empty)}" + (result.LeftOut.Count > 0 ? $", {result.LeftOut.Count} sans usage laissé{(result.LeftOut.Count > 1 ? "s" : string.Empty)} de côté." : "."));
        }

        return ExitCodes.Success;
    }

    private async Task ReleaseAsync(string mount, bool mounted)
    {
        try
        {
            await dism.UnmountAsync(mount, commit: false).ConfigureAwait(false);
        }
        catch (DismException ex)
        {
            if (mounted)
            {
                errors.Console.WriteWarning($"démontage impossible : {ex.Message} Puis : ntlike image unmount --dir {CommandLine.Quote(mount)} --discard");
                return;
            }
        }

        try
        {
            Directory.Delete(mount);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Dossier temporaire encore pris.
        }
    }

    private async Task<HardwareComputer?> ComputerAsync(Settings settings, CancellationToken cancellationToken)
    {
        if (!settings.Used)
        {
            return null;
        }

        if (settings.Hardware is null)
        {
            try
            {
                return await collector.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException ex)
            {
                throw new CliException(ExitCodes.ExecutionFailed, ex.Message, inner: ex);
            }
        }

        var library = HardwareLibrary.Read(new HostPlanInputs(host, null, null, null), [HostPaths.ToAbsolute(settings.Hardware)], cancellationToken);
        return library.List.Computers.Count switch
        {
            0 => throw new CliException(ExitCodes.InvalidArguments, library.Problems is [var problem, ..] ? $"{problem.Path} : {problem.Text}" : "Aucun ordinateur dans cette liste."),
            1 => library.List.Computers[0],

            // Plusieurs ordinateurs : tout ce que l'un d'eux emploie est gardé.
            _ => library.List.Computers[0] with { Devices = [.. library.List.Computers.SelectMany(c => c.Devices)] },
        };
    }
}

/// <summary>Signature d'un pilote en JSON.</summary>
internal sealed record DriverSignatureJson(string Path, string? Class, string? Provider, string? Version, DriverSignatureKind Signature, string? Signer, string? Reason, bool? IsTrusted);

/// <summary>Contrôle la signature des pilotes d'un dossier.</summary>
internal sealed class DriverSignatureCommand(IAnsiConsole console, IHostEnvironment host) : Command<DriverSignatureCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<dossier>")]
        [Description("Dossier de pilotes, sous-dossiers compris, ou fichier .inf.")]
        public string Path { get; set; } = string.Empty;

        [CommandOption("--json")]
        [Description("Sortie JSON.")]
        public bool Json { get; set; }
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var inputs = new HostPlanInputs(host, null, null, null);
        var scan = DriverScanner.Scan(inputs, HostPaths.ToAbsolute(settings.Path), recurse: true);
        if (!scan.Exists || scan.Drivers.Count == 0)
        {
            throw new CliException(ExitCodes.InvalidArguments, scan.Exists ? "Aucun pilote dans ce dossier." : $"Introuvable : {settings.Path}");
        }

        var reader = new DriverSignatureReader(inputs);
        var drivers = scan.Drivers.Select(d => (Driver: d, Signature: reader.Read(d))).ToList();
        if (settings.Json)
        {
            console.WriteJson(drivers.Select(d => new DriverSignatureJson(d.Driver.Path, d.Driver.Class, d.Driver.Provider, d.Driver.DriverVersion, d.Signature.Kind, d.Signature.Signer, d.Signature.Reason, d.Signature.IsTrusted)));
        }
        else
        {
            var table = ConsoleOutput.CreateTable("Pilote", "Classe", "Version", "Signature", "Signataire", "Détail");
            foreach (var (driver, signature) in drivers)
            {
                table.AddTextRow(driver.FileName, driver.Class, driver.DriverVersion, signature.Text, signature.Signer, signature.Reason);
            }

            console.WriteFull(table);
        }

        return drivers.All(d => d.Signature.IsValid) ? ExitCodes.Success : ExitCodes.ChecksFailed;
    }
}
