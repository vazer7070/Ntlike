using System.Text;
using System.Text.Json;
using Ntlike.Core.Catalog;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Media.Usb;

/// <summary>Les disques n'ont pas pu être lus (message en français).</summary>
public sealed class UsbDiskException : Exception
{
    public UsbDiskException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>Lecture des disques de l'ordinateur (remplaçable dans les tests).</summary>
public interface IUsbDiskReader
{
    /// <summary>Tous les disques, clés USB et cartes SD d'abord.</summary>
    /// <exception cref="UsbDiskException">Windows n'a pas donné la liste.</exception>
    Task<IReadOnlyList<UsbDisk>> ReadAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Lecture par Windows PowerShell 5.1 (<c>Get-Disk</c>, <c>Get-Partition</c>, <c>Get-Volume</c>). Le résultat tient sur une
/// ligne ASCII, indépendante de la langue de Windows et de la page de codes.
/// </summary>
public sealed class UsbDiskReader(IProcessRunner runner, IToolLocator tools) : IUsbDiskReader
{
    /// <summary>Début de la ligne de résultat.</summary>
    public const string ResultPrefix = "NTLIKE-DISKS:";

    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Script de lecture : aucune écriture.</summary>
    public static string Script => EmbeddedTemplates.ReadText("Media/Usb/ListDisks.ps1");

    public async Task<IReadOnlyList<UsbDisk>> ReadAsync(CancellationToken cancellationToken = default)
    {
        var request = new ProcessRequest(tools.PowerShellPath, "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -OutputFormat Text -Command " + CommandLine.Quote(Script))
        {
            Timeout = Timeout,
        };
        ProcessResult result;
        try
        {
            result = await runner.RunAsync(request, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            throw new UsbDiskException("Windows PowerShell n'a pas pu être lancé : " + ex.Message, ex);
        }

        if (result.TimedOut)
        {
            throw new UsbDiskException("Lecture des disques trop longue : un disque ne répond pas.");
        }

        return Parse(result.StandardOutput) ?? throw new UsbDiskException("Disques illisibles : " + Reason(result));
    }

    /// <summary>Disques décrits par la sortie du script ; null si la ligne de résultat est absente ou abîmée.</summary>
    public static IReadOnlyList<UsbDisk>? Parse(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var line = output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(ResultPrefix, StringComparison.Ordinal));
        if (line is null)
        {
            return null;
        }

        try
        {
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(line[ResultPrefix.Length..]));
            var disks = JsonSerializer.Deserialize<Result>(text, Json)?.Disks ?? [];
            return disks.Select(ToDisk).OrderBy(d => d.Bus).ThenBy(d => d.Number).ToList();
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }

    private static UsbDisk ToDisk(DiskData data)
    {
        // Nom, ou numéro quand la couche de présentation de PowerShell n'est pas chargée (MSFT_Disk.BusType).
        var bus = Clean(data.Bus) switch
        {
            "7" => "USB",
            "12" => "SD",
            "13" => "MMC",
            var name => name ?? string.Empty,
        };
        return new UsbDisk
        {
            Number = data.Number,
            Model = Clean(data.Model) ?? string.Empty,
            SerialNumber = Clean(data.Serial),
            SizeBytes = data.Size,
            BusName = bus,
            Bus = bus.ToUpperInvariant() switch
            {
                "USB" => UsbDiskBus.Usb,
                "SD" or "MMC" => UsbDiskBus.Sd,
                _ => UsbDiskBus.Other,
            },
            DevicePath = Clean(data.Path),
            DiskId = Clean(data.Id),
            IsSystem = data.System,
            IsDynamic = data.Dynamic,
            IsOffline = data.Offline,
            IsReadOnly = data.ReadOnly,
            Partitions = (data.Partitions ?? []).OrderBy(p => p.Number).Select(p => new UsbPartition
            {
                Number = p.Number,
                Letter = Clean(p.Letter) is { Length: 1 } letter ? char.ToUpperInvariant(letter[0]) : null,
                Label = Clean(p.Label),
                FileSystem = Clean(p.FileSystem),
                SizeBytes = p.Size,
                FreeBytes = p.Free,
                Content = p.Content switch
                {
                    "windows" => UsbVolumeContent.Windows,
                    "setup" => UsbVolumeContent.Setup,
                    _ => UsbVolumeContent.Files,
                },
                AccessPaths = p.Paths ?? [],
            }).ToList(),
        };
    }

    /// <summary>Les pilotes de clés USB complètent parfois modèle et numéro de série par des espaces ou des caractères de contrôle.</summary>
    private static string? Clean(string? value)
    {
        var text = value is null ? string.Empty : new string(value.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return text.Length == 0 ? null : text;
    }

    private static string Reason(ProcessResult result)
    {
        var line = (result.StandardError + "\n" + result.StandardOutput).Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        return line ?? $"code {result.ExitCode}.";
    }

    private sealed record Result(List<DiskData>? Disks);

    private sealed record DiskData(
        int Number, string? Model, string? Serial, long Size, string? Bus, string? Path, string? Id, bool System, bool Dynamic, bool Offline, bool ReadOnly, List<PartitionData>? Partitions);

    private sealed record PartitionData(int Number, string? Letter, long Size, List<string>? Paths, string? Label, string? FileSystem, long? Free, string? Content);
}
