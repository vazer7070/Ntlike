using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Tests.Execution;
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
}
