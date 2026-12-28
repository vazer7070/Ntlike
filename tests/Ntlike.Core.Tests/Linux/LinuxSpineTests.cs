using System.Diagnostics;
using System.Text.Json.Nodes;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Execution;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Linux.Hosts;
using Ntlike.Core.Validation;
using Xunit.Abstractions;

namespace Ntlike.Core.Tests.Linux;

/// <summary>Socle Linux : preset, plan, session, script exporté, reconnaissance des images.</summary>
public sealed class LinuxSpineTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("ntlike-linux-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Windows_presets_are_written_as_before()
    {
        var json = JsonNode.Parse(PresetSerializer.Save(new Preset { Name = "Poste" }))!.AsObject();

        Assert.False(json.ContainsKey("system"));
        Assert.False(json.ContainsKey("linux"));
        Assert.True(json.ContainsKey("components"));
        Assert.True(json.ContainsKey("unattend"));
    }

    [Fact]
    public void Linux_presets_keep_only_their_sections()
    {
        var preset = Preset();
        var text = PresetSerializer.Save(preset);
        var json = JsonNode.Parse(text)!.AsObject();
        output.WriteLine(string.Join(", ", json.Select(p => p.Key)));

        Assert.Equal("linux", (string?)json["system"]);
        Assert.False(json.ContainsKey("components"));
        Assert.False(json.ContainsKey("unattend"));
        Assert.True(json.ContainsKey("deployment"));
        var loaded = PresetSerializer.Load(text);
        Assert.Empty(loaded.Issues);
        Assert.Equal(PresetSystem.Linux, loaded.Preset.System);
        Assert.Equal(["snapd"], loaded.Preset.Linux.Packages.Remove);
        Assert.Equal(text, PresetSerializer.Save(loaded.Preset));
    }

    [Fact]
    public void Windows_sections_filled_in_a_linux_preset_are_kept_and_reported()
    {
        var preset = Preset();
        preset.Components.RemoveAppx.Add("Microsoft.BingNews*");

        Assert.True(JsonNode.Parse(PresetSerializer.Save(preset))!.AsObject().ContainsKey("components"));
        var issue = Assert.Single(PresetValidator.Validate(preset));
        Assert.Equal((IssueSeverity.Info, "NTL-PRESET-031"), (issue.Severity, issue.Code));
    }

    /// <summary>Import dans WDS et kit réseau : sections communes, mais un plan Linux n'en fait rien.</summary>
    [Fact]
    public void Wds_import_and_network_kit_are_reported_in_a_linux_preset()
    {
        var preset = Preset();
        preset.Deployment.Wds.ImageGroup = "Postes";
        Assert.Empty(PresetSections.FilledButUnused(preset));

        (preset.Deployment.Wds.Enabled, preset.Deployment.Network.Enabled) = (true, true);
        Assert.Equal(["deployment.wds", "deployment.network"], PresetSections.FilledButUnused(preset));
        Assert.Equal(2, PresetValidator.Validate(preset).Count(i => i is { Severity: IssueSeverity.Info, Code: "NTL-PRESET-031", Detail: not null }));

        preset.System = PresetSystem.Windows;
        Assert.DoesNotContain(PresetSections.FilledButUnused(preset), s => s.StartsWith("deployment", StringComparison.Ordinal));
    }

    [Fact]
    public void Plan_puts_the_modules_between_opening_and_closing()
    {
        var plan = Plan(Preset(), Casper);

        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues));
        Assert.Equal(["linux-open", "linux-mount", "packages-remove", "files", "packages-remove-last", "build-identity", "linux-pack", "linux-media", "linux-iso", "linux-check", "linux-close"], plan.Steps.Select(Name));
        Assert.Equal("linux", plan.Steps[0].OpensScope!.ScopeId);
        Assert.Equal("linux", plan.Steps[^1].ClosesScope!.ScopeId);
        output.WriteLine(PlanTextRenderer.Render(plan));
    }

    [Fact]
    public void Installers_receive_the_same_step_files()
    {
        var inRoot = Plan(Preset(), Casper);
        var onMedia = Plan(Preset(), new LinuxImageInfo { Kind = LinuxImageKind.Anaconda, Family = LinuxFamily.RedHat });

        var written = onMedia.Steps.SelectMany(s => s.Actions).OfType<LinuxScriptAction>().First(a => a.Script.Body.Contains("/ntlike/run.sh", StringComparison.Ordinal)).Script.Body;
        var executed = inRoot.Steps.SelectMany(s => s.Actions).OfType<LinuxScriptAction>().Where(a => a.Script.Place == LinuxPlace.Root).Select(a => a.Script.Text()).ToList();
        Assert.NotEmpty(executed);
        Assert.All(executed, text => Assert.Contains(LinuxShell.Quote(text), written, StringComparison.Ordinal));
    }

    [Fact]
    public void Fog_and_pxe_planners_serve_linux_images()
    {
        var preset = Preset();
        preset.Deployment.Fog.Enabled = true;
        preset.Deployment.Fog.ServerUrl = "http://192.0.2.10/fog";
        preset.Deployment.Fog.ImageName = "Ubuntu";
        preset.Deployment.Fog.Publish.Enabled = true;
        preset.Deployment.Pxe.Enabled = true;

        var plan = Plan(preset, Casper);

        output.WriteLine(string.Join('\n', plan.Issues));
        output.WriteLine(PlanTextRenderer.Render(plan));
        Assert.Equal(["pxe-dhcp", "fog-publish"], plan.Steps.Select(Name).TakeLast(2));
    }

    [Fact]
    public void Unknown_images_are_refused()
    {
        var plan = Plan(Preset(), null);

        Assert.True(plan.HasErrors);
        Assert.Contains(plan.Issues, i => i.Code == "NTL-LIN-001");
    }

    /// <summary>Exécution réelle : NTLIKE_LINUX_ISO désigne l'ISO d'Ubuntu Server.</summary>
    [Fact]
    public async Task Executor_and_exported_script_give_the_same_layer()
    {
        if (Environment.GetEnvironmentVariable("NTLIKE_LINUX_ISO") is not { Length: > 0 } iso)
        {
            return;
        }

        var image = LinuxImageProbe.Read(iso)!;
        var preset = Preset();
        preset.Linux.Image.Variants.Add("ubuntu-server-minimal");
        File.WriteAllText(Path.Combine(_directory, "entrée.txt"), "contenu de l'ordinateur\n");
        preset.Linux.Files.Copy.Add(new() { Source = Path.Combine(_directory, "entrée.txt"), Path = "/opt/essai/entrée.txt" });
        preset.Linux.Files.Remove.Add("/usr/share/doc");
        var executed = await Execute(Plan(preset, image, iso, "a"), CancellationToken.None);
        Assert.True(executed.Result.Success, executed.Result.Error + string.Join('\n', executed.Observer.Outputs.TakeLast(30)));
        var native = Content("a");
        Assert.Contains("squashfs-root/opt/essai/entrée.txt", native);
        Assert.Contains("squashfs-root/etc/motd", native);

        var script = Path.Combine(_directory, "construction.sh");
        File.WriteAllText(script, new BashScriptExporter().Export(Plan(preset, image, iso, "b")));
        var watch = Stopwatch.StartNew();
        var (code, text) = await Bash($"NTLIKE_WORK={_directory}/travail bash {script}");
        output.WriteLine($"script exporté : code {code}, {watch.ElapsedMilliseconds} ms\n{text}");
        Assert.Equal(0, code);
        Assert.Equal(native, Content("b"));

        // Fichiers de l'ISO produite, puis ceux de la couche ajoutée, sans leurs dates. L'ISO est effacée : deux ne tiendraient pas partout.
        string Content(string workspace)
        {
            var result = Assert.Single(Directory.GetFiles(Path.Combine(_directory, workspace, "Output"), "*.iso"));
            var layer = LinuxMachine.AddedLayer(result, "ubuntu-server-minimal", Path.Combine(_directory, workspace));
            var (_, files) = LinuxMachine.Run($"xorriso -indev '{result}' -find / -type f 2>/dev/null | LC_ALL=C sort");
            var (_, added) = LinuxMachine.Run($"unsquashfs -ll '{layer}' | sed -E 's/ [0-9]{{4}}(-[0-9]{{2}}){{2}} [0-9]{{2}}:[0-9]{{2}} / /' | grep -v 'var/log\\|var/cache'");
            output.WriteLine($"{workspace} : {files.Split('\n').Length} fichiers, couche de {added.Split('\n').Length} éléments et {new FileInfo(layer).Length} octets");
            File.Delete(result);
            return files + added;
        }
    }

    [Fact]
    public async Task Cancelled_plans_leave_nothing()
    {
        if (Environment.GetEnvironmentVariable("NTLIKE_LINUX_ISO") is not { Length: > 0 } iso)
        {
            return;
        }

        var plan = Plan(Preset(), Read(iso), iso, "c");
        Replace(plan.Steps[2], new LinuxScript { Name = "attente", Body = "echo attente; sleep 1000 & sleep 1000" });
        using var source = new CancellationTokenSource();
        var watch = new Stopwatch();
        var executed = await Execute(plan, source.Token, line =>
        {
            if (line == "attente")
            {
                watch.Start();
                source.Cancel();
            }
        });

        output.WriteLine($"annulation puis retour arrière : {watch.ElapsedMilliseconds} ms");
        Assert.True(executed.Result.Cancelled);
        Assert.Empty(executed.Result.RollbackErrors);
        Assert.Equal(["cache"], Left());
        Assert.DoesNotContain(_directory, File.ReadAllText("/proc/mounts"));
    }

    [Fact]
    public async Task Failed_steps_close_the_image()
    {
        if (Environment.GetEnvironmentVariable("NTLIKE_LINUX_ISO") is not { Length: > 0 } iso)
        {
            return;
        }

        var plan = Plan(Preset(), Read(iso), iso, "d");
        Replace(plan.Steps[2], new LinuxScript { Name = "echec", Body = "apt-get -y purge paquet-inexistant" });
        var executed = await Execute(plan, CancellationToken.None);

        output.WriteLine(executed.Result.Steps[2].Error);
        Assert.False(executed.Result.Success);
        Assert.Empty(executed.Result.RollbackErrors);
        Assert.Equal(["cache"], Left());
    }

    /// <summary>NTLIKE_LINUX_IMAGES désigne un dossier d'images.</summary>
    [Fact]
    public void Probe_recognises_the_images()
    {
        if (Environment.GetEnvironmentVariable("NTLIKE_LINUX_IMAGES") is not { Length: > 0 } images)
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(images).Order(StringComparer.Ordinal))
        {
            var watch = Stopwatch.StartNew();
            var image = LinuxImageProbe.Read(file);
            output.WriteLine($"{Path.GetFileName(file)} : {watch.Elapsed.TotalMilliseconds:F1} ms, {(image is null ? "non reconnue" : $"{image.Kind} {image.Family} « {image.Name} » {image.Version} [{image.Label}], {image.Layers.Count} couches")}");
            foreach (var layer in image?.Layers ?? [])
            {
                output.WriteLine($"    {layer.Name} : {layer.Offset / 2048} × 2048, {layer.Size} octets");
            }
        }
    }

    /// <summary>Dossiers restés sur le système qui construit ; seul le cache est gardé d'une session à l'autre.</summary>
    private IEnumerable<string?> Left() => Directory.EnumerateDirectories(Path.Combine(_directory, "travail", "ntlike")).Select(Path.GetFileName);

    /// <summary>Nom donné par le module, au milieu de l'identifiant (<c>global:linux-open:001</c>).</summary>
    private static string Name(PlanStep step) => step.Id.Split(':')[1];

    private static void Replace(PlanStep step, LinuxScript script)
    {
        step.Actions.Clear();
        step.Actions.Add(new LinuxScriptAction(script));
    }

    private static readonly LinuxImageInfo Casper = new() { Kind = LinuxImageKind.Casper, Family = LinuxFamily.Debian, Layers = [new LinuxLayer("minimal", 2048, 4096)] };

    private static Preset Preset()
    {
        var preset = new Preset { Name = "Ubuntu", System = PresetSystem.Linux };
        preset.Linux.Packages.Remove.Add("snapd");
        preset.Linux.Files.Write.Add(new() { Path = "/etc/motd", Content = "Bonjour d'NTLike\n" });
        return preset;
    }

    /// <summary>Image réduite à une couche, pour un essai court.</summary>
    private static LinuxImageInfo Read(string iso)
    {
        var image = LinuxImageProbe.Read(iso)!;
        return new LinuxImageInfo { Kind = image.Kind, Family = image.Family, Name = image.Name, Layers = [image.Layers.Single(l => l.Name == "ubuntu-server-minimal")] };
    }

    private BuildPlan Plan(Preset preset, LinuxImageInfo? image, string iso = "/images/x.iso", string workspace = "w") =>
        new PlanBuilder().Build(preset, new BuildRequest { SourcePath = iso, WorkspaceRoot = Path.Combine(_directory, workspace), LinuxImage = image, Timestamp = new(2026, 12, 28, 14, 30, 0, TimeSpan.Zero) });

    private async Task<(ExecutionResult Result, RecordingObserver Observer)> Execute(BuildPlan plan, CancellationToken token, Action<string>? onLine = null)
    {
        await using var sessions = new LinuxSessions(new LocalLinuxHost(Path.Combine(_directory, "travail")));
        var observer = new RecordingObserver();
        var watch = Stopwatch.StartNew();
        var executor = new PlanExecutor(new ProcessRunner(), LocalPathFileSystem.ForThisComputer(), new FakeDismService(), services: new Services(sessions));
        var result = await executor.ExecuteAsync(plan, new ExecutionOptions(), new Watcher(observer, onLine), token);
        output.WriteLine($"plan : {watch.ElapsedMilliseconds} ms ; vérifications {result.Checks?.Duration.TotalMilliseconds:F0} ms ; "
            + string.Join(", ", result.Steps.Select(s => $"{s.StepId} {s.Outcome} {s.Duration.TotalMilliseconds:F0} ms")));
        output.WriteLine($"progression : {string.Join(' ', observer.ProgressValues.TakeLast(5))} ; avertissements : {string.Join(" | ", observer.Warnings)}");
        return (result, observer);
    }

    private static async Task<(int Code, string Text)> Bash(string command)
    {
        using var process = Process.Start(new ProcessStartInfo("bash", ["-c", command + " 2>&1"]) { RedirectStandardOutput = true, RedirectStandardInput = true })!;
        process.StandardInput.Close();
        var text = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, text);
    }

    private sealed class Services(LinuxSessions sessions) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(LinuxSessions) ? sessions : null;
    }

    private sealed class Watcher(RecordingObserver inner, Action<string>? onLine) : IExecutionObserver
    {
        public void StepStarted(PlanStep step, int stepNumber, int stepCount) => inner.StepStarted(step, stepNumber, stepCount);

        public void ActionStarted(PlanStep step, PlanAction action) => inner.ActionStarted(step, action);

        public void Output(string line)
        {
            inner.Output(line);
            onLine?.Invoke(line);
        }

        public void Progress(double percent) => inner.Progress(percent);

        public void Warning(string message) => inner.Warning(message);

        public void StepCompleted(PlanStep step, StepResult result) => inner.StepCompleted(step, result);
    }
}
