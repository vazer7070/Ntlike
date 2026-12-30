using Ntlike.Core.Compose;
using Ntlike.Core.Linux.Execution;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Compose;

/// <summary>Même demande pour une image Linux : ses paquets sont comparés à ceux de ses dépôts.</summary>
public sealed class ComposeLinuxTests : IAsyncLifetime
{
    private readonly ComposeWorld _world = new();
    private readonly Builder _host = new();

    private Composition Sample => new() { Name = "Debian essai", System = PresetSystem.Linux, Source = _world.At("debian.squashfs"), Result = CompositionResult.Iso };

    private string Output => _world.Output("Debian essai.squashfs");

    public Task InitializeAsync()
    {
        File.WriteAllBytes(_world.At("debian.squashfs"), Builder.Image(("htop", "3.4.0-1"), ("curl", "8.1-1")));
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _world.DisposeAsync();

    [Fact]
    public async Task Packages_of_the_kept_image_are_compared_with_its_repositories()
    {
        var outcome = await BuildAsync(Sample);
        Assert.True(outcome.State == CompositionOutcomeState.Built, outcome.Error);
        Assert.Contains("curl=8.2-1", outcome.Kept.HeldPackages);
        var before = File.ReadAllBytes(Output);

        // « curl » est retenu par son dépôt : la construction ne l'a pas mis à jour, l'annoncer chaque nuit ferait refaire l'image pour rien.
        Assert.Equal(CompositionOutcomeState.NothingToDo, (await BuildAsync(Sample, new ComposeOptions { IfNewer = true })).State);
        Assert.Equal(before, File.ReadAllBytes(Output));

        _host.Repository["htop"] = "3.4.2-1";
        outcome = await BuildAsync(Sample, new ComposeOptions { IfNewer = true });
        Assert.True(outcome.State == CompositionOutcomeState.Built, outcome.Error);
        Assert.Equal(["1 paquet(s) mis à jour par les dépôts : htop 3.4.2-1."], outcome.Look!.Reasons);
        Assert.NotEqual(before, File.ReadAllBytes(Output));

        _host.IsDown = true;
        outcome = await BuildAsync(Sample, new ComposeOptions { IfNewer = true });
        Assert.Equal((CompositionOutcomeState.Unreachable, ComposeIssueCodes.Unreachable), (outcome.State, outcome.Issues[^1].Code));
    }

    /// <summary>
    /// NTLIKE_COMPOSE_LINUX désigne un système racine squashfs réel : la composition se construit avec le vrai hôte local, sans dépôt.
    /// </summary>
    [Fact]
    public async Task A_real_root_file_system_is_composed()
    {
        if (Environment.GetEnvironmentVariable("NTLIKE_COMPOSE_LINUX") is not { Length: > 0 } source || OperatingSystem.IsWindows())
        {
            return;
        }

        var preset = new Preset { Name = "Réel", System = PresetSystem.Linux };
        preset.Linux.Files.Write.Add(new() { Path = "/etc/motd", Content = "Composé\n" });
        PresetSerializer.SaveFile(_world.At("reel.json"), preset);
        var composition = Sample with { Name = "Réel", Source = source, Updates = CompositionUpdates.AsPublished, Preset = _world.At("reel.json") };
        await using var sessions = new LinuxSessions(new LocalLinuxHost(_world.At("hote")));
        var composer = _world.CreateComposer(s => s with { Processes = new Core.Execution.ProcessRunner(), Provider = new Services(sessions), BuildsOnWindows = false });
        composer.Store.Save(composition);
        var outcome = await composer.BuildAsync(composition, SecretResolver.Basic);
        Assert.True(outcome.State == CompositionOutcomeState.Built, outcome.Error + outcome.Detail);
        Assert.True(File.Exists(_world.Output("Réel.squashfs")), string.Join('\n', Directory.GetFileSystemEntries(Path.Combine(_world.Workspace, "Output"))));
        Assert.Equal(CompositionOutcomeState.NothingToDo, (await composer.BuildAsync(composition, SecretResolver.Basic, new ComposeOptions { IfNewer = true })).State);
    }

    private async Task<CompositionOutcome> BuildAsync(Composition composition, ComposeOptions? options = null)
    {
        await using var sessions = new LinuxSessions(_host);
        var composer = _world.CreateComposer(s => s with
        {
            Provider = new Services(sessions),
            PackageReader = new LinuxPackageIndexReader(_host, new LinuxPackageIndexStore(_world.At("paquets"))),
        });
        composer.Store.Save(composition);
        return await composer.BuildAsync(composition, SecretResolver.Basic, options);
    }

    private sealed class Services(LinuxSessions sessions) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(LinuxSessions) ? sessions : null;
    }

    /// <summary>Système Linux qui met à jour les paquets d'une image, sauf « curl » que son dépôt retient.</summary>
    private sealed class Builder : ILinuxHost, ILinuxSession
    {
        public Dictionary<string, string> Repository { get; } = new() { ["htop"] = "3.4.1-1", ["curl"] = "8.2-1" };

        public bool IsDown { get; set; }

        public string Name => "Essai";

        public string? Problem => null;

        public string ScriptCommand(string path) => path;

        public Task<ILinuxSession> OpenAsync(CancellationToken cancellationToken = default) => Task.FromResult<ILinuxSession>(this);

        public async Task<int> RunAsync(LinuxScript script, Action<string> output, CancellationToken cancellationToken = default)
        {
            if (IsDown)
            {
                output("E: Failed to fetch http://deb.debian.org/debian/dists/trixie/InRelease");
                return 100;
            }

            foreach (var (name, path) in script.HostPaths.Where(p => LinuxScript.IsOutput(p.Key)))
            {
                if (script.Name == "packages-list")
                {
                    var repositories = new FakeLinuxRepositories();
                    repositories.Packages.Clear();
                    repositories.Packages.AddRange(Repository.Select(p => $"{p.Key}\t{p.Value}\tutils\t1000\tEssai"));
                    await repositories.RunAsync(script, output, cancellationToken);
                    continue;
                }

                var local = Core.Execution.LocalPathFileSystem.PathForThisComputer(path);
                Directory.CreateDirectory(Path.GetDirectoryName(local)!);
                await File.WriteAllBytesAsync(local, Image(("htop", Repository["htop"]), ("curl", "8.1-1")), cancellationToken);
            }

            return 0;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public static byte[] Image(params (string Name, string Version)[] packages) => TestSquashFs.Write(new FakeLinuxRoot()
            .File("/etc/os-release", "PRETTY_NAME=\"Debian GNU/Linux 13 (trixie)\"\nNAME=\"Debian GNU/Linux\"\nVERSION_ID=\"13\"\nVERSION_CODENAME=trixie\nID=debian\n")
            .File("/etc/apt/sources.list", "deb http://deb.debian.org/debian trixie main\n")
            .File("/var/lib/dpkg/status", string.Concat(packages.Select(p => $"Package: {p.Name}\nStatus: install ok installed\nArchitecture: amd64\nVersion: {p.Version}\nDescription: essai\n\n"))));
    }
}
