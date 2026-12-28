using System.IO.Compression;
using System.Text;
using Ntlike.Core.Deployment.Reports;

namespace Ntlike.Tests.Shared;

/// <summary>Rapports d'ordinateurs d'essai.</summary>
internal static class ComputerReportSamples
{
    public static ComputerReport Report(string name = "PC-01", ComputerVerdict verdict = ComputerVerdict.Right, string preset = "Postes") => new()
    {
        Format = 1,
        Kind = "ntlike-computer",
        Written = new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.Zero),
        Trigger = "PostSetup",
        Key = "uuid-" + name,
        Verdict = verdict,
        Image = new() { Id = "20261228-090000-AB12CD", Preset = preset, Date = "2026-12-28T09:00:00Z", Edition = "Professional", Release = "25H2", Version = "10.0.26200.6584" },
        Computer = new() { Manufacturer = "LENOVO", Model = "21CBCTO1WW", Serial = "PF" + name, Addresses = ["02155D000021"], Networks = ["192.0.2.21"] },
        Name = new() { Current = name },
        Domain = new() { Name = "WORKGROUP" },
    };

    /// <summary>Sortie d'un snapin, telle que FOG la garde.</summary>
    public static string Output(ComputerReport report)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(report.ToJson()));
        }

        return $"{report.Name.Current} - conforme\nNTLIKE-RAPPORT:1:{Convert.ToBase64String(buffer.ToArray())}:FIN\n";
    }
}
