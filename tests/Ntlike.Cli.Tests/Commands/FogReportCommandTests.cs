using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Commands.Deploy;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.SecureBoot;
using static Ntlike.Tests.Shared.ComputerReportSamples;

namespace Ntlike.Cli.Tests.Commands;

/// <summary>Rapports des ordinateurs déployés, lus dans FOG ou dans un dossier.</summary>
public sealed class FogReportCommandTests : IDisposable
{
    private readonly CliTestHost _host = new();
    private readonly TemporaryDirectory _directory = new();
    private readonly FakeFogServer _server = new();

    public FogReportCommandTests()
    {
        _host.Services.AddSingleton<IFogClientFactory>(_server);
        var failed = Report("PC-02", ComputerVerdict.Failed) with { Reasons = ["7-Zip : échec"], Software = [new() { Name = "7-Zip", State = ReportedSoftwareState.Failed }] };
        _server
            .On("GET snapin", List(new JsonObject { ["id"] = 4, ["name"] = "NTLike - Rapport - Postes" }))
            .On("GET snapintask", List(Task(1, Report()), Task(2, failed)))
            .On("GET snapinassociation", List(new JsonObject { ["id"] = 1, ["hostID"] = 3, ["snapinID"] = 4 }))
            .On("GET host", List(HostRow(1, "PC-01"), HostRow(2, "PC-02"), HostRow(3, "PC-03")))
            .On("GET host/1", HostRow(1, "PC-01").ToJsonString())
            .On("GET host/2", HostRow(2, "PC-02").ToJsonString())
            .On("GET host/3", HostRow(3, "PC-03").ToJsonString())
            .On("GET inventory", List())
            .On("GET hostdirectory", List());
    }

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
        _server.Dispose();
    }

    [Fact]
    public void List_ShowsEveryComputer_AndFailsWhenOneIsNotRight()
    {
        var result = Run("list");
        Assert.Equal(ExitCodes.ChecksFailed, result.ExitCode);
        Assert.Contains("PC-01", result.Output);
        Assert.Contains("PC-02 : 7-Zip : échec", result.Output);
        Assert.Contains("PC-03 : Aucun rapport depuis le déploiement du ", result.Output);

        var problems = Run("list", "--problems");
        Assert.DoesNotContain("PC-01", problems.Output);

        using var json = JsonDocument.Parse(Run("list", "--json").Output);
        Assert.Equal(["right", "failed", "missing"], json.RootElement.EnumerateArray().Select(c => c.GetProperty("verdict").GetString()));
        Assert.All(_server.Requests, r => Assert.Equal("GET", r.Method));
    }

    [Fact]
    public void Show_GivesTheDetails_ByNameOrSerial()
    {
        var right = Run("show", "PC-01");
        Assert.Equal(ExitCodes.Success, right.ExitCode);
        Assert.Contains("21CBCTO1WW", right.Output);
        Assert.Equal(ExitCodes.ChecksFailed, Run("show", "pfpc-02").ExitCode);

        var unknown = Run("show", "PC-99");
        Assert.Equal(ExitCodes.InvalidArguments, unknown.ExitCode);
        Assert.Contains("PC-99", unknown.Errors);
    }

    [Fact]
    public void Export_WritesTheFormatOfTheExtension()
    {
        string File(string name) => Path.Combine(_directory.Path, name);
        Assert.Equal(ExitCodes.Success, Run("export", File("postes.csv")).ExitCode);
        Assert.Contains("PC-03", System.IO.File.ReadAllText(File("postes.csv")));
        Assert.Equal(0xEF, System.IO.File.ReadAllBytes(File("postes.csv"))[0]);
        Run("export", File("postes.html"), "--problems");
        Assert.DoesNotContain("PC-01", System.IO.File.ReadAllText(File("postes.html")));
        Run("export", File("pc.html"), "--computer", "PC-02");
        Assert.Contains("7-Zip", System.IO.File.ReadAllText(File("pc.html")));
        Run("export", File("postes.json"));
        Assert.Equal(3, JsonNode.Parse(System.IO.File.ReadAllText(File("postes.json")))!.AsArray().Count);
        Assert.Equal(ExitCodes.InvalidArguments, Run("export", File("postes.txt")).ExitCode);
    }

    [Fact]
    public void Request_AsksTheComputersThatAreNotRight()
    {
        _server.On("GET task/current", List()).On("POST host/2/task", """{"tasks":[{"id":8}]}""", HttpStatusCode.Created).Fails("POST host/3/task", HttpStatusCode.Conflict, "task.conflict", "déjà");
        var result = Run("request");
        Assert.Equal(ExitCodes.RemoteServiceFailed, result.ExitCode);
        Assert.Contains("PC-02 : demandé", result.Output);
        Assert.Contains("PC-03 : ", result.Errors);
        Assert.Equal(["POST host/2/task", "POST host/3/task"], _server.Calls.Where(c => c.StartsWith("POST", StringComparison.Ordinal)));

        // Seulement ceux dont le rapport attend une étape : aucun d'abord, puis PC-01.
        _server.On("GET snapintask", List(Task(1, Report() with { Verdict = ComputerVerdict.Review, Waiting = ["Première session attendue"] }), Task(2, Report("PC-02", ComputerVerdict.Failed))))
            .On("POST host/1/task", """{"tasks":[{"id":9}]}""", HttpStatusCode.Created);
        Assert.Contains("Aucun ordinateur à interroger.", Run("request", "--waiting").Output);
        var waiting = Run("request", "--waiting");
        Assert.Equal(ExitCodes.Success, waiting.ExitCode);
        Assert.Contains("PC-01 : demandé", waiting.Output);
        Assert.DoesNotContain("PC-02", waiting.Output);
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("fog", "report", "request", "--folder", _directory.Path).ExitCode);
    }

    [Fact]
    public void Folder_IsReadWithoutServer()
    {
        File.WriteAllText(Path.Combine(_directory.Path, "PC-01.json"), Report().ToJson());
        var right = _host.Run("fog", "report", "list", "--folder", _directory.Path);
        Assert.Equal(ExitCodes.Success, right.ExitCode);
        Assert.Contains("PC-01", right.Output);

        File.WriteAllText(Path.Combine(_directory.Path, "note.json"), "{}");
        Assert.Contains("note.json", _host.Run("fog", "report", "list", "--folder", _directory.Path).Errors);
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("fog", "report", "list", "--folder", Path.Combine(_directory.Path, "absent")).ExitCode);
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("fog", "report", "list", "--folder", _directory.Path, "--only-preset").ExitCode);
        Assert.Empty(_server.Requests);

        // Un nouveau matériel sous le nom d'un ancien : les deux sont dans la page.
        File.WriteAllText(Path.Combine(_directory.Path, "PC-01-NEUF01.json"), (Report(verdict: ComputerVerdict.Failed) with { Key = "neuf", Reasons = ["VLC : échec"] }).ToJson());
        var page = Path.Combine(_directory.Path, "pc.html");
        Assert.Contains("2 ordinateurs", _host.Run("fog", "report", "export", page, "--computer", "PC-01", "--folder", _directory.Path).Output);
        Assert.Contains("VLC : échec", File.ReadAllText(page));
        Assert.Contains("Conforme", File.ReadAllText(page));
    }

    [Fact]
    public void List_SaysWhichModelsRefuseTheLoaders()
    {
        var old = new ComputerSecureBoot { Enabled = true, Read = true, Trusted = [new() { Name = "Microsoft Windows Production PCA 2011", Id = "E8E95F0733A55E8B" }] };
        File.WriteAllText(Path.Combine(_directory.Path, "PC-01.json"), (Report() with { SecureBoot = old }).ToJson());

        Assert.Contains("Secure Boot : 1 modèle sur 1 ne fait confiance qu'à 2011", _host.Run("fog", "report", "list", "--folder", _directory.Path).Output, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(_host.Run("fog", "report", "list", "--folder", _directory.Path, "--json").Output);
        Assert.Equal("actif, 2011 seul", json.RootElement[0].GetProperty("secureBoot").GetString());
    }

    private CliResult Run(string command, params string[] arguments)
    {
        _host.Width = 240;
        _host.Host.Variables["FOG_JETON"] = "jeton";
        return _host.Run(["fog", "report", command, .. arguments, "--server", FakeFogServer.Url, "--token-env", "FOG_JETON"]);
    }

    private static JsonObject HostRow(int id, string name) => new() { ["id"] = id, ["name"] = name, ["imageID"] = 0, ["useAD"] = "0", ["deployed"] = "2026-12-28 08:00:00" };

    private static JsonObject Task(int host, ComputerReport report) => new() { ["id"] = host, ["hostID"] = host, ["snapinID"] = 4, ["stateID"] = 4, ["complete"] = "2026-12-28 10:00:00", ["details"] = Output(report) };

    private static string List(params JsonNode[] rows) => new JsonObject { ["data"] = new JsonArray(rows) }.ToJsonString();
}
