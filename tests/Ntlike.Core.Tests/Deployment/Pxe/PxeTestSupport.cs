using System.Diagnostics;
using System.Net;
using System.Text;
using Ntlike.Core.Deployment.Pxe;

namespace Ntlike.Core.Tests.Deployment.Pxe;

/// <summary>Paramètres et réponses DHCP simulées communs aux tests du démarrage réseau.</summary>
internal static class PxeTests
{
    public static PxeBootFiles FogFiles { get; } = new(PxeBootFiles.FogBios, "i386-efi/snponly.efi", PxeBootFiles.FogUefiX64, PxeBootFiles.FogUefiArm64, PxeBootFiles.FogIpxe);

    public static PxeSettings Settings { get; } = new("10.99.0.1", FogFiles);

    public static PxeSettings Complete { get; } = Settings with
    {
        Network = PxeNetwork.Of("10.99.0.0", "255.255.255.0"),
        Range = new PxeRange(IPAddress.Parse("10.99.0.100"), IPAddress.Parse("10.99.0.200"), IPAddress.Parse("10.99.0.254"), [IPAddress.Parse("10.99.0.253")]),
        HttpBootUrl = "http://10.99.0.1/boot/",
    };

    public static PxeOffer Offer(PxeProbeClient client, string server, string? file, string address = "10.0.0.50", string? next = null, string? vendorClass = null)
    {
        var options = new Dictionary<byte, byte[]> { [53] = [2], [54] = IPAddress.Parse(server).GetAddressBytes() };
        if (file is not null)
        {
            options[67] = Encoding.ASCII.GetBytes(file + "\0");
        }

        if (vendorClass is not null)
        {
            options[60] = Encoding.ASCII.GetBytes(vendorClass);
        }

        return new PxeOffer(client, IPAddress.Parse(server), new DhcpPacket
        {
            IsReply = true,
            YourAddress = IPAddress.Parse(address),
            NextServer = IPAddress.Parse(next ?? "0.0.0.0"),
            Options = options,
        });
    }

    /// <summary>En-tête d'un exécutable UEFI d'une architecture.</summary>
    public static byte[] Executable(ushort machine)
    {
        var data = new byte[256];
        "MZ"u8.CopyTo(data);
        data[60] = 128;
        "PE\0\0"u8.CopyTo(data.AsSpan(128));
        data[132] = (byte)machine;
        data[133] = (byte)(machine >> 8);
        return data;
    }

    /// <summary>
    /// Serveur DHCP installé, ou trouvé sous <c>NTLIKE_PXE_TOOLS</c> (racine d'un paquet décompressé) ; null s'il est absent.
    /// </summary>
    public static string? Tool(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            return null;
        }

        var roots = new List<string> { "/" };
        if (Environment.GetEnvironmentVariable("NTLIKE_PXE_TOOLS") is { Length: > 0 } extracted)
        {
            roots.Insert(0, extracted);
        }

        return roots.Select(r => Path.Combine(r, "usr", "sbin", name)).FirstOrDefault(File.Exists);
    }

    public static ProcessStartInfo Start(string file, params string[] arguments)
    {
        var start = new ProcessStartInfo(file, arguments) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        if (Environment.GetEnvironmentVariable("NTLIKE_PXE_TOOLS") is { Length: > 0 } root)
        {
            var libraries = Path.Combine(root, "usr", "lib", "x86_64-linux-gnu");
            start.Environment["LD_LIBRARY_PATH"] = $"{libraries}:{Path.Combine(libraries, "kea")}";
            start.Environment["KEA_LOCKFILE_DIR"] = "none";
            start.Environment["KEA_PIDFILE_DIR"] = Path.GetTempPath();
        }

        return start;
    }

    public static (int Code, string Output) Run(string file, params string[] arguments)
    {
        using var process = Process.Start(Start(file, arguments))!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(60_000));
        return (process.ExitCode, output.Result + error.Result);
    }
}
