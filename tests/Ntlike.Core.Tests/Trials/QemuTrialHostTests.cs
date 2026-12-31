using System.Diagnostics;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Platform;
using Ntlike.Core.Trials;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Trials;

/// <summary>Machines d'essai de QEMU : commandes données, marque, restes d'un essai coupé. Le programme est remplacé.</summary>
public sealed class QemuTrialHostTests : IDisposable
{
    private const string Name = TrialMachine.Prefix + "20261229-100000-ABCDEF-1";

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ntlike-qemu-");
    private readonly FakeProcessRunner _runner = new();
    private readonly IFileSystem _files = LocalPathFileSystem.ForThisComputer();
    private readonly List<Process> _processes = [];

    private WorkspaceLayout Layout => new(_folder.FullName);

    private string MachineFolder => Path.Combine(_folder.FullName, "Essais", "20261229-100000-ABCDEF", "1");

    public void Dispose()
    {
        foreach (var process in _processes)
        {
            if (!process.HasExited)
            {
                process.Kill();
            }

            process.Dispose();
        }

        _folder.Delete(recursive: true);
    }

    [NonWindowsFact]
    public async Task DiskImage_IsCopied_AndTheMachineIsIsolated()
    {
        var host = Host();
        var machine = Machine(TrialMediaKind.Disk, "poste,1.qcow2");

        var notes = await host.CreateAsync(machine, Layout);

        Assert.DoesNotContain(notes, n => n.Contains("Secure Boot", StringComparison.Ordinal));
        Assert.StartsWith("qemu-img \"convert\" \"-O\" \"qcow2\"", Assert.Single(_runner.CommandLines), StringComparison.Ordinal);
        Assert.Equal("VARS", File.ReadAllText(Path.Combine(MachineFolder, "uefi.fd")));

        var arguments = string.Join(' ', host.Hardware(machine, 2048, fromMedia: false));
        Assert.Contains("-nic none", arguments, StringComparison.Ordinal);
        Assert.Contains("q35,smm=on", arguments, StringComparison.Ordinal);
        Assert.Contains("-m 2048", arguments, StringComparison.Ordinal);
        Assert.DoesNotContain("poste,1", arguments, StringComparison.Ordinal);

        // L'ISO démarre en premier, une fois ; une virgule de son chemin ne coupe pas l'option.
        var iso = Machine(TrialMediaKind.Iso, "a,b.iso") with { Hardware = machine.Hardware with { Switch = "user" } };
        arguments = string.Join(' ', host.Hardware(iso, 2048, fromMedia: true));
        Assert.Contains("a,,b.iso", arguments, StringComparison.Ordinal);
        Assert.Contains("-no-reboot", arguments, StringComparison.Ordinal);
        Assert.Contains("-nic user,model=virtio-net-pci", arguments, StringComparison.Ordinal);
        Assert.Contains("-nic bridge,br=br0,model=virtio-net-pci", string.Join(' ', host.Hardware(iso with { Hardware = iso.Hardware with { Switch = "br0" } }, 2048, fromMedia: false)), StringComparison.Ordinal);
    }

    [NonWindowsFact]
    public async Task FirmwareWithoutKeys_IsSaid_AndAFailedToolIsExplained()
    {
        var host = Host(secure: false);
        Assert.Contains(await host.CreateAsync(Machine(TrialMediaKind.Iso, "a.iso"), Layout), n => n.Contains("Sans Secure Boot", StringComparison.Ordinal));

        _runner.Default = _ => FakeProcessRunner.Exit(1, error: "disque plein");
        var error = await Assert.ThrowsAsync<TrialHostException>(() => host.CreateAsync(Machine(TrialMediaKind.Iso, "a.iso"), Layout));
        Assert.Equal(("qemu-img s'est arrêté avec le code 1.", "disque plein"), (error.Message, error.Detail));
    }

    [NonWindowsFact]
    public async Task CutTrial_IsFoundAndErased_ButNotARunningOrForeignOne()
    {
        await Host().CreateAsync(Machine(TrialMediaKind.Iso, "a.iso"), Layout);
        File.WriteAllText(Path.Combine(MachineFolder, "systeme.qcow2"), "x");
        var foreign = Path.Combine(_folder.FullName, "Essais", "autre");
        Directory.CreateDirectory(foreign);
        File.WriteAllText(Path.Combine(foreign, "donnees.txt"), "x");

        // Le programme de l'essai vit : c'est celui de ce test.
        Assert.True(Assert.Single(await Host().FindAsync(Layout)).Busy);

        // Il a été tué : sa machine tourne encore, un autre QEMU aussi.
        var own = Start(Path.Combine(MachineFolder, "qemu.pid"));
        var other = Start(Path.Combine(foreign, "qemu.pid"));
        var store = new TrialStore(_files);
        var trial = Path.GetDirectoryName(MachineFolder)!;
        store.SaveScreen(trial, 1, 1, [0xFF, 0xD8]);
        var cut = Host(alive: false);
        var runner = new TrialRunner(cut, null!, _files, store);
        Assert.Equal([Name], (await runner.CleanAsync(Layout)).Select(m => m.Name));

        Assert.True(own.WaitForExit(5000));
        Assert.False(other.HasExited);
        Assert.False(Directory.Exists(Path.GetDirectoryName(MachineFolder)));
        Assert.True(File.Exists(Path.Combine(foreign, "donnees.txt")));
        Assert.Empty(await cut.FindAsync(Layout));
    }

