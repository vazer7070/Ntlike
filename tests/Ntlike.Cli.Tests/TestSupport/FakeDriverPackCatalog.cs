using System.IO.Compression;
using Ntlike.Core.Downloads.Drivers;

namespace Ntlike.Cli.Tests.TestSupport;

/// <summary>Catalogues des constructeurs simulés, et identité de l'ordinateur : aucune connexion.</summary>
internal sealed class FakeDriverPackCatalog : IDriverPackCatalog, IComputerIdentityReader
{
    private static readonly DateTimeOffset ReadAt = new(2026, 12, 22, 8, 0, 0, TimeSpan.Zero);

    public List<DriverPack> Packs { get; } =
    [
        Pack("Dell", "Latitude 5450", "11", "latitude-5450.zip", "0CB1"),
        Pack("Dell", "Latitude 5550", "11", "latitude-5550.zip", "0CB3"),
        Pack("Dell", "", "PE 11", "winpe11.zip"),
        Pack("HP", "HP EliteBook 840 14 inch G11 Notebook PC", "11 24H2", "sp150123.exe", "8c26") with { Sha256 = new string('b', 64) },
        Pack("Lenovo", "ThinkPad T14 Gen 5 Type 21ML 21MM", "11 23H2", "t14-w11.zip", "21ML", "21MM"),
    ];

    public List<DriverPackRead> Reads { get; } = [];

    /// <summary>Raison pour laquelle aucun catalogue n'est lu, ou null.</summary>
    public string? Failure { get; set; }

    public ComputerIdentity? Computer { get; set; }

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

    public Task<DriverPackCatalog> LoadAsync(DriverPackRead read = DriverPackRead.Normal, CancellationToken cancellationToken = default)
    {
        Reads.Add(read);
        return Task.FromResult(new DriverPackCatalog(Failure is null ? [.. Packs] : [], [new("Dell", Failure is null ? ReadAt : null, Failure), new("HP", null, "hpia.hpcloud.hp.com ne répond pas.")]));
    }

    public ComputerIdentity? Read() => Computer;

    private static DriverPack Pack(string manufacturer, string model, string os, string file, params string[] identifiers) => new()
    {
        Manufacturer = manufacturer, Model = model, Identifiers = identifiers, Os = DriverPackOs.Parse(os), Version = "A05", Size = 2_912_000_000,
        Date = new DateOnly(2026, 9, 15), Address = "https://pilotes.test/" + file,
    };
}
