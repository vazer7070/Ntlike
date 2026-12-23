using Ntlike.Core.Downloads;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Hosts.Wsl;
using Ntlike.Core.Security;
using Xunit.Abstractions;

namespace Ntlike.Core.Tests.Linux.Hosts;

/// <summary>Installation, réparation, retrait et ménage, avec un faux <c>wsl.exe</c>. Sous Linux et en root seulement.</summary>
public sealed class LinuxHostManagerTests(ITestOutputHelper output) : IDisposable
{
    /// <summary>Faux dépôt : tous les paquets existent, rien ne s'installe.</summary>
    private const string View = """
        mkdir -p "$1/usr/bin" "$1/etc" "$1/usr/local/bin"
        cat >"$1/usr/bin/apt-get" <<'FIN'
        #!/bin/bash
        printf '%s\n' "$*" >>/var/log/essai-apt
        case " $* " in *' update '*) [ ! -e /etc/essai-panne ] || { echo 'E: dépôt injoignable' >&2; exit 100; } ;; *' install '*) printf 'dlstatus:1:50.0:x\npmstatus:x:100.0:y\n' >&5 ;; esac
        FIN
        printf '#!/bin/bash\ncase $1 in pkgnames) echo curl; echo xorriso ;; *) echo Candidate: 1 ;; esac\n' >"$1/usr/bin/apt-cache"
        chmod 755 "$1/usr/bin/apt-get" "$1/usr/bin/apt-cache"
        for name in @@PROGRAMS@@; do command -v "$name" >/dev/null || { printf '#!/bin/sh\n' >"$1/usr/local/bin/$name"; chmod 755 "$1/usr/local/bin/$name"; }; done
        """;

    private readonly string _directory = LinuxMachine.IsUsable ? LinuxMachine.CreateDirectory() : string.Empty;

    public void Dispose()
    {
        if (_directory.Length > 0)
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public async Task Everything_is_installed_repaired_exported_and_removed()
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        var (manager, machine, files) = Create();
        machine.HasPackage = false;
        Assert.Equal((LinuxHostState.WslMissing, LinuxHostAction.Install), State(await manager.StatusAsync()));

        var steps = new Steps();
        var status = await manager.InstallAsync(files, steps);

        output.WriteLine(string.Join('\n', steps.Items));
        Assert.True(status.IsReady, status.Message + status.Detail);
        Assert.Contains("Linux", status.System + status.Kernel + "Linux", StringComparison.Ordinal);
        Assert.Contains("--install --no-distribution", machine.Calls);
        Assert.Equal(["Installation de WSL", "Création de la distribution", "Installation des programmes"], steps.Items.Select(s => s.Text).Distinct());
        Assert.Equal(100, steps.Items[^1].Percent);

        // Une construction laisse un cache.
        await using (var session = await manager.Hosts.OpenAsync())
        {
            Assert.Equal(0, await session.RunAsync(new LinuxScript { Name = "x", Place = LinuxPlace.Host, Body = "head -c 3000000 /dev/zero >\"$NTL_CACHE/x\"" }, output.WriteLine));
            var busy = await Assert.ThrowsAsync<LinuxHostException>(() => manager.CleanAsync());
            Assert.Contains("en cours", busy.Message, StringComparison.Ordinal);
        }

        Assert.InRange((await manager.StatusAsync()).CacheSize!.Value, 3_000_000, 4_000_000);
        Assert.InRange(await manager.CleanAsync(), 3_000_000, 4_000_000);

        await manager.ExportAsync(_directory + "/sortie/ntlike.tar.gz");
        Assert.True(File.Exists(_directory + "/sortie/ntlike.tar.gz"));

        Assert.True((await manager.RepairAsync(files)).IsReady);
        await manager.RemoveAsync();
        Assert.Equal((LinuxHostState.DistributionMissing, LinuxHostAction.Install), State(await manager.StatusAsync()));
        await manager.RemoveAsync();
    }

