using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Deployment.Fog;
using static Ntlike.Tests.Shared.ComputerReportSamples;

namespace Ntlike.Core.Tests.Deployment.Reports;

/// <summary>Rapports lus sur un serveur FOG en mémoire, et snapin qui les rend.</summary>
public sealed class FogReportSourceTests : IDisposable
{
    private readonly FogServerModel _server = new();
    private readonly int _snapin;

    public FogReportSourceTests()
    {
        _snapin = _server.Add("snapin", new JsonObject { ["name"] = "NTLike - Rapport - Postes" });
        _server.Add("snapin", new JsonObject { ["name"] = "7-Zip" });
    }

    public void Dispose() => _server.Dispose();

    [Fact]
    public async Task LastReportOfEachHost_IsCompared_AndSilentHostsAreListed()
    {
        // Rapport récent après un ancien ; nom et domaine différents dans FOG.
        var first = Host("PC-07", deployed: "2026-12-28 08:00:00", image: "Postes");
        (_server.Named("host", "PC-07")["useAD"], _server.Named("host", "PC-07")["ADDomain"]) = ("1", "corp.example");
        Task(first, "2026-12-28 08:30:00", Report() with { Written = DateTimeOffset.UnixEpoch, Verdict = ComputerVerdict.Failed });
        Task(first, "2026-12-28 09:00:00", Report());

        // Redéployé depuis son rapport : il n'en a plus.
        var second = Host("PC-08", deployed: "2026-12-28 12:00:00", image: "Postes", agent: "2026-12-28 12:30:00");
        Task(second, "2026-12-28 09:00:00", Report("PC-08"));
        _server.Add("inventory", new JsonObject { ["hostID"] = second, ["sysman"] = "Dell Inc.", ["sysproduct"] = "Latitude 5450", ["sysserial"] = "ABC1234" });
        _server.Add("hostdirectory", new JsonObject { ["hostID"] = second, ["joined"] = true, ["domain"] = "corp.example" });

        // Associé au snapin, déployé, muet. Jamais déployé, ou sans rapport avec NTLike : pas dans la liste.
        var third = Host("PC-09", deployed: "2026-12-28 12:00:00", image: "Autre");
        _server.Add("snapinassociation", new JsonObject { ["hostID"] = third, ["snapinID"] = _snapin });
        Host("PC-10", deployed: null, image: "Postes");
        Host("PC-11", deployed: "2026-12-28 12:00:00", image: "Autre");

        using var client = _server.Client();
        var entries = await FogReportSource.ReadAsync(client, new Preset { Name = "Postes" });

        Assert.Equal([("PC-01", ComputerVerdict.Review), ("PC-08", ComputerVerdict.Missing), ("PC-09", ComputerVerdict.Missing)], entries.Select(e => (e.Name, e.Verdict)));
        Assert.Equal(["Nom PC-01, PC-07 dans FOG", "Non joint au domaine corp.example demandé par FOG"], entries[0].Reasons);
        Assert.Equal(first, entries[0].HostId);
        Assert.StartsWith("Aucun rapport depuis le déploiement du ", entries[1].Reasons[0], StringComparison.Ordinal);
        Assert.StartsWith("Agent FOG vu le ", entries[1].Reasons[1], StringComparison.Ordinal);
        Assert.Equal(("Dell Inc. Latitude 5450", "ABC1234", "corp.example", "Postes"), (entries[1].Model, entries[1].Serial, entries[1].Domain, entries[1].Image));
        Assert.Single(entries[2].Reasons);

        entries = await FogReportSource.ReadAsync(client, new Preset { Name = "Postes" }, onlyPreset: true);
        Assert.Equal(["PC-01", "PC-08"], entries.Select(e => e.Name));
        Assert.Empty(_server.Writes);
    }

    /// <summary>L'horloge d'un ordinateur avançait à son ancien rapport : celui que le serveur a reçu en dernier compte.</summary>
    [Fact]
    public async Task LastReport_IsTheLastReceived_WhateverTheClockOfTheComputer()
    {
        var host = Host("PC-09", deployed: "2026-12-28 12:00:00", image: "Postes");
        Task(host, "2026-12-28 11:30:00", Report("PC-09", ComputerVerdict.Failed) with { Written = new DateTimeOffset(2026, 12, 28, 13, 30, 0, TimeSpan.Zero) });
        Task(host, "2026-12-28 12:20:00", Report("PC-09") with { Written = new DateTimeOffset(2026, 12, 28, 12, 20, 0, TimeSpan.Zero) });
        using var client = _server.Client();
        Assert.Equal(ComputerVerdict.Right, Assert.Single(await FogReportSource.ReadAsync(client)).Verdict);
    }

    /// <summary>Un ancien FOG, ou un jeton limité, n'a ni inventaire ni domaine : la liste s'en passe.</summary>
    [Fact]
    public async Task MissingClasses_DoNotHideSilentHosts()
    {
        Host("PC-08", deployed: "2026-12-28 12:00:00", image: "Postes");
        _server.Intercept = r => r.RequestUri!.AbsolutePath.EndsWith("/inventory", StringComparison.Ordinal) || r.RequestUri.AbsolutePath.EndsWith("/hostdirectory", StringComparison.Ordinal)
            ? FakeFogServer.Problem(HttpStatusCode.NotFound, "class.not_found", "Not found") : null;
        using var client = _server.Client();
        Assert.Equal("PC-08", Assert.Single(await FogReportSource.ReadAsync(client, new Preset { Name = "Postes" })).Name);
    }

