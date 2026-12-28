using System.Text;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Deployment.Fog.Registration;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Execution;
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
        fog.Registration.Plugin.PrimaryDisk = "/dev/nvme0n1";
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
                Assert.Equal("/dev/nvme0n1", host.KernelDevice);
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
            var marked = await client.ListAllAsync<FogMacAssociation>(FogClasses.MacAssociation, new FogQuery().Where("hostID", docked.Id!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            Assert.True(marked.Single(m => m.Mac!.Equals(dock, StringComparison.OrdinalIgnoreCase)).IgnoresImaging);
            Assert.False(marked.Single(m => m.Mac!.Equals(inside, StringComparison.OrdinalIgnoreCase)).IgnoresImaging);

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

    private async Task<FogPublishReport> RunAsync(FogApiClient client, Preset preset, bool apply)
    {
        var root = Directory.CreateDirectory(_temp.Combine("server")).FullName;
        Directory.CreateDirectory(Path.Combine(root, "opt", "fog"));
        await File.WriteAllTextAsync(Path.Combine(root, "opt", "fog", ".fogsettings"), "fogprogramdir='/base'\n");
        if (!Directory.Exists(Path.Combine(root, "base")))
        {
            Directory.CreateSymbolicLink(Path.Combine(root, "base"), Variable("BASE"));
        }

        using var publisher = new FogPublisher(
            client,
            preset,
            new FogPublishInputs { Build = 26200 },
            openShell: _ => Task.FromResult<IFogServerShell?>(new RootedShell(root)));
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

        foreach (var entry in (await client.ListAllAsync<FogPxeMenuEntry>(FogClasses.PxeMenu, new FogQuery { Length = 500 })).Where(e => e.Name?.EndsWith(name, StringComparison.Ordinal) == true))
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

    /// <summary>Le serveur est cette machine : les commandes y sont lancées avec le dossier de FOG de l'essai.</summary>
    private sealed class RootedShell(string root) : IFogServerShell
    {
        private readonly FogDirectImageTests.LocalShell _shell = new();
        private readonly string _home = Directory.CreateDirectory(Path.Combine(root, "home")).FullName;

        public void Dispose() => _shell.Dispose();

        public Task<IReadOnlyList<FogServerFile>> ListAsync(string directory, CancellationToken cancellationToken) => _shell.ListAsync(Home(directory), cancellationToken);

        public Task CreateDirectoryAsync(string directory, CancellationToken cancellationToken) => _shell.CreateDirectoryAsync(Home(directory), cancellationToken);

        public Task UploadAsync(Stream content, string path, DateTime? modifiedUtc, Action<long>? sent, CancellationToken cancellationToken) =>
            _shell.UploadAsync(content, Home(path), modifiedUtc, sent, cancellationToken);

        public Task DeleteAsync(string path, CancellationToken cancellationToken) => _shell.DeleteAsync(Home(path), cancellationToken);

        public Task<FogServerCommandResult> RunAsync(string command, string? input, CancellationToken cancellationToken) =>
            _shell.RunAsync($"cd {FogDriverKit.ShellQuote(_home)}; export NTLIKE_ROOT={FogDriverKit.ShellQuote(root)}; {command}", input, cancellationToken);

        private string Home(string path) => Path.IsPathRooted(path) ? path : Path.Combine(_home, path);
    }
}
