using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Commands.Deploy;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Dism;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;

namespace Ntlike.Cli.Tests.Commands;

/// <summary>Matériel, couverture, export, signature et packs du disque.</summary>
public sealed class DriverCommandTests : IDisposable
{
    private const string NetworkId = @"PCI\VEN_8086&DEV_15FB";
    private readonly CliTestHost _host = CliTestHost.Windows();
    private readonly TemporaryDirectory _directory = new();

    public DriverCommandTests() => _host.Width = 250;

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    private static string Inf(string id, string driverClass = "Net") => $"""
        [Version]
        Signature = "$Windows NT$"
        Class = {driverClass}
        Provider = "Contoso"
        DriverVer = 01/02/2024,1.2.3.4
        [Manufacturer]
        "Contoso" = Models, NTamd64
        [Models.NTamd64]
        "Appareil" = Install, {id}
        """;

    private static HardwareComputer Computer(string model = "Latitude 5450", params string[] ids) => new()
    {
        Name = "PC-1",
        Manufacturer = "Dell Inc.",
        Model = model,
        SerialNumber = "SN-" + model,
        Architecture = ImageArchitecture.Amd64,
        Devices = [.. ids.Select(i => new HardwareDevice { Name = "Appareil " + i[^4..], Class = "Net", HardwareIds = [i], Problem = 28 })],
        Disks = [new HardwareDisk { Number = 0, Model = "PC801 NVMe", SizeBytes = 512_000_000_000, Bus = "NVMe" }],
    };

    private string Hardware(params HardwareComputer[] computers)
    {
        var path = _directory.File("parc.materiel.json");
        File.WriteAllText(path, new HardwareList { Computers = computers }.ToJson());
        return path;
    }

