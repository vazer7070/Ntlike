using System.Globalization;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Deployment.Fog;

namespace Ntlike.Core.Tests.Deployment.Reports;

/// <summary>
/// Le rapport par un vrai serveur FOG jetable (voir <see cref="FogLiveServerTests"/>) : snapin publié, tâche lancée, sortie du vrai script rendue comme
/// le fait le client historique, puis relue. Les objets créés s'appellent <c>np-…</c> et sont supprimés.
/// </summary>
[Collection("Réglages du serveur FOG")]
public sealed class ComputerReportLiveTests
{
    private static string Variable(string name) => Environment.GetEnvironmentVariable("NTLIKE_FOG_" + name) ?? string.Empty;

    /// <summary>Date de déploiement, à quelques minutes de maintenant.</summary>
    private static Dictionary<string, string> Deployed(int minutes) =>
        new() { ["deployed"] = DateTime.UtcNow.AddMinutes(minutes).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) };

    [LiveFogFact(NeedsSnapinStorage = true)]
    public async Task Report_GoesThroughTheServer()
    {
        var name = "np-" + Guid.NewGuid().ToString("N")[..8];
        var bytes = Guid.NewGuid().ToByteArray();
        var mac = $"02:{bytes[0]:x2}:{bytes[1]:x2}:{bytes[2]:x2}:{bytes[3]:x2}:{bytes[4]:x2}";
        using var client = await FogApiClient.CreateAsync(new FogApiClientOptions
        {
            Server = FogServerAddress.Parse(Variable("URL")),
            Credentials = new FogBearerTokenCredentials { Token = SecretValue.FromPlain(Variable("TOKEN")) },
            PinnedCaFingerprint = Variable("CA_FINGERPRINT"),
        });
        var preset = new Preset { Name = name };
        preset.Deployment.Fog.Enabled = true;
        preset.PostSetup.Report.Enabled = true;
        preset.PostSetup.Software.Add(new SoftwareItem { Name = "7-Zip", Kind = SoftwareKind.Winget, PackageId = "7zip.7zip" });
        int? host = null;
        try
        {
            using (var publisher = new FogPublisher(client, preset, new FogPublishInputs { Build = 26200 }))
            {
                var published = await publisher.PublishAsync();
                Assert.False(published.HasFailures, string.Join('\n', published.Items.Select(i => i.Error)));
                Assert.Single(published.Items, i => i.Kind == FogPublishKind.Snapin);
            }

            var image = await client.FindImageByNameAsync(name);
            host = (await client.RegisterHostAsync(new FogHostRegistration { Name = name.ToUpperInvariant(), Macs = [mac], ImageId = image!.Id })).Id;
            await client.UpdateHostAsync(host!.Value, new FogHostUpdate { UseAd = true, AdDomain = "np.example.test", OtherFields = Deployed(-20) });

            var missing = Assert.Single(await FogReportSource.ReadAsync(client, preset, onlyPreset: true));
            Assert.Equal((ComputerVerdict.Missing, name.ToUpperInvariant()), (missing.Verdict, missing.Name));

            Assert.Null(Assert.Single(await FogReportSource.RequestAsync(client, [missing])).Error);
            var task = Assert.Single(await client.ListAllAsync<FogSnapinTask>(FogClasses.SnapinTask, new FogQuery().Where("hostID", host.Value.ToString(CultureInfo.InvariantCulture))));

            using var computer = new ReportSandbox(preset).Done();
            computer.Registry["Build|Preset"] = name;
            computer.Phase("PostSetup", 1, ("Logiciel 1 : 7-Zip", "Failed", "Code de sortie 1603", 12));
            var run = computer.Run("Snapin", environment: new Dictionary<string, string> { ["FOG_URL"] = Variable("HTTP_URL"), ["FOG_SNAPIN_TASK_ID"] = task.Id!.Value.ToString(CultureInfo.InvariantCulture), ["FOG_MAC_ADDRESSES"] = mac });
            Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
            Assert.Contains("Rapport rendu à FOG", computer.JournalText, StringComparison.Ordinal);

            var entry = Assert.Single(await FogReportSource.ReadAsync(client, preset, onlyPreset: true));
            Assert.Equal(ComputerVerdict.Failed, entry.Verdict);
            Assert.Equal(["7-Zip : Code de sortie 1603", $"Nom PC-01, {name.ToUpperInvariant()} dans FOG", "Non joint au domaine np.example.test demandé par FOG"], entry.Reasons);
            Assert.Equal(("LENOVO 21CBCTO1WW", name, host), (entry.Model, entry.Image, entry.HostId));

            // Redéployé depuis : ce rapport ne vaut plus.
            await client.UpdateHostAsync(host.Value, new FogHostUpdate { OtherFields = Deployed(20) });
            Assert.Equal(ComputerVerdict.Missing, Assert.Single(await FogReportSource.ReadAsync(client, preset, onlyPreset: true)).Verdict);
        }
        finally
        {
            if (host is { } id)
            {
                await client.DeleteHostAsync(id);
            }

            if (await client.FindSnapinByNameAsync(FogReportSnapin.SnapinNameOf(preset)) is { Id: { } snapin })
            {
                await client.DeleteSnapinAsync(snapin);
            }

            if (await client.FindImageByNameAsync(name) is { Id: { } id2 })
            {
                await client.DeleteAsync(FogClasses.Image, id2);
            }
        }
    }
}
