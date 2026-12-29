using System.ComponentModel;
using System.Text;
using Ntlike.Cli.Planning;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Utilities;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Drivers;

/// <summary>Écrit le script PowerShell qui relève le matériel d'un autre ordinateur.</summary>
internal sealed class HardwareScriptCommand(IAnsiConsole console) : Command<HardwareScriptCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandOption("-o|--output <FICHIER>")]
        [Description("Script à écrire. Par défaut : Export-NtlikeHardware.ps1.")]
        public string Output { get; set; } = HardwareScripts.ExportFileName;

        [CommandOption("--force")]
        [Description("Remplace un fichier existant.")]
        public bool Force { get; set; }
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        OutputFiles.EnsureCanWrite(settings.Output, settings.Force);
        console.WriteRawLine(OutputFiles.WriteText(settings.Output, HardwareScripts.Export(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)));
        return ExitCodes.Success;
    }
}

/// <summary>Relève le matériel de cet ordinateur.</summary>
internal sealed class HardwareExportCommand(IAnsiConsole console, IHostEnvironment host, IHardwareCollector collector) : AsyncCommand<HardwareExportCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandOption("-o|--output <FICHIER>")]
        [Description("Liste à écrire. Par défaut : modèle et nom de l'ordinateur, dans le dossier courant.")]
        public string? Output { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON (liste NTLike), sans fichier.")]
        public bool Json { get; set; }

        public override ValidationResult Validate() => Json && Output is not null ? ValidationResult.Error("--json et --output s'excluent.") : ValidationResult.Success();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        host.RequireWindows("Le relevé du matériel", "« ntlike drivers hardware script » écrit le script à lancer sur l'autre ordinateur.");
        HardwareComputer computer;
        try
        {
            computer = await collector.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex)
        {
            throw new CliException(ExitCodes.ExecutionFailed, ex.Message, inner: ex);
        }

        var list = new HardwareList { Computers = [computer] };
        if (settings.Json)
        {
            console.WriteRawLine(list.ToJson());
            return ExitCodes.Success;
        }

        var name = string.Join('_', new[] { computer.ModelName, computer.Name }.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct());
        console.WriteRawLine(OutputFiles.WriteText(settings.Output ?? string.Concat(name.Split(Path.GetInvalidFileNameChars().Union("<>:\"/\\|?*").ToArray())) + HardwareList.Extension, list.ToJson()));
        return ExitCodes.Success;
    }
}

/// <summary>Fichiers de matériel à lire.</summary>
internal abstract class HardwareFilesSettings : CommandSettings
{
    [CommandArgument(0, "<fichiers>")]
    [Description("Listes NTLike, exports pnputil (texte, XML, CSV), Get-PnpDevice (CSV), msinfo32 (.nfo), liste XML de NTLite, ou dossiers.")]
    public string[] Files { get; set; } = [];

    /// <summary>Lit les fichiers et dit ceux qui n'ont pas pu l'être.</summary>
    internal HardwareLibrary Read(IHostEnvironment host, IAnsiConsole errors, CancellationToken cancellationToken)
    {
        var library = HardwareLibrary.Read(new HostPlanInputs(host, null, null, null), Files.Select(HostPaths.ToAbsolute), cancellationToken);
        foreach (var note in library.Problems.Concat(library.Notes))
        {
            errors.WriteWarning($"{note.Path} : {note.Text}");
        }

        return !library.IsEmpty ? library : throw new CliException(ExitCodes.InvalidArguments, "Aucun ordinateur dans ces fichiers.");
    }
}

/// <summary>Convertit des relevés de tout format en une liste NTLike.</summary>
internal sealed class HardwareImportCommand(IAnsiConsole console, ErrorConsole errors, IHostEnvironment host) : Command<HardwareImportCommand.Settings>
{
    internal sealed class Settings : HardwareFilesSettings
    {
        [CommandOption("-o|--output <FICHIER>")]
        [Description("Liste à écrire. Obligatoire.")]
        public string? Output { get; set; }

