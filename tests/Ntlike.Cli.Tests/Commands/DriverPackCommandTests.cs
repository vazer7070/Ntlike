using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Presets;

namespace Ntlike.Cli.Tests.Commands;

public sealed class DriverPackCommandTests : IDisposable
{
    private readonly CliTestHost _host = new() { Width = 220 };
    private readonly TemporaryDirectory _directory = new();

    // Les recherches présentent des tailles en Go. Pour un transfert, annoncer la taille du vrai ZIP de test.
    private static void ServePack(CliTestHost host, string name)
    {
        var archive = FakeDriverPackCatalog.Zip();
        host.Updates.Contents[name] = archive;
        var packs = host.DriverPacks.Packs;
        var index = packs.FindIndex(p => p.Address.EndsWith("/" + name, StringComparison.Ordinal));
        packs[index] = packs[index] with { Size = archive.LongLength };
    }

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void Search_ListsTheModels()
    {
        var result = Run("search", "latitude");
        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("Latitude 5450", result.Output);
        Assert.Contains("Latitude 5550", result.Output);
        Assert.Contains("15/09/2026", result.Output);
        Assert.Contains("0CB3", result.Output);
        Assert.DoesNotContain("EliteBook", result.Output);

        // Un catalogue en panne n'empêche pas les autres.
        Assert.Contains("catalogue HP non relu", result.Errors);

        Assert.Contains("aucun pack", Run("search", "introuvable").Errors);
        Assert.Contains("Windows PE 11", Run("search", "latitude 5450", "--os", "PE 11").Output);
        Assert.DoesNotContain("Lenovo", Run("search", "11", "--manufacturer", "dell inc.").Output);
    }

    [Fact]
    public void Search_Json_AndThisComputer()
    {
        _host.DriverPacks.Computer = new ComputerIdentity("LENOVO", "21ML0010FR", ["21ML0010FR"], "ThinkPad T14 Gen 5");
        using var document = JsonDocument.Parse(Run("search", "--this-computer", "--json", "--refresh").Output);
        var pack = Assert.Single(document.RootElement.GetProperty("packs").EnumerateArray());
        Assert.Equal(("Lenovo", "11 23H2", "2026-09-15", 2_912_000_000), (
            pack.GetProperty("manufacturer").GetString(), pack.GetProperty("osVersion").GetString(), pack.GetProperty("date").GetString(), pack.GetProperty("size").GetInt64()));
        Assert.Equal(2, document.RootElement.GetProperty("catalogs").GetArrayLength());
        Assert.Equal([DriverPackRead.Refresh], _host.DriverPacks.Reads);

        _host.DriverPacks.Computer = null;
        Assert.Equal(ExitCodes.InvalidArguments, Run("search", "--this-computer").ExitCode);
    }

    [Fact]
    public void Get_ExtractsTheDrivers()
    {
        ServePack(_host, "latitude-5450.zip");
        ServePack(_host, "t14-w11.zip");
        var result = Run("get", "Latitude 5450", "--os", "11 24H2", "-o", _directory.Path);
        Assert.Equal(ExitCodes.Success, result.ExitCode);
        var folder = result.Output.Trim();
        Assert.StartsWith(Path.Combine(_directory.Path, "Dell", "Latitude 5450"), folder);
        Assert.True(File.Exists(Path.Combine(folder, "network", "e1d.inf")));
        Assert.DoesNotContain("pas de pack", result.Errors);

        using var document = JsonDocument.Parse(Run("get", "21MM", "--os", "11 25H2", "-o", _directory.Path, "--json").Output);
        Assert.True(Directory.Exists(document.RootElement.GetProperty("path").GetString()));
        Assert.Contains("pas de pack Windows 11 25H2 : celui de Windows 11 23H2 est utilisé", Run("get", "21MM", "--os", "11 25H2", "-o", _directory.Path).Errors);
    }

    [Fact]
    public void Get_WinPE_OfAManufacturer()
    {
        ServePack(_host, "winpe11.zip");
        var result = Run("get", "--manufacturer", "Dell", "--os", "PE 11", "-o", _directory.Path);
        Assert.True(result.ExitCode == ExitCodes.Success, result.Errors);
        var folder = result.Output.Trim();
        Assert.True(File.Exists(Path.Combine(folder, "network", "e1d.inf")));
        Assert.Equal(folder, Run("get", "Latitude 5450", "--os", "PE 11", "-o", _directory.Path).Output.Trim());
    }

    [Fact]
    public void Get_Archive_AndAddress()
    {
        ServePack(_host, "latitude-5450.zip");
        _host.Updates.Contents["u7413.zip"] = FakeDriverPackCatalog.Zip();
        var file = Path.Combine(_directory.Path, "latitude-5450.zip");
        Assert.Equal(file, Run("get", "0CB1", "--archive", "-o", _directory.Path).Output.Trim());
        Assert.Equal(FakeDriverPackCatalog.Zip().Length, new FileInfo(file).Length);

        var free = Run("get", "https://pilotes.test/u7413.zip", "--manufacturer", "Fujitsu", "-o", _directory.Path);
        Assert.Equal(ExitCodes.Success, free.ExitCode);
        Assert.StartsWith(Path.Combine(_directory.Path, "Fujitsu", "u7413"), free.Output.Trim());
        Assert.Equal(ExitCodes.InvalidArguments, Run("get", "https://pilotes.test/outil.exe", "-o", _directory.Path).ExitCode);
    }

