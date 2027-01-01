using System.Diagnostics;
using System.Text;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Deployment.Fog.Registration;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Execution;
using Ntlike.Tests.Shared;
using Xunit.Abstractions;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>
/// Inscription de postes neufs sur un vrai serveur FOG jetable : le test poste ce que FOS envoie (<c>service/auto.register.php</c>),
/// sans image ni PXE. L'extension y est installée par son vrai installateur, lancé sur place au lieu de passer par SSH. Les réglages
/// du serveur sont remis comme avant.
/// </summary>
[Collection("Réglages du serveur FOG")]
public sealed class FogRegistrationLiveTests(ITestOutputHelper output) : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly List<int> _hosts = [];

    public void Dispose() => _temp.Dispose();

    private static string Variable(string name) => Environment.GetEnvironmentVariable("NTLIKE_FOG_" + name) ?? string.Empty;

    private static FogApiClientOptions Options => new()
    {
        Server = FogServerAddress.Parse(Variable("URL")),
        Credentials = new FogBearerTokenCredentials { Token = SecretValue.FromPlain(Variable("TOKEN")) },
        PinnedCaFingerprint = Variable("CA_FINGERPRINT"),
    };

    private static Preset Preset(string name)
    {
        var preset = new Preset { Name = name };
        var fog = preset.Deployment.Fog;
        fog.Enabled = true;
        fog.Publish.Enabled = true;
        fog.Ssh.Enabled = true;
        fog.Publish.Groups.Add(name);
        fog.Publish.ActiveDirectoryDefaults = true;
        fog.Registration.Enabled = true;
        fog.Registration.Slug = name;
        fog.Registration.NameMask = "UC{MAC:12}";
        fog.Registration.Groups.Add(name);
        fog.Registration.Plugin.Enabled = true;
        fog.Publish.TargetDisk = new() { Choice = TargetDiskChoice.Smallest };
        fog.Publish.GroupKernelArguments = "ntlike=inscrit";
        preset.Unattend.ComputerNameFallback = ComputerNameFallback.None;
        preset.Unattend.ComputerNameIgnoredAddresses = ["00:50:B6"];
        preset.Domain.Mode = DomainJoinMode.FogClient;
        preset.Domain.Domain = "np.example.test";
        preset.Domain.OrganizationalUnit = "OU=Postes,DC=np,DC=example,DC=test";
        preset.Domain.Username = "jonction";
        preset.Domain.Password = SecretValue.FromPlain("essai-" + name);
        return preset;
    }

    [LiveFogFact(NeedsLocalServer = true)]
    public async Task New_computers_get_everything_from_one_publication()
    {
        var name = "nr-" + Guid.NewGuid().ToString("N")[..8];
        var serial = name[3..].ToUpperInvariant();
        using var client = await FogApiClient.CreateAsync(Options);
        var settings = await client.ListSettingsAsync();
        var preset = Preset(name);
        preset.Deployment.Fog.Registration.SmbiosIdentity = FogSmbiosIdentity.Register;
        var mac = RandomMac();
        try
        {
            var preview = await RunAsync(client, preset, apply: false);
            Assert.False(preview.HasFailures);
            Assert.Equal(FogPublishOutcome.Created, Assert.Single(preview.Items, i => i.Kind == FogPublishKind.Plugin).Outcome);
            Assert.False(Directory.Exists(Path.Combine(Variable("BASE"), "plugins", "ntlike")));

            Assert.False((await RunAsync(client, preset, apply: true)).HasFailures);
            var image = (await client.FindImageByNameAsync(name))!.Id;
            var group = (await client.FindGroupByNameAsync(name))!.Id!.Value;
            Assert.Empty(await client.ListGroupHostIdsAsync(group));
            foreach (var file in Directory.EnumerateFiles(Path.Combine(Variable("BASE"), "plugins", "ntlike"), "*", SearchOption.AllDirectories))
            {
                Assert.DoesNotContain("essai-", await File.ReadAllTextAsync(file), StringComparison.Ordinal);
            }

            // Deux postes neufs, sans nouvelle publication.
            foreach (var (address, number) in new[] { (mac, serial + "A"), (RandomMac(), serial + "B") })
            {
                output.WriteLine(await RegisterAsync(address, number));
                var host = await FindAsync(client, address);
                Assert.Equal(NameOf(address), host.Name);
                Assert.Equal(image, host.ImageId);
                Assert.Equal("1", host.UseAd);
                Assert.Equal("np.example.test", host.AdDomain);
                Assert.Equal("OU=Postes,DC=np,DC=example,DC=test", host.AdOu);
                Assert.Equal("jonction", host.AdUser);
                Assert.True(host.Enforce);
                Assert.Equal("ntlike=inscrit smallsize=1", host.KernelArgs);
                Assert.Contains(host.Id!.Value, await client.ListGroupHostIdsAsync(group));
                Assert.Contains(await client.ListActiveTasksAsync(), t => t.HostId == host.Id && t.Name!.Contains(NameOf(address), StringComparison.Ordinal));
            }

            // Réinstallation : même hôte, même nom.
            var before = await FindAsync(client, mac);
            Assert.Contains(NameOf(mac), await RegisterAsync(mac, serial + "A"), StringComparison.Ordinal);
            var after = await FindAsync(client, mac);
            Assert.Equal((before.Id, before.Name), (after.Id, after.Name));

            // Un dock écarté est lu avant la carte du poste : il ne donne ni le nom ni l'adresse principale.
            var (dock, inside) = (Dock(), RandomMac());
            output.WriteLine(await RegisterAsync(dock + "|" + inside, serial + "C"));
            var docked = await FindAsync(client, inside);
            Assert.Equal(NameOf(inside), docked.Name);
            Assert.Equal(inside, docked.PrimaryMac?.ToLowerInvariant());
            var marked = await client.ListAllAsync<FogMacAddressAssociation>(FogClasses.MacAssociation, new FogQuery().Where("hostID", docked.Id!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            Assert.True(marked.Single(m => m.Mac!.Equals(dock, StringComparison.OrdinalIgnoreCase)).ImageIgnore);
            Assert.False(marked.Single(m => m.Mac!.Equals(inside, StringComparison.OrdinalIgnoreCase)).ImageIgnore);

            // Un dock partagé sans autre carte : chaque poste s'inscrit, sans nom tiré du dock ni jonction.
            var shared = Dock();
            foreach (var number in new[] { serial + "D", serial + "E" })
            {
                output.WriteLine(await RegisterAsync(shared, number));
            }

            var unnamed = (await ToRenameAsync(client, group)).ToList();
            Assert.Equal(2, unnamed.Count);
            Assert.All(unnamed, h => Assert.NotEqual("1", h.UseAd));

            // Nom déjà pris : l'hôte existant garde le sien, le nouveau attend.
            var taken = RandomMac();
            var owner = await client.RegisterHostAsync(new FogHostRegistration { Name = NameOf(taken), Macs = [RandomMac()], Groups = [group] });
            output.WriteLine(await RegisterAsync(taken, serial + "F"));
            var refused = await FindAsync(client, taken);
            Assert.Equal(taken.Replace(":", string.Empty, StringComparison.Ordinal), refused.Name);
            Assert.StartsWith(FogRegistrationPlugin.ToRenameMark, refused.Description, StringComparison.Ordinal);
            Assert.Contains(owner.Id!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), refused.Description, StringComparison.Ordinal);
            Assert.NotEqual("1", refused.UseAd);

            Assert.False((await RunAsync(client, preset, apply: false)).Items.Single(i => i.Kind == FogPublishKind.Plugin).Changes.Count > 0);

            // Un hôte modifié à la main revient au preset ; celui dont une tâche est en cours garde son image.
            var drifted = await client.RegisterHostAsync(new FogHostRegistration { Name = "essai-" + serial, Macs = [Dock(), RandomMac()], Groups = [group] });
            _hosts.Add(drifted.Id!.Value);
            await client.UpdateHostAsync(before.Id!.Value, new FogHostUpdate { AdOu = "OU=Ailleurs", Enforce = false });
            var sync = new FogHostSync(client, preset, new FogPublishInputs { Build = 26200 }, new FogHostSyncOptions { Rename = true });
            foreach (var row in await sync.CheckAsync())
            {
                output.WriteLine($"{row.Name} : {row.State} {string.Join(" ; ", row.Changes)} {string.Join(" ; ", row.Notes)}");
            }

            var synced = await sync.ApplyAsync(await sync.CheckAsync());
            Assert.DoesNotContain(synced, r => r.State == FogHostSyncState.Failed);
            var corrected = (await client.GetHostAsync(drifted.Id!.Value))!;
            Assert.StartsWith("UCA4BB", corrected.Name, StringComparison.Ordinal);
            Assert.Equal((image, "1", "np.example.test", true), (corrected.ImageId, corrected.UseAd, corrected.AdDomain, corrected.Enforce));
            Assert.StartsWith("a4:bb", corrected.PrimaryMac?.ToLowerInvariant(), StringComparison.Ordinal);
            Assert.Equal("OU=Postes,DC=np,DC=example,DC=test", (await client.GetHostAsync(before.Id!.Value))!.AdOu);
            Assert.All(await sync.CheckAsync(), r => Assert.Equal(FogHostSyncState.Unchanged, r.State));

            // Extension retirée du preset : la règle part, et plus rien ne change à l'inscription.
            preset.Deployment.Fog.Registration.Plugin.Enabled = false;
            preset.Deployment.Fog.Registration.NameMask = "MAC";
            Assert.False((await RunAsync(client, preset, apply: true)).HasFailures);
            Assert.False(Directory.Exists(Path.Combine(Variable("BASE"), "plugins", "ntlike")));
            var plain = RandomMac();
            output.WriteLine(await RegisterAsync(plain, serial + "G"));
            Assert.Equal(plain.Replace(":", string.Empty, StringComparison.Ordinal), (await FindAsync(client, plain)).Name);
        }
        finally
        {
            await CleanAsync(client, name, settings);
        }
    }

    /// <summary>Un ordinateur que le preset ne concerne pas garde ce que FOG lui a donné.</summary>
    [LiveFogFact(NeedsLocalServer = true)]
    public async Task Other_computers_are_left_alone()
    {
        var name = "nr-" + Guid.NewGuid().ToString("N")[..8];
        using var client = await FogApiClient.CreateAsync(Options);
        var settings = await client.ListSettingsAsync();
        try
        {
            Assert.False((await RunAsync(client, Preset(name), apply: true)).HasFailures);
            await client.UpdateSettingAsync((await client.ListSettingsAsync())["FOG_QUICKREG_GROUP_ASSOC"].Id!.Value, "0");
            await client.UpdateSettingAsync((await client.ListSettingsAsync())["FOG_QUICKREG_IMG_ID"].Id!.Value, "0");
            var mac = RandomMac();
            output.WriteLine(await RegisterAsync(mac, "SN" + name[3..]));
            var host = await FindAsync(client, mac);
            Assert.Equal(mac.Replace(":", string.Empty, StringComparison.Ordinal), host.Name);
            Assert.NotEqual("1", host.UseAd);
        }
        finally
        {
            await CleanAsync(client, name, settings);
        }
    }

    /// <summary>Deux presets d'un même groupe, puis un identifiant changé : le poste suit toujours la dernière publication de son image.</summary>
    [LiveFogFact(NeedsLocalServer = true)]
    public async Task A_computer_follows_the_preset_of_its_image()
    {
        var name = "nr-" + Guid.NewGuid().ToString("N")[..8];
        using var client = await FogApiClient.CreateAsync(Options);
        var settings = await client.ListSettingsAsync();
        var (first, second) = (Preset(name + "a"), Preset(name + "b"));
        foreach (var preset in new[] { first, second })
        {
            preset.Deployment.Fog.Publish.Groups = [name];
            preset.Deployment.Fog.Registration.Groups = [name];
            preset.Deployment.Fog.Registration.NameMask = (preset == first ? "A" : "B") + "{MAC:12}";
            preset.Domain.OrganizationalUnit = preset == first ? "OU=a" : "OU=b";
        }

        try
        {
            Assert.False((await RunAsync(client, first, apply: true)).HasFailures);
            Assert.False((await RunAsync(client, second, apply: true)).HasFailures);
            await RegisteredAsync("OU=b");
            second.Deployment.Fog.Registration.Slug = "zz-" + name;
            second.Domain.OrganizationalUnit = "OU=Neuve";
            Assert.False((await RunAsync(client, second, apply: true)).HasFailures);
            await RegisteredAsync("OU=Neuve");

            // Sans SSH, l'extension déjà sur le serveur suffit, même désactivée.
            await FogPluginServer.DeactivateAsync(client, default);
            Assert.False((await RunAsync(client, second, apply: true, ssh: false)).HasFailures);
            Assert.True((await FogPluginServer.FindAsync(client, default))!.IsActive);
            await RegisteredAsync("OU=Neuve");
        }
        finally
        {
            await CleanAsync(client, name, settings);
            foreach (var image in new[] { first, second })
            {
                if (await client.FindImageByNameAsync(image.Name) is { Id: { } id })
                {
                    await client.DeleteImageAsync(id);
                }
            }
        }

        async Task RegisteredAsync(string unit)
        {
            var mac = RandomMac();
            output.WriteLine(await RegisterAsync(mac, "SN" + mac.Replace(":", string.Empty, StringComparison.Ordinal)));
            var host = await FindAsync(client, mac);
            Assert.Equal(("B" + NameOf(mac)[2..], unit), (host.Name, host.AdOu));
        }
    }

    /// <summary>Sans SSH, rien n'est publié tant que l'installateur enregistré par la fenêtre n'a pas été lancé, même si FOG se souvient d'une ancienne extension.</summary>
    [LiveFogFact(NeedsLocalServer = true)]
    public async Task Without_ssh_the_saved_installer_is_enough()
    {
        var name = "nr-" + Guid.NewGuid().ToString("N")[..8];
        using var client = await FogApiClient.CreateAsync(Options);
        var settings = await client.ListSettingsAsync();
        var preset = Preset(name);
        try
        {
            var refused = Assert.Single((await RunAsync(client, preset, apply: true, ssh: false)).Items);
            Assert.Equal((FogPublishKind.Plugin, FogPublishOutcome.Failed), (refused.Kind, refused.Outcome));
            Assert.Contains("install.sh", refused.Error, StringComparison.Ordinal);
            Assert.Null(await client.FindImageByNameAsync(name));
            Assert.Null(await client.FindGroupByNameAsync(name));

            var kit = Directory.CreateDirectory(_temp.Combine("kit")).FullName;
            foreach (var (file, content) in FogRegistrationPlugin.Installer(preset))
            {
                await File.WriteAllTextAsync(Path.Combine(kit, file), content);
            }

            var start = new ProcessStartInfo("sh", [Path.Combine(kit, FogRegistrationPlugin.InstallFileName)]);
            start.Environment["NTLIKE_ROOT"] = _temp.Combine("server");
            var (code, said, error) = TestProgram.Run(start);
            Assert.True(code == 0, said + error);
            await client.UpdateSettingAsync(settings[FogPluginServer.SystemSetting].Id!.Value, "1");

            Assert.False((await RunAsync(client, preset, apply: true, ssh: false)).HasFailures);
            var mac = RandomMac();
            output.WriteLine(await RegisterAsync(mac, "SN" + name[3..]));
            Assert.Equal(NameOf(mac), (await FindAsync(client, mac)).Name);
        }
        finally
        {
            await CleanAsync(client, name, settings);
        }
    }

    /// <summary>Poste inconnu, règle « seulement s'il n'y en a qu'un » : la première ligne de démarrage qui l'installe fait déjà demander le disque.</summary>
    [LiveFogFact(NeedsLocalServer = true)]
    public async Task An_unknown_computer_with_several_disks_is_asked()
    {
        var name = "nr-" + Guid.NewGuid().ToString("N")[..8];
        using var client = await FogApiClient.CreateAsync(Options);
        var settings = await client.ListSettingsAsync();
        var preset = Preset(name);
        preset.Deployment.Fog.Publish.TargetDisk = new() { Choice = TargetDiskChoice.Only };
        try
        {
            Assert.False((await RunAsync(client, preset, apply: true)).HasFailures);
            var mac = RandomMac();
            output.WriteLine(await RegisterAsync(mac, "SN" + name[3..]));
            var host = await FindAsync(client, mac);
            Assert.Equal("ntlike=inscrit diskselect=multi", host.KernelArgs);
            Assert.Contains(await client.ListActiveTasksAsync(), t => t.HostId == host.Id);

            using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
            using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["mac"] = mac, ["mac0"] = mac, ["arch"] = "x86_64", ["platform"] = "efi" });
            using var answer = await http.PostAsync(new Uri(Variable("HTTP_URL") + "/service/ipxe/boot.php"), form);
            var line = (await answer.Content.ReadAsStringAsync()).Split('\n').Single(l => l.Contains("type=down", StringComparison.Ordinal));
            Assert.Contains("diskselect=multi", line, StringComparison.Ordinal);
            Assert.DoesNotContain("fdrive=", line, StringComparison.Ordinal);
        }
        finally
        {
            foreach (var host in _hosts)
            {
                await client.CancelTasksAsync(FogTaskTarget.Host(host));
            }

            await CleanAsync(client, name, settings);
        }
    }

    internal static string NameOf(string mac) => "UC" + mac.Replace(":", string.Empty, StringComparison.Ordinal).ToUpperInvariant();

    private static string RandomMac()
    {
        var bytes = Guid.NewGuid().ToByteArray();
        return $"a4:bb:{bytes[0]:x2}:{bytes[1]:x2}:{bytes[2]:x2}:{bytes[3]:x2}";
    }

    private static string Dock() => "00:50:b6" + RandomMac()[8..];

    private async Task<FogHost> FindAsync(FogApiClient client, string mac)
    {
        var host = await client.FindHostByMacAsync(mac);
        Assert.NotNull(host);
        _hosts.Add(host.Id!.Value);
        return (await client.GetHostAsync(host.Id!.Value))!;
    }

    private async Task<IEnumerable<FogHost>> ToRenameAsync(FogApiClient client, int group)
    {
        var hosts = new List<FogHost>();
        foreach (var id in await client.ListGroupHostIdsAsync(group))
        {
            _hosts.Add(id);
            hosts.Add((await client.GetHostAsync(id))!);
        }

        return hosts.Where(h => h.Description?.StartsWith(FogRegistrationPlugin.ToRenameMark, StringComparison.Ordinal) == true);
    }

    /// <summary>Requête de FOS à l'inscription automatique puis à l'inventaire, champs en base64 ; rend la réponse montrée sur l'écran du poste.</summary>
    private static async Task<string> RegisterAsync(string macs, string serial)
    {
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
        static string Encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
        var uuid = new Guid(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(serial)).AsSpan(0, 16));
        var fields = new Dictionary<string, string>
        {
            ["mac"] = Encode(macs),
            ["sysserial"] = Encode(serial.ToLowerInvariant()),
            ["sysuuid"] = Encode(uuid.ToString()),
        };
        var answer = await PostAsync("auto.register.php");
        await PostAsync("inventory.php");
        return answer;

        async Task<string> PostAsync(string service)
        {
            using var response = await http.PostAsync(new Uri(Variable("HTTP_URL") + "/service/" + service), new FormUrlEncodedContent(fields));
            return (await response.Content.ReadAsStringAsync()).Trim();
        }
    }

    private async Task<FogPublishReport> RunAsync(FogApiClient client, Preset preset, bool apply, bool ssh = true)
    {
        var root = RootedFogShell.Prepare(_temp.Combine("server"));
        if (!Directory.Exists(Path.Combine(root, "base")))
        {
            Directory.CreateSymbolicLink(Path.Combine(root, "base"), Variable("BASE"));
        }

        using var publisher = new FogPublisher(
            client,
            preset,
            new FogPublishInputs { Build = 26200 },
            openShell: _ => Task.FromResult<IFogServerShell?>(ssh ? new RootedFogShell(root) : null));
        var report = apply ? await publisher.PublishAsync() : await publisher.PreviewAsync();
        foreach (var item in report.Items)
        {
            output.WriteLine(item + string.Concat(item.Warnings.Select(w => " ! " + w)));
        }

        return report;
    }

    private async Task CleanAsync(FogApiClient client, string name, IReadOnlyDictionary<string, FogSetting> settings)
    {
        foreach (var group in (await client.ListAllAsync<FogGroup>(FogClasses.Group)).Where(g => g.Name == name))
        {
            _hosts.AddRange(await client.ListGroupHostIdsAsync(group.Id!.Value));
            await client.DeleteGroupAsync(group.Id!.Value);
        }

        foreach (var host in _hosts.Distinct())
        {
            await client.DeleteHostAsync(host);
        }

        foreach (var entry in (await client.ListAllAsync<FogPxeMenuEntry>(FogClasses.PxeMenu, new FogQuery { Length = 500 })).Where(e => e.Name?.Contains(name, StringComparison.Ordinal) == true))
        {
            await client.DeleteAsync(FogClasses.PxeMenu, entry.Id!.Value);
        }

        if (await client.FindImageByNameAsync(name) is { Id: { } image })
        {
            await client.DeleteImageAsync(image);
        }

        foreach (var (key, now) in await client.ListSettingsAsync())
        {
            if (key == "FOG_AD_DEFAULT_PASSWORD")
            {
                await client.UpdateSettingAsync(now.Id!.Value, string.Empty);
            }
            else if (settings.TryGetValue(key, out var before) && before.Value is not null && now.Value != before.Value
                && (key.Contains("QUICKREG", StringComparison.Ordinal) || key.Contains("AD_DEFAULT", StringComparison.Ordinal) || key is FogDocks.IdentitySetting or FogPluginServer.SystemSetting))
            {
                await client.UpdateSettingAsync(now.Id!.Value, before.Value);
            }
        }

        var plugin = Path.Combine(Variable("BASE"), "plugins", "ntlike");
        if (Directory.Exists(plugin))
        {
            Directory.Delete(plugin, true);
        }
    }
}