        [CommandOption("--force")]
        [Description("Remplace un fichier existant.")]
        public bool Force { get; set; }

        public override ValidationResult Validate() => string.IsNullOrWhiteSpace(Output) ? ValidationResult.Error("Indiquez le fichier à écrire avec --output.") : base.Validate();
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        OutputFiles.EnsureCanWrite(settings.Output!, settings.Force);
        var library = settings.Read(host, errors.Console, cancellationToken);
        var path = OutputFiles.WriteText(settings.Output!, library.List.ToJson());
        console.WriteRawLine(path);
        errors.Console.WriteNote(library.List.Computers.Count == 1 ? "1 ordinateur." : $"{library.List.Computers.Count} ordinateurs, {library.List.Models().Count} modèles.");
        return ExitCodes.Success;
    }
}

/// <summary>Montre les ordinateurs, leurs disques et leurs périphériques.</summary>
internal sealed class HardwareShowCommand(IAnsiConsole console, ErrorConsole errors, IHostEnvironment host) : Command<HardwareShowCommand.Settings>
{
    internal sealed class Settings : HardwareFilesSettings
    {
        [CommandOption("--missing")]
        [Description("Seulement les périphériques que Windows signale sans pilote ou en erreur.")]
        public bool Missing { get; set; }

        [CommandOption("-p|--preset <FICHIER>")]
        [Description("Preset dont la règle désigne le disque à effacer.")]
        public string? PresetPath { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON (liste NTLike).")]
        public bool Json { get; set; }
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var preset = settings.PresetPath is null ? null : PresetFiles.Load(settings.PresetPath).Preset;
        var list = settings.Read(host, errors.Console, cancellationToken).List;
        IReadOnlyList<HardwareDevice> Shown(HardwareComputer c) => settings.Missing ? [.. c.Devices.Where(d => d is { IsPresent: true, Problem: > 0, NeedsDriver: true })] : c.Devices;
        if (settings.Json)
        {
            console.WriteRawLine((list with { Computers = [.. list.Computers.Select(c => c with { Devices = Shown(c) })] }).ToJson());
            return ExitCodes.Success;
        }

        foreach (var computer in list.Computers)
        {
            var properties = ConsoleOutput.CreatePropertyTable();
            properties.AddTextRow("Modèle", computer.ModelName);
            Add("Référence", computer.Sku);
            Add("Ordinateur", computer.Name);
            Add("Numéro de série", computer.SerialNumber);
            foreach (var disk in computer.Disks)
            {
                properties.AddTextRow($"Disque {disk.Number}", string.Join(", ", new[] { disk.Model, disk.SizeBytes is { } size ? FrenchFormat.Size(size) : null, disk.Bus }.Where(t => !string.IsNullOrWhiteSpace(t))));
            }

            foreach (var target in preset is null ? [] : HardwareDiskTarget.Of(preset, computer))
            {
                properties.AddTextRow("Disque cible", target.Describe(computer));
            }

            console.WriteFull(properties);
            var devices = Shown(computer);
            if (devices.Count > 0)
            {
                var table = ConsoleOutput.CreateTable("Périphérique", "Classe", "Identifiant", "Pilote", "Version");
                foreach (var device in devices.OrderBy(d => d.Class, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.DisplayName, StringComparer.CurrentCultureIgnoreCase))
                {
                    table.AddTextRow(device.DisplayName, device.Class, device.MainId, device.DriverInf ?? (device.Problem is > 0 and { } code ? $"code {code}" : null), device.DriverVersion);
                }

                console.WriteFull(table);
            }
            else if (settings.Missing)
            {
                console.WriteMarkupLine($"[green]Tous les périphériques ont un pilote.[/]");
            }

            void Add(string name, string? value)
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    properties.AddTextRow(name, value);
                }
            }
        }

        return ExitCodes.Success;
    }
}
