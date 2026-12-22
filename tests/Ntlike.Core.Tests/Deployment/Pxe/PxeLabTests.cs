using System.Diagnostics;
using Ntlike.Core.Deployment.Pxe;
using Xunit.Abstractions;

namespace Ntlike.Core.Tests.Deployment.Pxe;

/// <summary>
/// Configurations générées servies par de vrais serveurs, et interrogées par le diagnostic, dans des espaces de noms réseau
/// isolés (Linux, root). <c>NTLIKE_PXE_LAB</c> donne les processus qui tiennent les espaces des deux serveurs (10.99.0.1 et
/// 10.99.0.3 sur l'interface <c>srv0</c>) ; sans elle, les tests ne font rien.
/// </summary>
public sealed class PxeLabTests(ITestOutputHelper output)
{
    private static readonly PxeProbeClient[] Clients =
    [
        PxeProbeClient.Bios, PxeProbeClient.UefiX64, PxeProbeClient.UefiX86, PxeProbeClient.UefiArm64, PxeProbeClient.Ipxe,
        new PxeProbeClient("iPXE BIOS", 0, IsIpxe: true), PxeProbeClient.HttpX64,
    ];

    private static readonly string[] Expected =
    [
        "undionly.kkpxe", "secureboot/snponly-shimx64.efi", "i386-efi/snponly.efi", "secureboot/arm64-efi/snponly-shimaa64.efi", "default.ipxe", "undionly.kkpxe",
    ];

    [Theory]
    [InlineData("isc")]
    [InlineData("kea")]
    [InlineData("dnsmasq")]
    public async Task Every_client_gets_its_file(string kind)
    {
        if (Environment.GetEnvironmentVariable("NTLIKE_PXE_LAB") is not { Length: > 0 } lab)
        {
            return;
        }

        var directory = Directory.CreateTempSubdirectory("ntlike-lab-");
        var servers = new List<Process>();
        try
        {
            string Save(string name, string content)
            {
                var path = Path.Combine(directory.FullName, name);
                File.WriteAllText(path, content);
                return path;
            }

            void Launch(int index, string tool, params string[] arguments)
            {
                var start = PxeTests.Start("nsenter", ["-t", lab.Split(',')[index], "-n", PxeTests.Tool(tool)!, .. arguments]);
                var process = new Process { StartInfo = start };
                process.OutputDataReceived += (_, e) => Trace(tool, e.Data);
                process.ErrorDataReceived += (_, e) => Trace(tool, e.Data);
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                servers.Add(process);
            }

            var tftp = Directory.CreateDirectory(Path.Combine(directory.FullName, "tftp")).FullName;
            foreach (var (file, content) in new[]
            {
                ("undionly.kkpxe", new byte[70_000]),
                ("secureboot/snponly-shimx64.efi", PxeTests.Executable(0x8664)),
                ("i386-efi/snponly.efi", PxeTests.Executable(0x14C)),
                ("secureboot/arm64-efi/snponly-shimaa64.efi", PxeTests.Executable(0xAA64)),
                ("default.ipxe", "#!ipxe\n"u8.ToArray()),
            })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(tftp, file))!);
                File.WriteAllBytes(Path.Combine(tftp, file), content);
            }

            var settings = PxeTests.Complete;
            switch (kind)
            {
                case "isc":
                    var leases = Save("dhcpd.leases", string.Empty);
                    Launch(0, "dhcpd", "-4", "-f", "-d", "-cf", Save("dhcpd.conf", PxeConfigurations.IscConfiguration(settings)!), "-lf", leases, "-pf", Path.Combine(directory.FullName, "dhcpd.pid"), "srv0");
                    break;
                case "kea":
                    Launch(0, "kea-dhcp4", "-c", Save("kea.conf", PxeConfigurations.KeaConfiguration(settings, "srv0")!.Replace("\"type\": \"memfile\"", "\"type\": \"memfile\", \"persist\": false", StringComparison.Ordinal)));
                    break;
                default:
                    Launch(0, "dnsmasq", "--keep-in-foreground", "--user=root", "--pid-file=", "--interface=srv0", "--log-facility=-", "--conf-file=" + Save("proxy.conf", PxeConfigurations.DnsmasqProxy(settings)));
                    Launch(1, "dnsmasq", "--keep-in-foreground", "--user=root", "--pid-file=", "--interface=srv0", "--log-facility=-", "--conf-file=" + Save("dhcp.conf", "port=0\ndhcp-range=10.99.0.100,10.99.0.200\n"),
                        "--dhcp-leasefile=" + Path.Combine(directory.FullName, "leases"));
                    break;
            }

            Launch(0, "dnsmasq", "--port=0", "--keep-in-foreground", "--user=root", "--pid-file=", "--enable-tftp", "--tftp-root=" + tftp, "--conf-file=/dev/null", "--log-facility=-");
            await Task.Delay(TimeSpan.FromSeconds(3));

            var report = await new PxeProbe(new PxeProbeOptions { Clients = Clients, ExpectedServer = "10.99.0.1", DhcpTimeout = TimeSpan.FromSeconds(8) }).RunAsync();

            foreach (var check in report.Checks)
            {
                output.WriteLine($"{check.Status} {check.Subject} : {check.Message} -> {check.Remedy}");
            }

            Assert.Equal(Expected, Clients.Take(Expected.Length).Select(c => PxeBootTarget.Select(c, report.Offers).File));
            Assert.Equal("http://10.99.0.1/boot/secureboot/snponly-shimx64.efi", PxeBootTarget.Select(PxeProbeClient.HttpX64, report.Offers).File);
            Assert.Equal(5, report.Checks.Count(c => c is { Subject: "TFTP", Status: PxeCheckStatus.Ok }));
        }
        finally
        {
            foreach (var server in servers)
            {
                server.Kill(entireProcessTree: true);
                await server.WaitForExitAsync();
                server.Dispose();
            }

            directory.Delete(recursive: true);
        }
    }

    private void Trace(string tool, string? line)
    {
        if (line is null)
        {
            return;
        }

        try
        {
            output.WriteLine($"[{tool}] {line}");
        }
        catch (InvalidOperationException)
        {
            // Dernières lignes d'un serveur arrêté, après la fin du test.
        }
    }
}