    [Fact]
    public async Task Request_LaunchesTheSnapinOfTheImage()
    {
        var other = _server.Add("snapin", new JsonObject { ["name"] = "NTLike - Rapport - Serveurs" });
        _server.Add("snapinassociation", new JsonObject { ["hostID"] = 11, ["snapinID"] = _snapin });
        _server.Add("snapinassociation", new JsonObject { ["hostID"] = 12, ["snapinID"] = _snapin });
        _server.Add("snapinassociation", new JsonObject { ["hostID"] = 14, ["snapinID"] = _snapin });
        _server.Add("snapinassociation", new JsonObject { ["hostID"] = 15, ["snapinID"] = other });
        _server.Add("host", new JsonObject { ["name"] = "PC-01" }, 11);
        _server.Add("host", new JsonObject { ["name"] = "PC-02" }, 12);
        _server.Add("host", new JsonObject { ["name"] = "PC-04" }, 14);
        _server.Add("host", new JsonObject { ["name"] = "PC-05" }, 15);
        _server.Add("host", new JsonObject { ["name"] = "PC-06" }, 16);
        _server.Busy.Add(14);
        var bodies = new List<(string Route, string Body)>();
        _server.Intercept = r =>
        {
            if (r.Method != HttpMethod.Post)
            {
                return null;
            }

            var route = r.RequestUri!.AbsolutePath;
            bodies.Add((route[(route.LastIndexOf("/v1/", StringComparison.Ordinal) + 4)..], r.Content!.ReadAsStringAsync().Result));
            return route.Contains("/host/12/", StringComparison.Ordinal) ? FakeFogServer.Problem(HttpStatusCode.Conflict, "task.conflict", "Host is already a member of an active task") : FakeFogServer.Json("""{"tasks":[{"id":5}]}""", HttpStatusCode.Created);
        };
        using var client = _server.Client();

        var requests = await FogReportSource.RequestAsync(client,
        [
            ComputerReportEntry.Of(Report(preset: "Serveurs")) with { HostId = 11 },
            ComputerReportEntry.Of(Report("PC-02", preset: "Inconnu")) with { HostId = 12 },
            ComputerReportEntry.Of(Report("PC-03")),
            ComputerReportEntry.Of(Report("PC-04")) with { HostId = 14 },
            new ComputerReportEntry { Name = "PC-05", Verdict = ComputerVerdict.Missing, Image = "win11-postes", HostId = 15 },
            new ComputerReportEntry { Name = "PC-06", Verdict = ComputerVerdict.Missing, Image = "win11-postes", HostId = 16 },
        ]);

        // Sans hôte FOG, rien à demander ; une tâche en cours et un refus n'arrêtent pas les autres demandes. Muet, un ordinateur reçoit le
        // snapin que FOG lui donne ; sans lui, aucun : ce serait celui d'un autre preset.
        Assert.Equal([("PC-01", true), ("PC-02", false), ("PC-04", false), ("PC-05", true), ("PC-06", false)], requests.Select(r => (r.Host, r.Error is null)));
        Assert.Equal("Aucun snapin de rapport associé à cet hôte.", requests[4].Error);
        Assert.Equal(["host/11/task", "host/12/task", "host/15/task"], bodies.Select(b => b.Route));
        Assert.Contains($"\"deploySnapins\":{other}", bodies[2].Body.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains($"\"deploySnapins\":{other}", bodies[0].Body.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains($"\"deploySnapins\":{_snapin}", bodies[1].Body.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public void Snapin_IsMadeOnlyForFog_AndRunsTheScriptOfTheImage()
    {
        var preset = new Preset { Name = "Postes" };
        Assert.Empty(FogReportSnapin.For(preset));
        preset.PostSetup.Report.Enabled = true;
        Assert.Empty(FogReportSnapin.For(preset));
        preset.Deployment.Fog.Enabled = true;
        var snapin = Assert.Single(FogReportSnapin.For(preset));
        Assert.Equal("NTLike - Rapport - Postes", snapin.Name);

        var files = snapin.GeneratedFiles(null).ToDictionary(f => f.Name, f => Encoding.UTF8.GetString(f.Content));
        var wrapper = files.Single(f => f.Key.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)).Value;
        Assert.True(wrapper.All(char.IsAscii));
        Assert.Contains(@"Setup\NTLike\Report\Report.ps1", wrapper, StringComparison.Ordinal);
        Assert.Contains("-Trigger Snapin", wrapper, StringComparison.Ordinal);
        Assert.Equal('\uFEFF' + ComputerReportScript.Generate(preset), files["Report.ps1"]);
        Assert.Contains("1618=retry", snapin.ToUpload().ReturnCodes, StringComparison.Ordinal);

        preset.PostSetup.Report.SendToFog = false;
        Assert.Empty(FogReportSnapin.For(preset));
    }

    private int Host(string name, string? deployed, string image, string? agent = null) =>
        _server.Add("host", new JsonObject { ["name"] = name, ["imageID"] = 3, ["imagename"] = image, ["useAD"] = "0", ["deployed"] = deployed, ["agentCheckin"] = agent });

    private void Task(int host, string date, ComputerReport report) =>
        _server.Add("snapintask", new JsonObject { ["hostID"] = host, ["snapinID"] = _snapin, ["stateID"] = 4, ["checkin"] = date, ["complete"] = date, ["return"] = 0, ["details"] = Output(report).Trim() });
}
