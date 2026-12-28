using System.Diagnostics;
using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Deployment.Fog.Registration;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.TestSupport;
using static Ntlike.Core.Tests.Deployment.Fog.FogModelDriversTests;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>Nom des postes Linux écrit par FOS au déploiement.</summary>
public sealed class FogHostNameTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData("poste-12", "1", "poste-12")]
    [InlineData("poste-12", "0", "modele")]
    [InlineData("", "1", "modele")]
    [InlineData("a;reboot", "1", "modele")]
    public void Fos_names_every_linux_system(string name, string isEarly, string expected)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Write("p2/etc/hostname", "modele\n");
        Write("p2/etc/hosts", "127.0.0.1 localhost\n127.0.1.1\tmodele\n::1 localhost\n");
        Write("p2/etc/cloud/cloud.cfg.d/05.cfg", "");
        Write("p2/usr/lib/os-release", "ID=ubuntu");
        Write("p3/@/etc/hostname", "modele\n");
        Write("p3/@/etc/os-release", "ID=arch");
        Write("p4/etc/hostname", "modele\n");
        Write("ntfs/etc/os-release", "");
        Write("ntfs/etc/hostname", "modele\n");
        var script = Write("script", FogHostName.Script().Replace("/tmp/ntlike-root", _temp.Combine("racine"), StringComparison.Ordinal));

        // Montages et fonctions de FOS remplacés ; ses variables doivent rester intactes.
        var output = Run(
            $$"""
            cd '{{_temp.FullName}}'; hostname='{{name}}' hostearly={{isEarly}} hd=/dev/sda disks='' part=intacte
            getPartitions() { parts='p1 p2 p3 p4 ntfs'; }
            fsTypeSetting() { case $1 in p1) fstype=fat ;; p3) fstype=btrfs ;; ntfs) fstype=ntfs ;; *) fstype=extfs ;; esac; }
            mount() { rmdir "$2" && ln -s "$PWD/$1" "$2"; }
            umount() { rm "$1" && mkdir "$1"; }
            . '{{script}}'
            echo "$part ${parts-absent} ${fstype-absent} $(type -t ntlikeHostName)"
            """);

        Assert.EndsWith("intacte absent absent \n", output, StringComparison.Ordinal);
        Assert.Equal(expected, File.ReadAllText(_temp.Combine("p2", "etc", "hostname")).Trim());
        Assert.Equal(expected, File.ReadAllText(_temp.Combine("p3", "@", "etc", "hostname")).Trim());
        Assert.Equal(["127.0.0.1 localhost", expected == "modele" ? "127.0.1.1\tmodele" : "127.0.1.1 poste-12", "::1 localhost"], File.ReadAllLines(_temp.Combine("p2", "etc", "hosts")));
        Assert.Equal(expected != "modele", File.Exists(_temp.Combine("p2", "etc", "cloud", "cloud.cfg.d", "99-ntlike-hostname.cfg")));
        Assert.All(["p4", "ntfs"], p => Assert.Equal("modele", File.ReadAllText(_temp.Combine(p, "etc", "hostname")).Trim()));
        Assert.False(Directory.Exists(_temp.Combine("racine")));
    }

    [Fact]
    public void Installer_adds_and_removes_only_its_script()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var folder = Directory.CreateDirectory(_temp.Combine("serveur", "opt", "fog", "fos-scripts", "1", "postdownload")).FullName;
        File.WriteAllText(Path.Combine(folder, "fog.postdownload"), "#!/bin/bash\n. ${postdownpath}ntlike.drivers\n");
        Write("kit/ntlike.hostname", FogHostName.Script());
        Write("kit/install.sh", FogHostName.InstallScript());
        var run = $"export NTLIKE_ROOT='{_temp.Combine("serveur")}'; sh '{_temp.Combine("kit", "install.sh")}'";

        Run(run + " && sh '" + _temp.Combine("kit", "install.sh") + "'");
        var entry = File.ReadAllLines(Path.Combine(folder, "fog.postdownload"));
        Assert.Single(entry, l => l == ". ${postdownpath}ntlike.hostname");
        Assert.Contains(". ${postdownpath}ntlike.drivers", entry);
        Assert.True(File.Exists(Path.Combine(folder, "ntlike.hostname")));

        Run(run + " --remove");
        Assert.False(File.Exists(Path.Combine(folder, "ntlike.hostname")));
        Assert.Equal([_temp.Combine("serveur", "opt")], Directory.GetFileSystemEntries(_temp.Combine("serveur")));
        Assert.DoesNotContain(". ${postdownpath}ntlike.hostname", File.ReadAllLines(Path.Combine(folder, "fog.postdownload")));
    }

    [Theory]
    [InlineData("PC-12", "a4:bb:cc:00:00:01", "name=PC-12\r\nmac=a4:bb:cc:00:00:01\r\n")]
    [InlineData("a;reboot", "a4:bb:cc:00:00:01|00:50:b6:00:00:02", "name=\r\nmac=a4:bb:cc:00:00:01\r\n")]
    [InlineData("", "", null)]
    public void Fos_gives_the_host_to_windows(string name, string mac, string? expected)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Write("p1/Recovery/x", "");
        Write("p3/WINDOWS/System32/config/SYSTEM", "");
        Write("p4/Windows/x", "");
        var script = Write("script", FogWindowsHost.Script().Replace("/tmp/ntlike-host", _temp.Combine("racine"), StringComparison.Ordinal));

        var output = Run(
            $$"""
            cd '{{_temp.FullName}}'; hostname='{{name}}' mac='{{mac}}' hostearly=0 hd=/dev/sda disks='' part=intacte
            getPartitions() { parts='p1 p2 p3 p4'; }
            fsTypeSetting() { case $1 in p2) fstype=fat ;; *) fstype=ntfs ;; esac; }
            ntfs-3g() { rmdir "$4" && ln -s "$PWD/$3" "$4"; }
            umount() { rm "$1" && mkdir "$1"; }
            find() { command find -H "$@"; }
            . '{{script}}'
            echo "$part ${parts-absent} ${fstype-absent} $(type -t ntlikeWindowsHost)"
            """);

        Assert.EndsWith("intacte absent absent \n", output, StringComparison.Ordinal);
        var written = Directory.EnumerateFiles(_temp.FullName, "ntlike-fog-host.txt", SearchOption.AllDirectories).ToList();
        if (expected is null)
        {
            Assert.Empty(written);
            return;
        }

        Assert.Equal(_temp.Combine("p3", "WINDOWS", "Setup", "ntlike-fog-host.txt"), Assert.Single(written));
        Assert.Equal(expected, File.ReadAllText(written[0]));
        Assert.False(Directory.Exists(_temp.Combine("racine")));
    }

    [Fact]
    public void The_host_is_given_to_windows_only_when_something_reads_it()
    {
        var preset = new Preset { Name = "Postes" };
        var fog = preset.Deployment.Fog;
        (fog.Enabled, fog.ServerUrl) = (true, "https://fog.exemple/fog");
        (preset.Unattend.Enabled, preset.Unattend.ComputerNameMode, preset.Unattend.ComputerName) = (true, ComputerNameMode.Pattern, "UC{MAC:12}");
        Assert.Empty(FogWindowsHost.CreateArtifacts(TestContexts.Create(preset)));

        preset.Unattend.ComputerNameAddress = ComputerNameAddress.FogHost;
        Assert.Single(FogWindowsHost.CreateArtifacts(TestContexts.Create(preset)));
        (fog.Ssh.Enabled, fog.Ssh.UserName) = (true, "fogadmin");
        var action = FogWindowsHost.CreateArtifacts(TestContexts.Create(preset)).ActionsOf<PublishFogHostNameAction>().Single();
        Assert.Equal("Fiche FOG des postes Windows vers fog.exemple", action.Summary);

        preset.Unattend.ComputerNameAddress = ComputerNameAddress.BuiltInWiredFirst;
        (preset.Domain.Mode, preset.Domain.Domain) = (DomainJoinMode.PostSetup, "corp.example.test");
        Assert.False(FogWindowsHost.IsRequested(preset));
        preset.Unattend.ComputerNameFallback = ComputerNameFallback.None;
        Assert.True(FogWindowsHost.IsRequested(preset));
        preset.Domain.Mode = DomainJoinMode.FogClient;
        Assert.False(FogWindowsHost.IsRequested(preset));
    }

    [Fact]
    public async Task Script_is_installed_by_ssh()
    {
        var preset = new Preset { Name = "Postes", System = PresetSystem.Linux };
        var fog = preset.Deployment.Fog;
        (fog.Enabled, fog.Capture.Enabled, fog.ServerUrl, fog.Ssh.Enabled, fog.Ssh.UserName) = (true, true, "https://fog.exemple/fog", true, "fogadmin");
        var context = TestContexts.Create(preset, kind: null);

        var steps = FogHostName.CreateArtifacts(context).ToList();

        Assert.Equal(["ntlike.hostname", "install.sh"], steps[0].Actions.OfType<WriteTextFileAction>().Select(a => a.Path[(a.Path.LastIndexOfAny(['\\', '/']) + 1)..]));
        var shell = new FakeShell();
        var hosted = new HostedContext(shell);
        await steps[1].Actions.OfType<PublishFogHostNameAction>().Single().RunAsync(hosted, CancellationToken.None);
        Assert.Equal([".ntlike-fog/hostname/install.sh", ".ntlike-fog/hostname/ntlike.hostname"], shell.Files.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("sudo -n sh '.ntlike-fog/hostname/install.sh'", shell.Commands);
        Assert.Empty(hosted.Warnings);

        fog.LinuxHostName = false;
        Assert.Empty(FogHostName.CreateArtifacts(context));
    }

    private static string Run(string script)
    {
        using var process = Process.Start(new ProcessStartInfo("/bin/bash", ["-c", script]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(60_000));
        Assert.True(process.ExitCode == 0, output + error.Result);
        return output;
    }

    private string Write(string path, string content)
    {
        var file = _temp.Combine(path.Split('/'));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        return file;
    }

    internal sealed class HostedContext(FakeShell shell) : IHostedActionContext, IFogServerShellFactory
    {
        public List<string> Warnings { get; } = [];

        public IProcessRunner Processes => throw new NotSupportedException();

        public IFileSystem Files => throw new NotSupportedException();

        public IToolLocator Tools => DefaultToolLocator.Instance;

        public void Report(string line)
        {
        }

        public void ReportProgress(double percent)
        {
        }

        public void Fail(string message) => Assert.Fail(message);

        public void Warn(string message) => Warnings.Add(message);

        public T? GetService<T>()
            where T : class => this as T;

        public Task<IFogServerShell> ConnectAsync(FogSshSettings settings, Security.ISecretResolver secrets, CancellationToken cancellationToken) => Task.FromResult<IFogServerShell>(shell);
    }
}