    [NonWindowsFact]
    public async Task Login_IsReadOnTheSerialPort()
    {
        var host = Host();
        var machine = Machine(TrialMediaKind.Iso, "a.iso");
        await host.CreateAsync(machine, Layout);
        Assert.False(host.HasLogin(machine));
        var serial = Path.Combine(MachineFolder, "serie.log");
        File.WriteAllText(serial, "GNU GRUB  version 2.12\r\n   Ubuntu\r\n");
        Assert.False(host.HasLogin(machine));
        File.AppendAllText(serial, "Ubuntu 24.04.5 LTS poste ttyS0\r\n\r\nposte login: ");
        Assert.True(host.HasLogin(machine));
    }

    [NonWindowsFact]
    public async Task ReusedProcessNumber_IsLeftAlone_AndAKeptMachineStarts()
    {
        var host = Host(alive: false);
        var machine = Machine(TrialMediaKind.Iso, "a.iso");
        await host.CreateAsync(machine, Layout);
        var stranger = Process.Start(new ProcessStartInfo("sleep", "60"))!;
        _processes.Add(stranger);
        File.WriteAllText(Path.Combine(MachineFolder, "qemu.pid"), stranger.Id + "\n");

        await host.KeepAsync(machine, Layout);

        Assert.False(stranger.HasExited);
        Assert.StartsWith("#!/bin/sh\nexec qemu-system-x86_64 '-name' '" + Name, File.ReadAllText(Path.Combine(MachineFolder, "demarrer.sh")), StringComparison.Ordinal);
        Assert.True(Assert.Single(await host.FindAsync(Layout)) is { Kept: true, Busy: false });
        Assert.Empty(await new TrialRunner(host, null!, _files, new TrialStore(_files)).CleanAsync(Layout));
    }

    [NonWindowsFact]
    public async Task KilledProgram_ThatNobodyHasReaped_IsNotAtWork()
    {
        // L'interpréteur devient « sleep », qui ne lit jamais la fin de son enfant.
        using var parent = Process.Start(new ProcessStartInfo("/bin/sh", ["-c", "sleep 60 & echo $!; exec sleep 60"]) { RedirectStandardOutput = true })!;
        try
        {
            var child = int.Parse((await parent.StandardOutput.ReadLineAsync())!, System.Globalization.CultureInfo.InvariantCulture);
            for (var tries = 0; tries < 100 && OperatingSystem.IsLinux() && File.ReadAllText($"/proc/{parent.Id}/comm").Trim() != "sleep"; tries++)
            {
                await Task.Delay(50);
            }

            Assert.True(BuildJournals.Lives(Environment.MachineName, child, null, DateTimeOffset.Now));
            using (var process = Process.GetProcessById(child))
            {
                process.Kill();
            }

            for (var tries = 0; tries < 50 && BuildJournals.Lives(Environment.MachineName, child, null, DateTimeOffset.Now); tries++)
            {
                await Task.Delay(100);
            }

            if (OperatingSystem.IsLinux())
            {
                Assert.Contains(") Z", File.ReadAllText($"/proc/{child}/stat"), StringComparison.Ordinal);
            }

            Assert.False(BuildJournals.Lives(Environment.MachineName, child, null, DateTimeOffset.Now));
        }
        finally
        {
            parent.Kill();
        }
    }

    [NonWindowsFact]
    public async Task ProgramThatCannotStart_IsSaid()
    {
        // L'exception du vrai lanceur.
        var real = await Assert.ThrowsAsync<InvalidOperationException>(() => new ProcessRunner().RunAsync(new ProcessRequest(Path.Combine(_folder.FullName, "absent"), string.Empty)));
        _runner.OnAsync(_ => true, (_, _, _) => throw real);
        var error = await Assert.ThrowsAsync<TrialHostException>(() => Host().CreateAsync(Machine(TrialMediaKind.Iso, "image.iso"), Layout));
        Assert.Equal("qemu-img ne se lance pas.", error.Message);
    }

    private QemuTrialHost Host(bool secure = true, bool alive = true)
    {
        var (code, variables) = (Path.Combine(_folder.FullName, "code.fd"), Path.Combine(_folder.FullName, "vars.fd"));
        File.WriteAllText(code, "CODE");
        File.WriteAllText(variables, "VARS");
        return new QemuTrialHost(_runner, _files) { Firmwares = [(code, variables, secure)], IsAlive = _ => alive };
    }

    private TrialMachine Machine(TrialMediaKind media, string image) => new()
    {
        Name = Name,
        Folder = MachineFolder,
        Engine = TrialEngine.Qemu,
        System = PresetSystem.Linux,
        Media = media,
        MediaPath = Path.Combine(_folder.FullName, image),
        Hardware = new TrialHardware { MemoryMb = 2048, Processors = 1, DiskSizeGb = 20, SecureBoot = TrialSecureBoot.MicrosoftUefiCa },
    };

    /// <summary>Programme qui porte le nom de QEMU et le fichier de cette machine : un interpréteur copié, qui attend.</summary>
    private Process Start(string pidFile)
    {
        var program = Path.Combine(_folder.FullName, "qemu-system-x86_64");
        if (!File.Exists(program))
        {
            File.Copy("/bin/sh", program);
        }

        var start = new ProcessStartInfo(program) { RedirectStandardInput = true };
        foreach (var argument in new[] { "-c", "read attente", "essai", pidFile })
        {
            start.ArgumentList.Add(argument);
        }

        var process = Process.Start(start)!;
        _processes.Add(process);
        File.WriteAllText(pidFile, process.Id + "\n");
        return process;
    }
}
