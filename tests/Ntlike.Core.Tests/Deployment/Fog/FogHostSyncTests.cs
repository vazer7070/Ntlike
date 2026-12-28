using System.Text.Json.Nodes;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Deployment.Fog.Registration;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>Correction des hôtes des groupes du preset, sur un serveur FOG en mémoire (<see cref="FogServerModel"/>).</summary>
public sealed class FogHostSyncTests : IDisposable
{
    private readonly FogServerModel _server = new();
    private readonly Preset _preset = new() { Name = "Poste standard" };
    private readonly int _image;
    private readonly int _group;

    public FogHostSyncTests()
    {
        var fog = _preset.Deployment.Fog;
        fog.Enabled = true;
        fog.Publish.Groups.Add("Salle 1");
        _image = _server.Add("image", new JsonObject { ["name"] = "Poste standard" });
        _group = _server.Add("group", new JsonObject { ["name"] = "Salle 1" });
        _preset.Unattend.Enabled = true;
        _preset.Unattend.ComputerNameMode = ComputerNameMode.Pattern;
        _preset.Unattend.ComputerName = "UC{MAC:12}";
        _preset.Unattend.ComputerNameFallback = ComputerNameFallback.None;
    }

    public void Dispose() => _server.Dispose();

    [Fact]
    public async Task Only_the_differences_are_written_then_a_second_run_writes_nothing()
    {
        Domain();
        var right = Host("PC-1", "a4:bb:cc:00:00:01", h => (h["imageID"], h["useAD"], h["ADDomain"], h["ADOU"], h["ADUser"], h["enforce"]) = (_image, "1", "corp.example.test", "OU=Postes", "jonction", true));
        var wrong = Host("PC-2", "a4:bb:cc:00:00:02", h => (h["useAD"], h["ADDomain"], h["ADOU"], h["ADUser"], h["enforce"]) = ("1", "corp.example.test", "OU=Anciens", "jonction", true));

        var rows = await CheckAsync();
        Assert.Empty(_server.Writes);
        Assert.Equal(FogHostSyncState.Unchanged, rows.Single(r => r.Id == right).State);
        Assert.Equal(["image", "unité d'organisation"], rows.Single(r => r.Id == wrong).Changes.Select(c => c.Label));

        Assert.Equal([FogHostSyncState.Unchanged, FogHostSyncState.Updated], (await ApplyAsync()).Select(r => r.State));
        Assert.Equal($"PUT host/{wrong}", Assert.Single(_server.Writes));
        Assert.Equal(["ADOU", "imageID"], JsonNode.Parse(Assert.Single(_server.Bodies))!.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.All(await CheckAsync(), r => Assert.Equal(FogHostSyncState.Unchanged, r.State));
    }

    /// <summary>« Imposé même avec une session ouverte » est un réglage de l'extension : sans elle, l'hôte garde le sien.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_host_without_domain_receives_all_of_it_and_the_password_stays_out_of_the_report(bool plugin)
    {
        Domain();
        _preset.Deployment.Fog.Registration.Enabled = true;
        _preset.Deployment.Fog.Registration.Plugin.Enabled = plugin;
        _preset.Deployment.Fog.Registration.NameMask = "UC{MAC:12}";
        var id = Host("UCA4BBCC000001", "a4:bb:cc:00:00:01");

        var row = Assert.Single(await ApplyAsync());

        var saved = _server.All("host").Single(h => (int)h["id"]! == id);
        Assert.Equal(("1", "corp.example.test", "OU=Postes", "jonction"), (saved["useAD"]!.ToString(), saved["ADDomain"]!.ToString(), saved["ADOU"]!.ToString(), saved["ADUser"]!.ToString()));
        Assert.Equal(Convert.ToBase64String("secret-domaine"u8), saved["ADPass"]!.ToString());
        Assert.Equal(plugin ? "true" : null, saved["enforce"]?.ToString());
        Assert.Equal(plugin, row.Changes.Any(c => c.Label.StartsWith("imposé", StringComparison.Ordinal)));
        Assert.DoesNotContain("secret-domaine", string.Join(' ', row.Changes) + string.Join(' ', row.Notes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_the_preset_leaves_empty_comes_from_the_settings_of_fog()
    {
        Domain();
        (_preset.Domain.Username, _preset.Domain.Password, _preset.Domain.OrganizationalUnit) = (null, null, null);
        _server.Named("setting", "FOG_AD_DEFAULT_USER")["value"] = "compte-fog";
        _server.Named("setting", "FOG_AD_DEFAULT_OU")["value"] = "OU=A|;OU=B";
        Host("UCA4BBCC000001", "a4:bb:cc:00:00:01");

        var row = Assert.Single(await CheckAsync());

        Assert.Contains(new FogHostDifference("unité d'organisation", null, "OU=B"), row.Changes);
        Assert.Contains(new FogHostDifference("compte de jonction", null, "compte-fog"), row.Changes);
        Assert.Contains(row.Notes, n => n.Contains("mot de passe", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_image_of_a_busy_host_waits()
    {
        var busy = Host("PC-1", "a4:bb:cc:00:00:01");
        var free = Host("PC-2", "a4:bb:cc:00:00:02");
        _server.Busy.Add(busy);

        var rows = await ApplyAsync();

        Assert.Equal([FogHostSyncState.Unchanged, FogHostSyncState.Updated], rows.Select(r => r.State));
        Assert.Contains("tâche", Assert.Single(rows.Single(r => r.Id == busy).Notes), StringComparison.Ordinal);
        Assert.Equal($"PUT host/{free}", Assert.Single(_server.Writes));
    }

    [Fact]
    public async Task Names_are_only_changed_when_asked_and_never_given_twice()
    {
        var (first, second) = (Host("UCA4BBCC000002", "a4:bb:cc:00:00:01"), Host("ancien", "a4:bb:cc:00:00:02"));
        var taken = Host("poste", "a4:bb:cc:00:00:03");
        var other = _server.Add("host", new JsonObject { ["name"] = "UCA4BBCC000003", ["useAD"] = "0" });
        var twins = new[] { Host("jumeau-1", "a4:bb:cc:00:00:04"), Host("jumeau-2", "a4:bb:cc:00:00:04") };
        var docked = Host("portable", "00:50:b6:00:00:05");
        _preset.Unattend.ComputerNameIgnoredAddresses = ["00:50:B6"];

        Assert.DoesNotContain((await CheckAsync()).SelectMany(r => r.Changes), c => c.Label == "nom");

        var rows = await ApplyAsync(new() { Rename = true });
        Assert.Equal("UCA4BBCC000001", NameOf(first));
        Assert.Equal("UCA4BBCC000002", NameOf(second));
        Assert.Equal("poste", NameOf(taken));
        Assert.Contains($"n° {other}", string.Join(' ', Row(taken).Notes), StringComparison.Ordinal);
        Assert.All(twins, t => Assert.StartsWith("jumeau", NameOf(t), StringComparison.Ordinal));
        Assert.Contains("adresse absente ou ignorée", string.Join(' ', Row(docked).Notes), StringComparison.Ordinal);
        Assert.Equal(_server.All("host").Count, _server.All("host").Select(h => h["name"]!.ToString()).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        FogHostSyncRow Row(int id) => rows.Single(r => r.Id == id);
        string NameOf(int id) => _server.All("host").Single(h => (int)h["id"]! == id)["name"]!.ToString();
    }

    [Fact]
    public async Task Two_hosts_that_exchange_their_names_keep_them()
    {
        Host("UCA4BBCC000002", "a4:bb:cc:00:00:01");
        Host("UCA4BBCC000001", "a4:bb:cc:00:00:02");

        Assert.All(await CheckAsync(new() { Rename = true }), r => Assert.Contains(r.Notes, n => n.Contains("appartient déjà", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_host_waiting_for_its_name_has_no_domain_until_it_gets_one()
    {
        Domain();
        var id = Host("a4bbcc000001", "a4:bb:cc:00:00:01", h => h["description"] = FogRegistrationPlugin.ToRenameMark + "numero de serie absent. Bureau 12");

        var before = Assert.Single(await CheckAsync());
        Assert.DoesNotContain(before.Changes, c => c.Label == "jonction");
        Assert.Contains(before.Notes, n => n.Contains("nom reste à donner", StringComparison.Ordinal));

        Assert.Equal(FogHostSyncState.Updated, Assert.Single(await ApplyAsync(new() { Rename = true })).State);
        var saved = _server.All("host").Single(h => (int)h["id"]! == id);
        Assert.Equal(("UCA4BBCC000001", "Bureau 12", "1"), (saved["name"]!.ToString(), saved["description"]!.ToString(), saved["useAD"]!.ToString()));
    }

    /// <summary>Un compte d'ordinateur créé sous un autre nom resterait dans le domaine : un hôte pas encore joint attend le sien.</summary>
    [Theory]
    [InlineData(ComputerNameFallback.None, "UC{MAC:12}", "UCA4BBCC000001", true)]
    [InlineData(ComputerNameFallback.None, "UC{MAC:12}", "PC-ACCUEIL", false)]
    [InlineData(ComputerNameFallback.None, "PC-{RANDOM:6}", "PC-ACCUEIL", true)]
    [InlineData(ComputerNameFallback.None, "PC-{SERIAL}", "PC-ACCUEIL", true)]
    [InlineData(ComputerNameFallback.None, "PC-{SERIAL}", "a4bbcc000001", false)]
    [InlineData(ComputerNameFallback.OtherIdentifier, "UC{MAC:12}", "PC-ACCUEIL", true)]
    [InlineData(ComputerNameFallback.OtherIdentifier, "UC{MAC:12}", "a4bbcc000001", false)]
    public async Task The_domain_waits_for_the_name(ComputerNameFallback fallback, string pattern, string name, bool given)
    {
        Domain();
        (_preset.Unattend.ComputerName, _preset.Unattend.ComputerNameFallback) = (pattern, fallback);
        Host(name, "a4:bb:cc:00:00:01");
        var joined = Host("ancien", "a4:bb:cc:00:00:02", h => (h["useAD"], h["ADDomain"]) = ("1", "autre.example.test"));

        var rows = await CheckAsync();

        var row = rows.Single(r => r.Name == name);
        Assert.Equal(given, row.Changes.Any(c => c.Label == "jonction"));
        Assert.Equal(given ? [] : ["Domaine non donné : le nom reste à donner."], row.Notes);
        Assert.Contains(rows.Single(r => r.Id == joined).Changes, c => c.Label == "domaine");
    }

    [Fact]
    public async Task A_missing_group_is_said_and_the_others_are_read()
    {
        _preset.Deployment.Fog.Publish.Groups.Add("Salle 9");
        Host("PC-1", "a4:bb:cc:00:00:01");
        using var client = _server.Client();
        var sync = new FogHostSync(client, _preset, new FogPublishInputs(), new());

        Assert.Single(await sync.CheckAsync());

        Assert.Equal(["Salle 9"], sync.MissingGroups);
    }

    [Fact]
    public async Task The_addresses_of_docks_are_ignored_when_the_computer_has_another_one()
    {
        _preset.Unattend.ComputerNameIgnoredAddresses = ["00:50:B6"];
        var laptop = Host("portable", "00:50:b6:00:00:01", h => h["imageID"] = _image);
        var alone = Host("seul", "00:50:b6:00:00:02", h => h["imageID"] = _image);
        Address(laptop, "00:50:b6:00:00:01", primary: true);
        Address(laptop, "a4:bb:cc:00:00:01", primary: false);
        Address(alone, "00:50:b6:00:00:02", primary: true);

        var rows = await ApplyAsync();

        Assert.Equal([FogHostSyncState.Updated, FogHostSyncState.Unchanged], rows.Select(r => r.State));
        var addresses = _server.All("macaddressassociation");
        Assert.Equal(("0", "1", "1"), State(addresses[0]));
        Assert.Equal(("1", "", ""), State(addresses[1]));
        Assert.Equal(("true", "", ""), State(addresses[2]));
        Assert.All(await CheckAsync(), r => Assert.Equal(FogHostSyncState.Unchanged, r.State));

        using var client = _server.Client();
        await Assert.ThrowsAsync<InvalidOperationException>(() => FogDocks.IgnoreAsync(client, alone, ["00:50:B6"]));

        static (string, string, string) State(JsonObject a) => (a["primary"]!.ToString(), a["imageIgnore"]?.ToString() ?? "", a["clientIgnore"]?.ToString() ?? "");
    }

    [Fact]
    public async Task A_change_that_fog_does_not_keep_is_a_failure()
    {
        Host("PC-1", "a4:bb:cc:00:00:01");
        _server.Intercept = request => request.Method == HttpMethod.Put ? new HttpResponseMessage { Content = new StringContent("{\"id\":1}", System.Text.Encoding.UTF8, "application/json") } : null;

        var row = Assert.Single(await ApplyAsync());

        Assert.Equal(FogHostSyncState.Failed, row.State);
        Assert.Equal("FOG n'a pas gardé : image.", Assert.Single(row.Notes));
    }

    [Fact]
    public async Task Without_any_group_of_the_preset_nothing_is_read()
    {
        _preset.Deployment.Fog.Publish.Groups.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(() => CheckAsync());
        _preset.Deployment.Fog.Publish.Groups.Add("Salle 9");
        Assert.Contains("Salle 9", (await Assert.ThrowsAsync<InvalidOperationException>(() => CheckAsync())).Message, StringComparison.Ordinal);
    }

    private void Domain()
    {
        _preset.Domain.Mode = DomainJoinMode.FogClient;
        _preset.Domain.Domain = "corp.example.test";
        _preset.Domain.OrganizationalUnit = "OU=Postes";
        _preset.Domain.Username = "jonction";
        _preset.Domain.Password = SecretValue.FromPlain("secret-domaine");
    }

    private int Host(string name, string mac, Action<JsonObject>? change = null)
    {
        var id = _server.AddHost(name, _group);
        var host = _server.All("host").Single(h => (int)h["id"]! == id);
        (host["primac"], host["macs"]) = (mac, new JsonArray(mac));
        change?.Invoke(host);
        return id;
    }

    private void Address(int host, string mac, bool primary) =>
        _server.Add("macaddressassociation", new JsonObject { ["hostID"] = host, ["mac"] = mac, ["primary"] = primary });

    private async Task<IReadOnlyList<FogHostSyncRow>> CheckAsync(FogHostSyncOptions? options = null)
    {
        using var client = _server.Client();
        return await new FogHostSync(client, _preset, new FogPublishInputs(), options ?? new()).CheckAsync();
    }

    private async Task<IReadOnlyList<FogHostSyncRow>> ApplyAsync(FogHostSyncOptions? options = null)
    {
        using var client = _server.Client();
        var sync = new FogHostSync(client, _preset, new FogPublishInputs(), options ?? new());
        return await sync.ApplyAsync(await sync.CheckAsync());
    }
}