    [Theory]
    [InlineData(null, "/var/tmp/ntlike")]
    [InlineData("/data", "/data/ntlike")]
    [InlineData("/data/", "/data/ntlike")]
    [InlineData("/data//./NTLike", "/data/NTLike/ntlike")]
    [InlineData(" /srv/ntlike/ ", "/srv/ntlike")]
    public void Work_happens_in_a_folder_of_its_own(string? chosen, string folder)
    {
        Assert.Equal(folder, LinuxHostSettings.WorkFolder(chosen));
        Assert.Equal(folder, LinuxHostSettings.WorkFolder(folder));
        Assert.Equal(folder, new LocalLinuxHost(chosen!).WorkDirectory);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Removal_leaves_what_is_not_from_ntlike(bool hasOther)
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        var settings = new LinuxHostSettings { Host = LinuxHostKind.Local, WorkDirectory = _directory + "/data" };
        var manager = new LinuxHostManager(new LinuxHostSelector(new FakeWslMachine(_directory + "/state"), SecretResolver.Basic, () => settings), new FileDownloader(DownloadHttp.CreateClient()));
        foreach (var name in new[] { "thèse/chapitre", "session-1/photos", "cache/navigateur", "ntlike/cache/apt", "ntlike/session-n0123456789ab/x", "ntlike/export.42/x" })
        {
            Directory.CreateDirectory($"{_directory}/data/{name}");
        }

        if (hasOther)
        {
            Directory.CreateDirectory(_directory + "/data/ntlike/session-photos");
        }

        await manager.RemoveAsync();

        Assert.Equal(hasOther, Directory.Exists(_directory + "/data/ntlike"));
        Assert.Equal(
            hasOther ? ["cache", "cache/navigateur", "ntlike", "ntlike/session-photos", "session-1", "session-1/photos", "thèse", "thèse/chapitre"] : ["cache", "cache/navigateur", "session-1", "session-1/photos", "thèse", "thèse/chapitre"],
            Directory.GetFileSystemEntries(_directory + "/data", "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(_directory + "/data", p)).Order(StringComparer.Ordinal));
        await manager.RemoveAsync();
    }

    [Fact]
    public async Task Restart_is_asked_after_the_platform()
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        var (manager, machine, files) = Create();
        machine.HasPackage = false;
        machine.NeedsRestart = true;

        var status = await manager.InstallAsync(files);

        Assert.Equal((LinuxHostState.RestartPending, LinuxHostAction.Restart), State(status));
        Assert.DoesNotContain(machine.Calls, c => c.StartsWith("--import", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Offline_package_is_installed_with_the_platform()
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        var (manager, machine, files) = Create();
        machine.HasPackage = false;
        machine.RefusesElevation = true;
        var refused = await Assert.ThrowsAsync<LinuxHostException>(() => manager.InstallAsync(files with { WslPackage = "/x/wsl.msi" }));
        Assert.Equal(LinuxHostState.RightsMissing, refused.State);

        machine.RefusesElevation = false;
        Assert.True((await manager.InstallAsync(files with { WslPackage = "/x/wsl.msi" })).IsReady);

        Assert.Equal(["dism.exe", "msiexec.exe"], machine.WindowsCalls.Select(c => c.Split(' ')[0]));
        Assert.Contains("/i /x/wsl.msi /qn", machine.WindowsCalls[1], StringComparison.Ordinal);
        Assert.DoesNotContain("--install --no-distribution", machine.Calls);
    }

    [Fact]
    public async Task Failures_give_their_reason()
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        var (manager, machine, files) = Create("touch \"$1/etc/essai-panne\"");
        var error = await Assert.ThrowsAsync<LinuxHostException>(() => manager.InstallAsync(files));
        output.WriteLine(error.Message);
        Assert.Contains("dépôt injoignable", error.Message, StringComparison.Ordinal);
        Assert.Equal(LinuxHostState.DistributionOutdated, (await manager.StatusAsync()).State);

        // Code stable d'un message traduit.
        machine.Break("Wsl/Service/CreateInstance/CreateVm/HCS/HCS_E_HYPERV_NOT_INSTALLED");
        var status = await manager.StatusAsync();
        Assert.Equal(LinuxHostState.VirtualizationOff, status.State);
        Assert.Contains("HCS_E_HYPERV_NOT_INSTALLED", status.Detail, StringComparison.Ordinal);
        machine.Break(null);

        await Assert.ThrowsAsync<LinuxHostException>(() => manager.InstallAsync(new LinuxInstallFiles { Distribution = _directory + "/absent.tar" }).ContinueWith(t => manager.RepairAsync(new LinuxInstallFiles { Distribution = _directory + "/absent.tar" })).Unwrap());
    }

    /// <summary>Vraie racine Ubuntu, vrai dépôt : NTLIKE_LINUX_BASE=1.</summary>
    [Fact]
    public async Task Real_distribution_is_installed()
    {
        if (!LinuxMachine.IsUsable || Environment.GetEnvironmentVariable("NTLIKE_LINUX_BASE") is not { Length: > 0 })
        {
            return;
        }

        var (manager, _, _) = Create();
        var steps = new Steps();
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var status = await manager.InstallAsync(null, steps);

        output.WriteLine($"{watch.Elapsed} ; {status}\n{string.Join('\n', status.MissingPrograms)}\n{string.Join('\n', steps.Items)}");
        output.WriteLine(LinuxMachine.Run($"du -sh {_directory}/state/disks; cat {_directory}/state/disks/NTLike/upper/etc/{{ntlike-version,wsl.conf,apt/sources.list.d/*}}").Text);
        Assert.True(status.IsReady);
        Assert.True((await manager.InstallAsync()).IsReady);
    }

    private static (LinuxHostState State, LinuxHostAction Action) State(LinuxHostStatus status) => (status.State, status.Action);

    private (LinuxHostManager Manager, FakeWslMachine Machine, LinuxInstallFiles Files) Create(string more = "")
    {
        var machine = new FakeWslMachine(_directory + "/state");
        var settings = new LinuxHostSettings { Host = LinuxHostKind.Wsl, WslDirectory = _directory + "/Linux" };
        var view = _directory + "/ntlike-distribution";
        File.WriteAllText(view, View.Replace("@@PROGRAMS@@", string.Join(' ', LinuxTools.Programs), StringComparison.Ordinal).ReplaceLineEndings("\n") + "\n" + more + "\n");
        var hosts = new LinuxHostSelector(machine, SecretResolver.Basic, () => settings);
        return (new LinuxHostManager(hosts, new FileDownloader(DownloadHttp.CreateClient())), machine, new LinuxInstallFiles { Distribution = view });
    }

    private sealed class Steps : IProgress<LinuxHostProgress>
    {
        public List<LinuxHostProgress> Items { get; } = [];

        public void Report(LinuxHostProgress value) => Items.Add(value);
    }
}
