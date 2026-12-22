using System.Security.Cryptography;
using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Xunit.Abstractions;

namespace Ntlike.Core.Tests.Deployment.Pxe;

/// <summary>Étape du réseau d'essai de <c>tests/EndToEnd/fog/pxe</c> : ignorée hors de ce réseau.</summary>
public sealed class PxeFieldFactAttribute : FactAttribute
{
    public PxeFieldFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NTLIKE_PXE_FIELD")))
        {
            Skip = "Réseau d'essai absent (voir tests/EndToEnd/fog/pxe/README.md).";
        }
    }
}

/// <summary>
/// Ce que NTLike fait pendant l'essai du démarrage réseau. <c>essai.sh</c> lance ces étapes une par une, et des postes QEMU
/// entre elles ; <c>NTLIKE_PXE_FIELD</c> est le dossier de travail.
/// </summary>
public sealed class PxeFieldTests(ITestOutputHelper output)
{
    private static string Work => Environment.GetEnvironmentVariable("NTLIKE_PXE_FIELD")!;

    private static string Variable(string name) => Environment.GetEnvironmentVariable("NTLIKE_FOG_" + name) ?? string.Empty;

    private static FogApiClientOptions Options => new()
    {
        Server = FogServerAddress.Parse(Variable("URL")),
        Credentials = new FogBearerTokenCredentials { Token = SecretValue.FromPlain(Variable("TOKEN")) },
        PinnedCaFingerprint = Variable("CA_FINGERPRINT"),
    };

    private static Preset Preset()
    {
        var preset = new Preset { Name = "ntlike-essai" };
        var deployment = preset.Deployment;
        deployment.Fog.Enabled = true;
        deployment.Fog.ServerUrl = Variable("URL");
        deployment.Fog.ApiToken = SecretValue.FromPlain(Variable("TOKEN"));
        deployment.Fog.CaFingerprint = Variable("CA_FINGERPRINT");
        deployment.Fog.Publish.UserName = Variable("WEB_USER");
        deployment.Fog.Publish.Password = SecretValue.FromPlain(Variable("WEB_PASSWORD"));
        deployment.Pxe.Enabled = true;
        deployment.Pxe.DhcpServers = DhcpServerKinds.Isc | DhcpServerKinds.Kea | DhcpServerKinds.DnsmasqProxy;
        deployment.Pxe.UefiX86BootFile = "i386-efi/snponly.efi";
        deployment.Pxe.Subnet = "10.77.0.0";
        deployment.Pxe.RangeStart = "10.77.0.100";
        deployment.Pxe.RangeEnd = "10.77.0.200";
        deployment.Pxe.Gateway = "10.77.0.1";
        deployment.Pxe.HttpBootUrl = "http://10.77.0.1/boot";
        return preset;
    }

    /// <summary>Écrit dans <c>pxe</c> les fichiers DHCP que la construction met dans <c>{output}\PXE</c>.</summary>
    [PxeFieldFact]
    public void Dhcp_FilesAreWritten()
    {
        var plan = PxePlanner.CreateArtifacts(Deploy.Global(Preset())).ToList();
        var files = plan.SelectMany(s => s.Actions).OfType<WriteTextFileAction>().ToList();
        Assert.Equal(["dhcpd.conf", "kea-dhcp4.conf", "dnsmasq-proxy.conf"], files.Select(f => f.Path.Split('\\')[^1]));
        foreach (var file in files)
        {
            File.WriteAllText(Path.Combine(Work, "pxe", file.Path.Split('\\')[^1]), file.Content);
        }
    }

    /// <summary>Diagnostic depuis un autre poste du réseau : chaque type de poste, chaque fichier, la page de FOG.</summary>
    [PxeFieldFact]
    public async Task Probe_AgreesWithTheMachines()
    {
        var options = PxeProbeOptions.FromPreset(Preset().Deployment);
        var report = await new PxeProbe(options).RunAsync();
        foreach (var check in report.Checks)
        {
            output.WriteLine($"{check.Status} {check.Subject} : {check.Message} {check.Remedy}");
        }

        Assert.True(report.Succeeded);
    }

    /// <summary>Envoi du WinPE, puis publication sans changement, puis un seul fichier remplacé.</summary>
    [PxeFieldFact]
    public async Task WinPE_IsStoredOnce()
    {
        var preset = Preset();
        var fog = preset.Deployment.Fog;
        fog.Publish.CreateImage = false;
        fog.Publish.UploadWinPE = true;
        fog.Menu.Enabled = true;
        fog.Menu.TimeoutSeconds = 8;
        fog.Menu.DefaultEntry = fog.IpxeMenuEntryName;
        using var client = await FogApiClient.CreateAsync(Options);

        await PublishAsync(client, preset);
        Assert.False((await PublishAsync(client, preset)).HasChanges);

        var entry = await client.FindPxeMenuEntryAsync(fog.IpxeMenuEntryName);
        Assert.True(entry!.WinpeId > 0);
        await CheckServedAsync(entry.WinpeId!.Value);

        var bcd = Path.Combine(Work, "media", "Boot", "BCD");
        await File.AppendAllTextAsync(bcd, "suite");
        var third = await PublishAsync(client, preset);
        Assert.Equal(["BCD"], third.Items.Where(i => i.Outcome == FogPublishOutcome.Updated).SelectMany(i => i.Changes).Select(c => c.Label));
        await CheckServedAsync(entry.WinpeId!.Value);
    }

    private async Task CheckServedAsync(int id)
    {
        using var http = new HttpClient();
        foreach (var (local, served) in new[] { ("Boot/BCD", "bcd"), ("Boot/boot.sdi", "boot.sdi"), ("sources/boot.wim", "boot.wim") })
        {
            await using var stream = await http.GetStreamAsync(new Uri($"{Variable("HTTP_URL")}/service/ipxe/winpe/{id}/{served}"));
            var remote = Convert.ToHexString(await SHA256.HashDataAsync(stream));
            Assert.Equal(Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(Work, "media", local)))), remote);
        }
    }

    private async Task<FogPublishReport> PublishAsync(FogApiClient client, Preset preset)
    {
        using var publisher = new FogPublisher(
            client,
            preset,
            new FogPublishInputs { Build = 26200, WinPEMediaDirectory = Path.Combine(Work, "media") },
            signIn: token => FogWebSession.FromPresetAsync(preset.Deployment.Fog.Publish, Options, null, token));
        var report = await publisher.PublishAsync();
        output.WriteLine($"--- {report.Summary}");
        foreach (var item in report.Items)
        {
            output.WriteLine(item + string.Concat(item.Warnings.Select(w => "\n    ! " + w)));
        }

        Assert.False(report.HasFailures);
        return report;
    }
}
