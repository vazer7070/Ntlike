using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Execution;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Platform;
using static Ntlike.Core.Tests.Drivers.Hardware.HardwareSamples;

namespace Ntlike.Core.Tests.Drivers.Hardware;

public class HardwareCollectorTests
{
    [Fact]
    public async Task Script_IsRunThenRead_AndNothingStays()
    {
        string? folder = null;
        var runner = new FakeProcessRunner().OnAsync(_ => true, (request, _, _) =>
        {
            var quoted = request.Arguments.Split('"');
            folder = Path.GetDirectoryName(quoted[1]);
            Assert.StartsWith("-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"", request.Arguments, StringComparison.Ordinal);
            Assert.Equal([0xEF, 0xBB, 0xBF], File.ReadAllBytes(quoted[1])[..3]);
            File.WriteAllText(quoted[3], new HardwareList { Computers = [Computer(Network)] }.ToJson());
            return Task.FromResult(FakeProcessRunner.Ok());
        });

        var computer = await new HardwareCollector(runner).ReadAsync();

        Assert.Equal(("Latitude 5450", 1), (computer.Model, computer.Devices.Count));
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task Failure_SaysWhy()
    {
        var runner = new FakeProcessRunner { Default = _ => FakeProcessRunner.Exit(1, error: "Accès refusé.\r\nau caractère 3") };
        Assert.Equal("Accès refusé.", (await Assert.ThrowsAsync<InvalidOperationException>(() => new HardwareCollector(runner).ReadAsync())).Message);
        runner.Default = _ => FakeProcessRunner.Exit(5);
        Assert.Equal("Relevé du matériel impossible (code 5).", (await Assert.ThrowsAsync<InvalidOperationException>(() => new HardwareCollector(runner).ReadAsync())).Message);
    }

    [Theory]
    [InlineData("""{"format":"ntlike-materiel","version":1,"computers":[{"build":"hier"}]}""", "Relevé du matériel illisible : Valeur inattendue : computers[0].build")]
    [InlineData("rien", "Relevé du matériel illisible : Format non reconnu.")]
    public async Task UnreadableList_SaysWhy(string content, string message)
    {
        var runner = new FakeProcessRunner().OnAsync(_ => true, (request, _, _) =>
        {
            File.WriteAllText(request.Arguments.Split('"')[3], content);
            return Task.FromResult(FakeProcessRunner.Ok());
        });

        Assert.Equal(message, (await Assert.ThrowsAsync<InvalidOperationException>(() => new HardwareCollector(runner).ReadAsync())).Message);
    }

    /// <summary>Le vrai script, sous le vrai Windows PowerShell 5.1, sur l'ordinateur qui joue les essais : lecture seule.</summary>
    [WindowsFact]
    public async Task This_computer_is_read()
    {
        var computer = await new HardwareCollector(new ProcessRunner()).ReadAsync();

        Assert.Equal((Environment.MachineName, HardwareOrigin.Windows, Environment.OSVersion.Version.Build), (computer.Name, computer.Origin, computer.Build));
        Assert.NotEmpty(computer.Devices);
        Assert.All(computer.Devices, d => Assert.NotEmpty(d.AllIds));
        Assert.Contains(computer.Devices, d => d.DriverInf is not null && d.DriverDate is not null);
        Assert.NotEmpty(computer.Disks);
    }
}
