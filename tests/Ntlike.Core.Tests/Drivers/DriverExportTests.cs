using Ntlike.Core.Dism;
using Ntlike.Core.Drivers;
using Ntlike.Core.Imaging;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Inventory;
using static Ntlike.Core.Tests.Drivers.Hardware.HardwareSamples;

namespace Ntlike.Core.Tests.Drivers;

public sealed class DriverExportTests : IDisposable
{
    private readonly TemporaryFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static string At(string root, params string[] parts) => Path.Combine([root, .. parts]);

    private FakeDismService Dism(params (string Package, string Inf)[] drivers)
    {
        var dism = new FakeDismService();
        dism.Run = arguments =>
        {
            Assert.StartsWith("/Online /Export-Driver", arguments, StringComparison.OrdinalIgnoreCase);
            var target = arguments.Split("/Destination:")[1].Trim('"');
            foreach (var (package, inf) in drivers)
            {
                Directory.CreateDirectory(At(target, package));
                File.WriteAllText(At(target, package, package[..package.IndexOf('_')]), inf);
                File.WriteAllText(At(target, package, "pilote.sys"), "x");
            }

            return new DismRunResult(0, string.Empty);
        };
        return dism;
    }

    [Fact]
    public async Task Drivers_AreSortedByClass()
    {
        var target = At(_folder.Path, "Export");
        var result = await DriverExport.RunAsync(
            Dism(("net.inf_amd64_1", Inf([@"PCI\VEN_8086&DEV_15FB"])), ("son.inf_amd64_2", Inf([@"HDAUDIO\FUNC_01&VEN_10EC"], driverClass: "MEDIA"))), DismImageRef.Online, target);

        Assert.True(File.Exists(At(target, "Net", "net.inf_amd64_1", "pilote.sys")));
        Assert.True(File.Exists(At(target, "MEDIA", "son.inf_amd64_2", "son.inf")));
        Assert.Equal(["MEDIA", "Net"], Directory.GetFileSystemEntries(target).Select(Path.GetFileName).Order());
        Assert.Equal(2, result.Drivers.Count);
        Assert.All(result.Drivers, d => Assert.True(File.Exists(d.Path)));
        Assert.Empty(result.LeftOut);
    }

    [Fact]
    public async Task OnlyUsedDrivers_AreKept_AndAnotherExportCompletes()
    {
        var target = At(_folder.Path, "Export");
        var dism = Dism(("net.inf_amd64_1", Inf([@"PCI\VEN_8086&DEV_15FB"])), ("usb.inf_amd64_3", Inf([@"USB\VID_1234&PID_0001"], driverClass: "USB")));
        var result = await DriverExport.RunAsync(dism, DismImageRef.Online, target, Computer(Network));

        Assert.Equal(["net.inf"], result.Drivers.Select(d => d.FileName));
        Assert.Equal(["usb.inf"], result.LeftOut.Select(d => d.FileName));
        Assert.Equal(["Net"], Directory.GetFileSystemEntries(target).Select(Path.GetFileName));

        await DriverExport.RunAsync(dism, DismImageRef.Online, target);
        Assert.Equal(["Net", "USB"], Directory.GetFileSystemEntries(target).Select(Path.GetFileName).Order());
        Assert.Single(Directory.GetDirectories(At(target, "Net")));
    }

    /// <summary>Le relevé ne dit pas si l'ordinateur est un serveur, dont les pilotes peuvent n'avoir que des sections <c>NTamd64.10.0.3</c>.</summary>
    [Fact]
    public async Task ADriverForServersOnly_IsUsedToo()
    {
        var target = At(_folder.Path, "Export");
        var dism = Dism(
            ("serveur.inf_amd64_1", Inf([@"PCI\VEN_8086&DEV_15FB"], decoration: "NTamd64.10.0.3")),
            ("poste.inf_amd64_2", Inf([@"PCI\VEN_8086&DEV_15FB"], decoration: "NTamd64.10.0.1")),
            ("autre.inf_amd64_3", Inf([@"PCI\VEN_1234&DEV_0001"], decoration: "NTamd64.10.0.3")));

        var result = await DriverExport.RunAsync(dism, DismImageRef.Online, target, Computer(Network));

        Assert.Equal(["poste.inf", "serveur.inf"], result.Drivers.Select(d => d.FileName).Order());
        Assert.Equal(["autre.inf"], result.LeftOut.Select(d => d.FileName));
    }

    [Fact]
    public async Task FailedExport_LeavesThePreviousOne()
    {
        var target = At(_folder.Path, "Export");
        await DriverExport.RunAsync(Dism(("net.inf_amd64_1", Inf([@"PCI\VEN_8086&DEV_15FB"]))), DismImageRef.Online, target);
        var failing = new FakeDismService { Run = _ => throw new DismException("refus", 5, null, string.Empty) };

        await Assert.ThrowsAsync<DismException>(() => DriverExport.RunAsync(failing, DismImageRef.Online, target));

        Assert.Equal(["Net"], Directory.GetFileSystemEntries(target).Select(Path.GetFileName));
    }
}
