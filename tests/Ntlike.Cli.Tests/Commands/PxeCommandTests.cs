using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Presets;

namespace Ntlike.Cli.Tests.Commands;

/// <summary>Configuration DHCP et diagnostic du démarrage réseau.</summary>
public sealed class PxeCommandTests : IDisposable
{
    private readonly CliTestHost _host = new() { Width = 250 };
    private readonly TemporaryDirectory _directory = new();
    private readonly FakeNetwork _network = new();

    public PxeCommandTests() => _host.Services.AddSingleton<IPxeProbeNetwork>(_network);

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void Config_WritesTheFilesOfTheChosenServers()
    {
        var output = _directory.File("pxe");
        var result = _host.Run("pxe", "config", Preset(), "-o", output, "--dhcp", "windows", "--dhcp", "kea", "--dhcp", "dnsmasq", "--tftp", "192.168.1.10");

        Assert.True(result.ExitCode == ExitCodes.Success, result.All);
        var files = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, files.Length);
        Assert.All(files, f => Assert.True(File.Exists(f), f));
        var script = files.Single(f => f.EndsWith(".ps1", StringComparison.Ordinal));
        Assert.Equal([0xEF, 0xBB, 0xBF], File.ReadAllBytes(script)[..3]);
        Assert.Contains("192.168.1.10", File.ReadAllText(files.Single(f => f.EndsWith(".conf", StringComparison.Ordinal))));
    }

    [Fact]
    public void Config_ResolvesTheNameOfTheServer()
    {
        var output = _directory.File("pxe");
        var unknown = _host.Run("pxe", "config", Preset(), "-o", output, "--dhcp", "dnsmasq");
        _network.Names["fog.exemple.local"] = IPAddress.Parse("10.0.0.5");
        var known = _host.Run("pxe", "config", Preset(), "-o", output, "--dhcp", "dnsmasq");

        Assert.Equal(ExitCodes.RemoteServiceFailed, unknown.ExitCode);
        Assert.Contains("--tftp", unknown.Errors);
        Assert.Equal(ExitCodes.Success, known.ExitCode);
        var text = File.ReadAllText(Assert.Single(Directory.GetFiles(output)));
        Assert.Contains("10.0.0.5", text);
        Assert.Contains("10.0.0.0", text);
        Assert.DoesNotContain("_PXE", text);
    }

    [Fact]
    public void Config_WithoutServer()
    {
        var preset = _directory.Save(new Preset(), "vide");
        Assert.Contains("--tftp", _host.Run("pxe", "config", preset, "-o", _directory.File("pxe")).Errors);
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("pxe", "config", preset, "-o", _directory.File("pxe"), "--dhcp", "autre", "--tftp", "10.0.0.1").ExitCode);
    }

    [Fact]
    public void Test_NobodyAnswers()
    {
        var result = _host.Run("pxe", "test");
        Assert.Equal(ExitCodes.Error, result.ExitCode);
        Assert.Contains("Aucune réponse", result.Output);
        Assert.Equal(TimeSpan.FromSeconds(6), _network.Timeout);
    }

    [Fact]
    public void Test_ReportsWhatEachClientReceives()
    {
        var options = new Dictionary<byte, byte[]> { [53] = [2], [54] = [10, 0, 0, 1], [67] = Encoding.ASCII.GetBytes("undionly.kkpxe\0") };
        var packet = new DhcpPacket { IsReply = true, YourAddress = IPAddress.Parse("10.0.0.50"), NextServer = IPAddress.Parse("10.0.0.5"), Options = options };
        _network.Offers.Add(new PxeOffer(PxeProbeClient.Bios, IPAddress.Parse("10.0.0.1"), packet));
        _network.Files["undionly.kkpxe"] = new byte[1024];

        var text = _host.Run("pxe", "test", "--tftp", "10.0.0.5", "--client", "bios", "--dhcp-timeout", "2");
        var json = _host.Run("pxe", "test", "--tftp", "10.0.0.5", "--client", "bios", "--json");
        var missing = _host.Run("pxe", "test", "--client", "bios", "--client", "uefi-x64");

        Assert.True(text.ExitCode == ExitCodes.Success, text.All);
        Assert.Contains("undionly.kkpxe", text.Output);
        using var document = JsonDocument.Parse(json.Output);
        Assert.True(document.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("ok", document.RootElement.GetProperty("checks")[0].GetProperty("status").GetString());
        var offer = document.RootElement.GetProperty("offers")[0];
        Assert.Equal(("10.0.0.50", "10.0.0.5"), (offer.GetProperty("address").GetString(), offer.GetProperty("bootServer").GetString()));
        Assert.Equal(ExitCodes.Error, missing.ExitCode);
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("pxe", "test", "--client", "mac").ExitCode);
    }

    private string Preset()
    {
        var preset = new Preset();
        preset.Deployment.Fog.Enabled = true;
        preset.Deployment.Fog.ServerUrl = "https://fog.exemple.local/fog/";
        return _directory.Save(preset, "poste");
    }

    private sealed class FakeNetwork : IPxeProbeNetwork
    {
        public List<PxeOffer> Offers { get; } = [];

        public Dictionary<string, byte[]> Files { get; } = [];

        public Dictionary<string, IPAddress> Names { get; } = [];

        public TimeSpan Timeout { get; private set; }

        public Task<IReadOnlyList<PxeOffer>> DiscoverAsync(IReadOnlyList<PxeProbeClient> clients, TimeSpan timeout, CancellationToken cancellationToken)
        {
            Timeout = timeout;
            return Task.FromResult<IReadOnlyList<PxeOffer>>(Offers.Where(o => clients.Contains(o.Client)).ToList());
        }

        public Task<PxeOffer?> RequestBootServerAsync(PxeOffer offer, TimeSpan timeout, CancellationToken cancellationToken) => Task.FromResult<PxeOffer?>(null);

        public Task<PxeFileResult> ReadTftpAsync(string server, string file, TimeSpan timeout, CancellationToken cancellationToken) => Task.FromResult(Read(file));

        public Task<PxeFileResult> ReadHttpAsync(Uri address, string? pinnedCaFingerprint, TimeSpan timeout, CancellationToken cancellationToken) => Task.FromResult(Read(address.AbsoluteUri));

        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string server, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IPAddress>>(IPAddress.TryParse(server, out var address) || Names.TryGetValue(server, out address) ? [address] : []);

        private PxeFileResult Read(string name) => Files.TryGetValue(name, out var content)
            ? new PxeFileResult(name) { Head = content, Size = content.Length, Duration = TimeSpan.FromMilliseconds(5) }
            : new PxeFileResult(name) { Error = "absent" };
    }
}
