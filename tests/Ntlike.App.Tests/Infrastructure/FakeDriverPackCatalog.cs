using System.IO.Compression;
using Ntlike.Core.Downloads.Drivers;

namespace Ntlike.App.Tests.Infrastructure;

/// <summary>Catalogues des constructeurs simulés, et identité de l'ordinateur : aucun accès au réseau ni au firmware.</summary>
public sealed class FakeDriverPackCatalog : IDriverPackCatalog, IComputerIdentityReader
{
    /// <summary>Pack réellement servi par <see cref="FakeUpdateCatalog"/>.</summary>
    public const string Archive = "latitude-5450-win11-a05.zip";

    private static readonly DateTimeOffset ReadAt = new(2026, 12, 22, 8, 0, 0, TimeSpan.Zero);

    public List<DriverPack> Packs { get; } =
    [
        Pack("Dell", "Latitude 5450", "11", "A05", "2026-09-15", 2_912_000_000, Archive, "0CB1", "0CB2"),
        Pack("Dell", "OptiPlex 7020", "11", "A03", "2026-04-02", 1_830_000_000, "optiplex-7020-win11-a03.zip", "0C96"),
        Pack("Dell", "", "PE 11", "A03", "2026-02-01", 48_000_000, "WinPE11.0-Drivers-A03.zip"),
        Pack("HP", "HP EliteBook 840 14 inch G11 Notebook PC", "11 24H2", "1.00 A 1", "2026-06-11", 1_650_000_000, "sp150123.zip", "8c26", "8c27"),
        Pack("HP", "HP EliteBook 840 14 inch G11 Notebook PC", "11 23H2", "2.00", "2025-03-02", 1_540_000_000, "sp140123.zip", "8c26", "8c27"),
        Pack("Lenovo", "ThinkPad T14 Gen 5 Type 21ML 21MM", "11 23H2", null, "2024-06-01", null, "tp_t14_w11_23h2_202406.zip", "21ML", "21MM"),
        Pack("Lenovo", "ThinkPad T14 Gen 5 Type 21ML 21MM", "10 22H2", null, "2024-01-01", null, "tp_t14_w10_22h2_202401.zip", "21ML", "21MM"),
    ];

    /// <summary>Lectures demandées, dans l'ordre.</summary>
    public List<DriverPackRead> Reads { get; } = [];

    /// <summary>Raison pour laquelle le catalogue de HP n'est pas lu, ou null.</summary>
    public string? Failure { get; set; }

    public ComputerIdentity? Computer { get; set; } = new("LENOVO", "21ML0010FR", ["21ML0010FR"], "ThinkPad T14 Gen 5");

    /// <summary>Archive .zip qui contient un pilote.</summary>
    public static byte[] Zip()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry("network/e1d.inf").Open());
            writer.Write("[Version]\r\n");
        }

        return stream.ToArray();
    }

    public static DriverPack Pack(string manufacturer, string model, string os, string? version, string date, long? size, string file, params string[] identifiers) => new()
    {
        Manufacturer = manufacturer, Model = model, Identifiers = identifiers, Os = DriverPackOs.Parse(os), Version = version, Size = size,
        Date = DateOnly.ParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), Address = "https://pilotes.test/" + file,
    };

    public Task<DriverPackCatalog> LoadAsync(DriverPackRead read = DriverPackRead.Normal, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Reads.Add(read);
        return Task.FromResult(new DriverPackCatalog(
            Failure is null ? [.. Packs] : Packs.Where(p => p.Manufacturer != "HP").ToList(),
            [new("Dell", ReadAt, null), new("HP", Failure is null ? ReadAt : null, Failure), new("Lenovo", ReadAt, null)]));
    }

    public ComputerIdentity? Read() => Computer;
}