    [Fact]
    public void Get_Address_WithoutAVersion_AsksForTheFingerprint()
    {
        _host.Updates.Contents["u7413.zip"] = FakeDriverPackCatalog.Zip();
        _host.Updates.Cuts = true;
        _host.Services.AddSingleton(new FileDownloader(new HttpClient(_host.Updates, disposeHandler: false), new FileDownloaderOptions { RetryDelays = [TimeSpan.Zero, TimeSpan.Zero] }));

        var cut = Run("get", "https://pilotes.test/u7413.zip", "--manufacturer", "Fujitsu", "-o", _directory.Path);

        Assert.Equal(ExitCodes.RemoteServiceFailed, cut.ExitCode);
        Assert.Contains("Ajoutez --sha256 <EMPREINTE>.", cut.Errors);
    }

    [Fact]
    public void Get_Archive_RefusesTheWrongSizeAndPreservesTheExistingFile()
    {
        var file = _directory.File("latitude-5450.zip");
        File.WriteAllText(file, "archive précédente");
        _host.Updates.Contents["latitude-5450.zip"] = FakeDriverPackCatalog.Zip();

        var result = Run("get", "0CB1", "--archive", "-o", _directory.Path);

        Assert.Equal(ExitCodes.RemoteServiceFailed, result.ExitCode);
        Assert.Contains("au lieu de", result.Errors);
        Assert.Equal("archive précédente", File.ReadAllText(file));
    }

    [Fact]
    public void Get_AsksWhichModel_AndSaysWhatIsMissing()
    {
        var several = Run("get", "Latitude", "-o", _directory.Path);
        Assert.Equal(ExitCodes.InvalidArguments, several.ExitCode);
        Assert.Contains("Latitude 5550", several.Errors);
        Assert.Empty(_host.Updates.Downloads);

        Assert.Contains("Aucun pack pour « Absent 9000 »", Run("get", "Absent 9000", "-o", _directory.Path).Errors);
        Assert.Contains("Aucun pack Windows PE 11", Run("get", "EliteBook 840", "--os", "PE 11", "-o", _directory.Path).Errors);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Contains("--archive", Run("get", "EliteBook 840", "-o", _directory.Path).Errors);
        }

        _host.DriverPacks.Failure = "downloads.dell.com ne répond pas.";
        var offline = Run("get", "Latitude 5450", "-o", _directory.Path);
        Assert.Equal(ExitCodes.RemoteServiceFailed, offline.ExitCode);
        Assert.Contains("downloads.dell.com ne répond pas.", offline.Errors);
    }

    [Fact]
    public void Build_DownloadsThePacks_PlanOnlyNamesThem()
    {
        const string wim = @"D:\Images\install.wim";
        using var host = CliTestHost.Windows();
        host.Dism.Images = [TestPresets.Edition()];
        host.Files.Add(wim);
        host.Runner.Handler = _ => FakeProcessRunner.Ok();
        ServePack(host, "latitude-5450.zip");
        var preset = TestPresets.Simple();
        preset.Drivers.Packs.Add(new DriverPackReference { Manufacturer = "Dell", Model = "Latitude 5450" });
        var path = _directory.File("preset.ntlike.json");
        File.WriteAllText(path, PresetSerializer.Save(preset));
        string[] source = [path, "--source", wim, "--index", "6", "--workspace", _directory.Path];

        host.Width = 220;
        var plan = host.Run(["plan", .. source, "--commands"]);
        Assert.Equal(ExitCodes.Success, plan.ExitCode);
        Assert.Contains("NTL-DRV-028", plan.Output);
        Assert.Contains("Latitude 5450", plan.Output);
        Assert.Empty(host.Updates.Downloads);

        host.Width = null;
        var built = host.Run(["build", .. source, "--log", _directory.File("build.log"), "--yes"]);
        Assert.Equal(ExitCodes.Success, built.ExitCode);
        Assert.Equal(["latitude-5450.zip"], host.Updates.Downloads);
        Assert.Contains(host.Runner.Requests, r => r.Arguments.Contains("/Add-Driver", StringComparison.Ordinal) && r.Arguments.Contains("Latitude 5450", StringComparison.Ordinal));
        Assert.Empty(PresetSerializer.LoadFile(path).Preset.Drivers.Sources);

        // Injoignable, avec un pack déjà extrait : la construction passe. Sans lui, elle est refusée.
        host.DriverPacks.Failure = "downloads.dell.com ne répond pas.";
        Assert.Equal(ExitCodes.Success, host.Run(["build", .. source, "--log", _directory.File("build.log"), "--yes"]).ExitCode);
        Directory.Delete(Path.Combine(_directory.Path, "Drivers"), recursive: true);
        var refused = host.Run(["build", .. source, "--log", _directory.File("build.log"), "--yes"]);
        Assert.Equal(ExitCodes.ValidationFailed, refused.ExitCode);
        Assert.Contains("NTL-DRV-025", refused.Output);
    }

    [Theory]
    [InlineData("search")]
    [InlineData("search", "x", "--this-computer")]
    [InlineData("search", "x", "--os", "Linux")]
    [InlineData("get", "x")]
    [InlineData("get", "-o", "x")]
    [InlineData("get", "x", "-o", "x", "--sha256", "abc")]
    public void BadArguments_AreRefused(params string[] arguments) => Assert.Equal(ExitCodes.InvalidArguments, Run(arguments).ExitCode);

    private CliResult Run(params string[] arguments) => _host.Run(["drivers", "packs", .. arguments]);
}