    private string Drivers(string id = NetworkId)
    {
        var folder = _directory.File("pilotes");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "net.inf"), Inf(id));
        return folder;
    }

    private string Preset(Action<Preset> configure)
    {
        var preset = new Preset { Name = "Essai" };
        configure(preset);
        var path = _directory.File("poste.ntlike.json");
        File.WriteAllText(path, PresetSerializer.Save(preset));
        return path;
    }

    // ----- Matériel -----

    [Fact]
    public void HardwareExport_WritesTheList_OrPrintsIt()
    {
        _host.Services.AddSingleton<IHardwareCollector>(new Collector(Computer(ids: NetworkId)));
        var path = _directory.File("poste.materiel.json");

        var written = _host.Run("drivers", "hardware", "export", "-o", path);
        var printed = _host.Run("drivers", "hardware", "export", "--json");

        Assert.Equal((ExitCodes.Success, path), (written.ExitCode, written.Output.Trim()));
        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n").Trim(), printed.Output.ReplaceLineEndings("\n").Trim());
        using var other = new CliTestHost();
        Assert.Equal(ExitCodes.WindowsRequired, other.Run("drivers", "hardware", "export").ExitCode);
    }

    [Fact]
    public void HardwareScript_IsWrittenOnce()
    {
        var path = _directory.File("releve.ps1");
        Assert.Equal(ExitCodes.Success, _host.Run("drivers", "hardware", "script", "-o", path).ExitCode);
        Assert.Contains("Get-NtlikeDevice", File.ReadAllText(path));
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("drivers", "hardware", "script", "-o", path).ExitCode);
    }

    [Fact]
    public void HardwareImport_ThenShow()
    {
        var list = Hardware(Computer(ids: [NetworkId]));
        var output = _directory.File("tout.materiel.json");
        Assert.Equal(ExitCodes.Success, _host.Run("drivers", "hardware", "import", list, "-o", output).ExitCode);
        var preset = Preset(p =>
        {
            p.Unattend.Enabled = true;
            p.Unattend.DiskLayout = DiskLayoutKind.UefiGpt;
        });

        var shown = _host.Run("drivers", "hardware", "show", output, "--missing", "--preset", preset);

        Assert.True(shown.ExitCode == ExitCodes.Success, shown.All);
        Assert.All(["Dell Latitude 5450", "PC801 NVMe", "Fichier de réponses : disque 0, ", "code 28", NetworkId], t => Assert.Contains(t, shown.Output));
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("drivers", "hardware", "show", Drivers()).ExitCode);
    }

    // ----- Couverture -----

    [Fact]
    public void Coverage_ComparesTheFolders()
    {
        var list = Hardware(Computer(ids: [NetworkId]), Computer("OptiPlex 7010", @"PCI\VEN_10EC&DEV_8168"));

        var text = _host.Run("drivers", "coverage", "--hardware", list, "--drivers", Drivers(), "--build", "26100");
        var json = _host.Run("drivers", "coverage", "--hardware", list, "--drivers", Drivers(), "--image", "install", "--json");

        // Un pilote sans signature est refusé par DISM : il ne couvre rien.
        Assert.True(text.ExitCode == ExitCodes.Success, text.All);
        Assert.Contains("net.inf (signature refusée)", text.Output);
        Assert.Contains("--mounted", text.Errors);
        using var document = JsonDocument.Parse(json.Output);
        var device = document.RootElement[0].GetProperty("images")[0].GetProperty("devices")[0];
        Assert.Equal("unknown", device.GetProperty("state").GetString());
        var refused = device.GetProperty("refused")[0];
        Assert.Equal(("net.inf", "none"), (refused.GetProperty("infName").GetString(), refused.GetProperty("signature").GetString()));
    }

    [Fact]
    public void Coverage_NamesARefusedDriver_OnlyForTheImagesThatReceiveIt()
    {
        Hardware(Computer(ids: [NetworkId]));
        Drivers();
        var preset = Preset(p =>
        {
            p.Drivers.Hardware.Add("parc.materiel.json");
            p.Drivers.Sources.Add(new DriverSource { Path = "pilotes" });
        });

        var result = _host.Run("drivers", "coverage", preset);

        Assert.True(result.ExitCode is ExitCodes.Success or ExitCodes.ChecksFailed, result.All);
        var rows = result.Output.Split('\n').Where(l => l.Contains(NetworkId, StringComparison.Ordinal)).ToList();
        Assert.Equal(2, rows.Count);
        var refused = Assert.Single(rows, l => l.Contains("signature refusée", StringComparison.Ordinal));
        Assert.Contains("Windows installé", refused);
        Assert.DoesNotContain("boot.wim", refused);
        Assert.Contains("boot.wim", Assert.Single(rows, l => l != refused));
    }

    [Fact]
    public void Coverage_OfAPreset_UsesItsSourcesAndHardware()
    {
        Hardware(Computer(ids: [NetworkId]));
        Drivers();
        var preset = Preset(p =>
        {
            p.Drivers.ForceUnsigned = true;
            p.Drivers.Hardware.Add("parc.materiel.json");
            p.Drivers.Sources.Add(new DriverSource { Path = "pilotes" });
        });

        var result = _host.Run("drivers", "coverage", preset, "--image", "install", "--covered");

        Assert.True(result.ExitCode == ExitCodes.Success, result.All);
        Assert.Contains("Complet", result.Output);
        Assert.Contains("Pilote ajouté", result.Output);
        Assert.Contains("net.inf 1.2.3.4", result.Output);
    }

    [Fact]
    public void Coverage_CountsTheFolderThatFogCopies_AndLeavesArmComputersAside()
    {
        Drivers();
        var list = Hardware(Computer(ids: [NetworkId]), Computer("Surface Pro 11", NetworkId) with { SerialNumber = "S1234", Architecture = ImageArchitecture.Arm64 });
        var preset = Preset(p =>
        {
            p.Deployment.Fog.Enabled = true;
            p.Deployment.Fog.ModelDrivers.Enabled = true;
            p.Deployment.Fog.ModelDrivers.Models.Add(new FogModelDrivers { Model = "Latitude 5450", Path = "pilotes" });
        });

        var result = _host.Run("drivers", "coverage", preset, "--hardware", list, "--image", "install", "--architecture", "x64", "--json");

        Assert.True(result.ExitCode == ExitCodes.Success, result.All);
        using var document = JsonDocument.Parse(result.Output);
        Assert.Equal(1, document.RootElement.GetArrayLength());

        // pnputil refuse ce pilote sans signature.
        Assert.Equal("net.inf", document.RootElement[0].GetProperty("images")[0].GetProperty("devices")[0].GetProperty("refused")[0].GetProperty("infName").GetString());
        Assert.Equal(ExitCodes.Success, _host.Run("drivers", "coverage", "--hardware", Hardware(Computer(ids: [NetworkId]) with { Architecture = ImageArchitecture.Arm64 }), "--architecture", "x64").ExitCode);
    }

    [Theory]
    [InlineData("drivers", "coverage")]
    [InlineData("drivers", "coverage", "--hardware", "absent.json")]
    [InlineData("drivers", "coverage", "--hardware", "x", "--image", "autre")]
    [InlineData("drivers", "coverage", "--hardware", "x", "--built")]
    [InlineData("drivers", "export")]
    [InlineData("drivers", "export", "x.wim", "-o", "y", "--used")]
    [InlineData("drivers", "packs", "prune")]
    [InlineData("drivers", "signature", "absent")]
    public void InvalidUse_IsRefused(params string[] arguments) => Assert.Equal(ExitCodes.InvalidArguments, _host.Run(arguments).ExitCode);

    [Fact]
    public void Signature_FailsOnAnUnsignedDriver()
    {
        var result = _host.Run("drivers", "signature", Drivers());
        Assert.Equal(ExitCodes.ChecksFailed, result.ExitCode);
        Assert.Contains("Aucune", result.Output);
        Assert.Contains("aucun catalogue déclaré", result.Output);
    }

    // ----- Export -----

    private void ExportsDrivers() => _host.Dism.OnRun = arguments =>
    {
        var target = arguments.Split("/Destination:")[1].Trim('"');
        foreach (var (name, id) in new[] { ("net", NetworkId), ("autre", @"PCI\VEN_1234&DEV_0001") })
        {
            var folder = Directory.CreateDirectory(Path.Combine(target, name + ".inf_amd64_1")).FullName;
            File.WriteAllText(Path.Combine(folder, name + ".inf"), Inf(id));
        }
    };

    [Fact]
    public void Export_KeepsWhatThisComputerUses()
    {
        ExportsDrivers();
        _host.Services.AddSingleton<IHardwareCollector>(new Collector(Computer(ids: NetworkId)));
        var folder = _directory.File("export");

        var result = _host.Run("drivers", "export", "-o", folder, "--used", "--json");

        Assert.True(result.ExitCode == ExitCodes.Success, result.All);
        using var document = JsonDocument.Parse(result.Output);
        Assert.Equal((1, 1), (document.RootElement.GetProperty("drivers").GetArrayLength(), document.RootElement.GetProperty("leftOut").GetInt32()));
        Assert.True(File.Exists(Path.Combine(folder, "Net", "net.inf_amd64_1", "net.inf")));
    }

    [Fact]
    public void Export_OfAFile_MountsItReadOnly_AndAlwaysUnmounts()
    {
        ExportsDrivers();
        var image = _directory.File("reference.vhdx");
        File.WriteAllText(image, "x");
        Assert.Equal(ExitCodes.Success, _host.Run("drivers", "export", image, "-o", _directory.File("export")).ExitCode);
        Assert.Equal(["Mount", "Run", "Unmount"], _host.Dism.Calls.Select(c => c.Split(' ')[0]));
        Assert.Contains("(lecture seule)", _host.Dism.Calls[0]);
        Assert.EndsWith("discard", _host.Dism.Calls[2]);

        _host.Dism.Calls.Clear();
        _host.Dism.OnRun = _ => throw new DismException("refus", 5, null, string.Empty);
        Assert.NotEqual(ExitCodes.Success, _host.Run("drivers", "export", image, "-o", _directory.File("export")).ExitCode);
        Assert.StartsWith("Unmount", _host.Dism.Calls[^1]);
    }

    // ----- Packs du disque -----

    private string Shelf(params (string Model, DateOnly Date)[] packs)
    {
        var root = _directory.File("packs");
        foreach (var (model, date) in packs)
        {
            var folder = Path.Combine(root, "Dell", model, "Windows 11 " + date.Year);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "net.inf"), Inf(NetworkId));
            var pack = new DriverPack { Manufacturer = "Dell", Model = model, Os = DriverPackOs.Parse("11"), Date = date, Address = $"https://exemple.fr/{model}-{date.Year}.exe" };
            File.WriteAllText(folder + ".json", JsonSerializer.Serialize(new { pack, folder = $"Dell/{model}/Windows 11 {date.Year}" }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        }

        return root;
    }

    [Fact]
    public void Packs_AreListedDeletedAndPruned()
    {
        var root = Shelf(("Latitude 5450", new DateOnly(2025, 1, 1)), ("Latitude 5450", new DateOnly(2026, 1, 1)), ("OptiPlex 7010", new DateOnly(2026, 1, 1)));

        var list = _host.Run("drivers", "packs", "list", "--packs-dir", root);
        Assert.True(list.ExitCode == ExitCodes.Success, list.All);
        Assert.Contains("remplacée", list.Output);
        Assert.Contains("3 packs", list.Output);

        var pruned = _host.Run("drivers", "packs", "prune", "--packs-dir", root, "--old-revisions", "--yes");
        Assert.True(pruned.ExitCode == ExitCodes.Success, pruned.All);
        Assert.Contains("1 pack supprimé", pruned.Output);

        var preset = Preset(p => p.Drivers.Packs.Add(new DriverPackReference { Manufacturer = "Dell", Model = "Latitude 5450" }));
        using var unused = JsonDocument.Parse(_host.Run("drivers", "packs", "prune", "--packs-dir", root, "--not-in", preset, "--yes", "--json").Output);
        Assert.Equal("OptiPlex 7010", Assert.Single(unused.RootElement.EnumerateArray()).GetProperty("packs")[0].GetProperty("model").GetString());

        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("drivers", "packs", "delete", "OptiPlex 7010", "--packs-dir", root, "--yes").ExitCode);
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("drivers", "packs", "delete", "Latitude 5450", "--packs-dir", root).ExitCode);
        Assert.Equal(ExitCodes.Success, _host.Run("drivers", "packs", "delete", "Latitude 5450", "--packs-dir", root, "--yes").ExitCode);
        Assert.Contains("0 pack,", _host.Run("drivers", "packs", "list", "--packs-dir", root).Output);
    }

    // ----- FOG -----

    [Fact]
    public void FogModels_ListsWhatTheFleetMisses()
    {
        using var server = new FakeFogServer();
        _host.Services.AddSingleton<IFogClientFactory>(server);
        _host.Host.Variables["FOG_JETON"] = TestPresets.FogToken;
        server.On("GET host", """{"data":[{"id":1,"name":"PC-1"},{"id":2,"name":"PC-2"},{"id":3,"name":"PC-3"}]}""")
            .On("GET inventory", """{"data":[{"id":1,"hostID":1,"sysman":"Dell Inc.","sysproduct":"Latitude 5450"},{"id":2,"hostID":"2","sysman":"Dell Inc.","sysproduct":"OptiPlex 7010"}]}""");
        Drivers();
        var preset = Preset(p => p.Deployment.Fog.ModelDrivers.Models.Add(new FogModelDrivers { Model = "Latitude 5450", Path = "pilotes" }));

        var result = _host.Run("fog", "models", preset, "--server", FakeFogServer.Url, "--token-env", "FOG_JETON");
        using var json = JsonDocument.Parse(_host.Run("fog", "models", preset, "--server", FakeFogServer.Url, "--token-env", "FOG_JETON", "--json").Output);

        Assert.True(result.ExitCode == ExitCodes.ChecksFailed, result.All);
        Assert.Contains("Aucun dossier de pilotes", result.Output);
        Assert.Contains("Matériel non importé", result.Output);
        Assert.Contains("1 poste sans inventaire", result.Errors);
        Assert.Equal(["noEntry", "notChecked"], json.RootElement.EnumerateArray().Select(m => m.GetProperty("state").GetString()!));
    }

    private sealed class Collector(HardwareComputer computer) : IHardwareCollector
    {
        public Task<HardwareComputer> ReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(computer);
    }
}
