using System.ComponentModel;
using Ntlike.Core.Media.Usb;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Usb;

/// <summary>Disques sur lesquels une clé peut être créée.</summary>
internal sealed class UsbListCommand(IAnsiConsole console, IHostEnvironment host, IUsbDiskReader reader) : AsyncCommand<UsbListCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandOption("-a|--all")]
        [Description("Tous les disques, pas seulement les clés USB et les cartes SD.")]
        public bool All { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON.")]
        public bool Json { get; set; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var disks = (await UsbDisks.ReadAsync(host, reader, cancellationToken).ConfigureAwait(false)).Where(d => settings.All || d.IsRemovable).ToList();
        if (settings.Json)
        {
            console.WriteJson(new UsbListReport(disks.Select(d => new UsbDiskReport(
                d.Number, d.Name, d.SerialNumber, d.BusName, d.SizeBytes, d.IsRemovable, d.FindBlocker(null, null) is null, d.IsOffline, d.IsReadOnly,
                d.Partitions.Select(p => new UsbPartitionReport(p.Letter?.ToString(), p.Label, p.FileSystem, p.SizeBytes, p.FreeBytes)).ToList())).ToList()));
            return ExitCodes.Success;
        }

        if (disks.Count == 0)
        {
            console.WriteNote(settings.All ? "Aucun disque." : "Aucune clé USB.");
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreateTable("N°", "Modèle", "Taille", "Type", "N° de série", "Contenu");
        foreach (var disk in disks)
        {
            table.AddTextRow(
                disk.Number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                disk.Name,
                disk.SizeText,
                disk.BusName,
                disk.SerialNumber,
                disk.FindBlocker(null, null) is { } blocker ? $"{disk.Contents} — {blocker}" : disk.Contents);
        }

        console.WriteFull(table);
        return ExitCodes.Success;
    }
}

/// <summary>Sortie de <c>ntlike usb list --json</c>.</summary>
internal sealed record UsbListReport(IReadOnlyList<UsbDiskReport> Disks);

internal sealed record UsbDiskReport(
    int Number, string Model, string? SerialNumber, string Bus, long SizeBytes, bool Removable, bool Usable, bool Offline, bool ReadOnly, IReadOnlyList<UsbPartitionReport> Partitions);

internal sealed record UsbPartitionReport(string? Letter, string? Label, string? FileSystem, long SizeBytes, long? FreeBytes);

/// <summary>Lecture des disques, commune aux commandes <c>usb</c>.</summary>
internal static class UsbDisks
{
    public static async Task<IReadOnlyList<UsbDisk>> ReadAsync(IHostEnvironment host, IUsbDiskReader reader, CancellationToken cancellationToken)
    {
        host.RequireWindows("La lecture des disques");
        try
        {
            return await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (UsbDiskException ex)
        {
            throw new CliException(ExitCodes.ExecutionFailed, ex.Message);
        }
    }
}
