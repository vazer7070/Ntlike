using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using Ntlike.Core.Components.System;
using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Platform.Windows.Mounts;
using TestContexts = Ntlike.Core.Tests.TestSupport.TestContexts;
using Xunit.Abstractions;

namespace Ntlike.Core.Tests.Execution;

/// <summary>
/// Test sur une vraie image montée par DISM : Windows, droits d'administrateur, et seulement si la variable d'environnement
/// <c>NTLIKE_RUN_DISM_TESTS</c> vaut <c>1</c>.
/// </summary>
public sealed class MountedImageFactAttribute : FactAttribute
{
    public const string VariableName = "NTLIKE_RUN_DISM_TESTS";

    public MountedImageFactAttribute()
    {
        if (!OperatingSystem.IsWindows() || !Environment.IsPrivilegedProcess)
        {
            Skip = "Image montée par DISM : Windows, en administrateur.";
        }
        else if (Environment.GetEnvironmentVariable(VariableName) != "1")
        {
            Skip = $"Image montée par DISM : définir {VariableName}=1 pour l'exécuter.";
        }
    }
}

/// <summary>
/// Lecture, copie et suppression dans une petite image capturée puis montée par DISM. Les éléments que personne n'a encore
/// ouverts y portent l'attribut « point d'analyse » sans être des liens, et une partie du contenu appartient à TrustedInstaller.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MountedImageTests(ITestOutputHelper output) : IDisposable
{
    private static readonly string System32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
    private static readonly string Dism = Path.Combine(System32, "dism.exe");
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(5);
    private static readonly string[] Content = [@"a.txt", @"sous\b.txt", @"sous\profond\c.txt"];

    private readonly TempDirectory _directory = new("ntlike-image-");
    private readonly ProcessRunner _runner = new();
    private readonly PhysicalFileSystem _files = new();
    private bool _mounted;

    private string Mount => _directory.Combine("montage");

    private string ImageFile => _directory.Combine("image.wim");

    /// <summary>Dossier de cet ordinateur, visé par une jonction de l'image.</summary>
    private string Host => _directory.Combine("ordinateur", "Music");

    public void Dispose()
    {
        if (_mounted)
        {
            _runner.RunAsync(new ProcessRequest(Dism, $"/English /Unmount-Image /MountDir:\"{Mount}\" /Discard") { Timeout = Limit }).GetAwaiter().GetResult();
        }

        _directory.Dispose();
    }

    [MountedImageFact]
    public async Task Content_is_read_copied_and_deleted_without_following_the_links()
    {
        await CaptureAsync("Moteur", "Script", "Motif-1", "Gardé");
        await RunAsync(Dism, "/English " + DismArgs.MountImage(ImageFile, 1, Mount));
        _mounted = true;
        var (engine, script, pattern, kept) = (Folder("Moteur"), Folder("Script"), Folder("Motif-1"), Folder("Gardé"));
        output.WriteLine("Avant lecture : " + string.Join(" ; ", new DirectoryInfo(engine).EnumerateFileSystemInfos().Select(e => $"{e.Name} = {e.Attributes}")));

        // Lecture et copie.
        Assert.Equal(Content, Relative(engine, _files.EnumerateFiles(engine, "*", recurse: true)));
        Assert.Equal(Content, Relative(engine, PhysicalPlanInputs.Instance.EnumerateFiles(engine, "*.txt", recurse: true)));
        Assert.True(_files.IsLink(Path.Combine(engine, "sous", "Ma musique")));
        Assert.All(["", "a.txt", "sous", @"sous\b.txt", @"sous\profond"], name => Assert.False(_files.IsLink(Path.Combine(engine, name)), name));
        var copy = _directory.Combine("copie");
        _files.Copy(kept, copy, recurse: true, overwrite: true);
        Assert.Equal(Content, Relative(copy, _files.EnumerateFiles(copy, "*", recurse: true)));
        Assert.False(Directory.Exists(Path.Combine(copy, "sous", "Ma musique")));

        // Windows PowerShell 5.1 échoue sur un dossier qui contient une jonction : le script doit le vider lui-même.
        await LinkAsync(Path.Combine(copy, "sous", "profond", "Ma musique"));

        // Suppression par NTLike, par le script exporté et par un motif de « components.removePaths ».
        var run = await ExecuteAsync(new DeletePathAction(engine) { TakeOwnership = true }, PatternRemoval(@"Windows\Motif-*"));
        Assert.True(run.Success, run.Error);
        Assert.Empty(run.Warnings);
        await RunExportedScriptAsync(new DeletePathAction(script) { TakeOwnership = true }, new DeletePathAction(copy));
        Assert.All([engine, script, pattern, copy], folder => Assert.False(Directory.Exists(folder), folder));
        Assert.Equal("données de l'ordinateur", File.ReadAllText(Path.Combine(Host, "à garder.txt")));

        // L'image enregistrée ne contient plus que le dossier conservé.
        await RunAsync(Dism, $"/English /Unmount-Image /MountDir:\"{Mount}\" /Commit");
        _mounted = false;
        var list = await RunAsync(Dism, $"/English /List-Image /ImageFile:\"{ImageFile}\" /Index:1");
        Assert.DoesNotContain("Moteur", list, StringComparison.Ordinal);
        Assert.DoesNotContain("Script", list, StringComparison.Ordinal);
        Assert.DoesNotContain("Motif", list, StringComparison.Ordinal);
        Assert.Equal(1, list.Split('\n').Count(line => line.TrimEnd().EndsWith(@"\sous\profond\c.txt", StringComparison.Ordinal)));

        string Folder(string name) => Path.Combine(Mount, "Windows", name);
    }

    /// <summary>
    /// Fichier de l'image resté ouvert : elle est enregistrée, le démontage échoue et l'erreur nomme le programme ; une fois le fichier fermé, il réussit
    /// sans rien perdre.
    /// </summary>
    [MountedImageFact]
    public Task Image_kept_open_is_saved_then_dismounted_at_the_next_try_of_a_build() => CloseWithAnOpenFileAsync(byTheService: false);

    /// <inheritdoc cref="Image_kept_open_is_saved_then_dismounted_at_the_next_try_of_a_build"/>
    [MountedImageFact]
    public Task Image_kept_open_is_saved_then_dismounted_at_the_next_try_of_the_window() => CloseWithAnOpenFileAsync(byTheService: true);

    private async Task CloseWithAnOpenFileAsync(bool byTheService)
    {
        var isSaved = false;
        await CaptureAsync("Moteur");
        await RunAsync(Dism, "/English " + DismArgs.MountImage(ImageFile, 1, Mount));
        _mounted = true;
        Directory.CreateDirectory(Plan().Layout.LogDirectory);
        var service = new DismService(_runner, Dism, new DismServiceOptions { MountHolders = new WindowsMountHolders() });
        await File.WriteAllTextAsync(Path.Combine(Mount, "Windows", "Moteur", "ajouté.txt"), "ajout");

        using (File.Open(Path.Combine(Mount, "Windows", "Moteur", "a.txt"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var clock = Stopwatch.StartNew();
            var busy = await CloseAsync();
            output.WriteLine($"{clock.Elapsed.TotalSeconds:0.0} s : {busy}");
            Assert.Contains($"(PID {Environment.ProcessId})", busy, StringComparison.Ordinal);
        }

        Assert.Null(await CloseAsync());
        _mounted = false;
        var list = await RunAsync(Dism, $"/English /List-Image /ImageFile:\"{ImageFile}\" /Index:1");
        Assert.Contains("ajout", list, StringComparison.Ordinal);

        // L'échec du démontage, ou null. Par le plan, l'enregistrement n'est pas refait : il est inscrit au journal.
        async Task<string?> CloseAsync()
        {
            if (byTheService)
            {
                try
                {
                    await service.UnmountAsync(Mount, commit: true);
                    return null;
                }
                catch (DismException failure)
                {
                    return failure.Explanation;
                }
            }

            if (!isSaved)
            {
                var saved = await ExecuteAsync(DismCommand.Create(SystemTools, Plan().Layout, DismArgs.CommitImage(Mount), "Enregistrement"));
                Assert.True(isSaved = saved.Success, saved.Error);
            }

            return (await ExecuteAsync(DismCommand.Create(SystemTools, Plan().Layout, DismArgs.UnmountImage(Mount, commit: false), "Démontage"))).Steps[0].Error;
        }
    }

    /// <summary>
    /// Capture une image dont chaque dossier contient des fichiers en lecture seule et cachés, un dossier vide, une jonction vers
    /// cet ordinateur et un sous-dossier que les administrateurs peuvent seulement lire.
    /// </summary>
    private async Task CaptureAsync(params string[] folders)
    {
        Directory.CreateDirectory(Host);
        File.WriteAllText(Path.Combine(Host, "à garder.txt"), "données de l'ordinateur");
        Directory.CreateDirectory(Mount);
        var source = _directory.Combine("source");
        foreach (var name in folders)
        {
            var folder = Path.Combine(source, "Windows", name);
            Directory.CreateDirectory(Path.Combine(folder, "sous", "profond"));
            Directory.CreateDirectory(Path.Combine(folder, "vide"));
            foreach (var file in Content)
            {
                File.WriteAllText(Path.Combine(folder, file), new string('x', 20_000), Encoding.ASCII);
            }

            File.SetAttributes(Path.Combine(folder, Content[1]), FileAttributes.ReadOnly);
            File.SetAttributes(Path.Combine(folder, Content[2]), FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly);
            await LinkAsync(Path.Combine(folder, "sous", "Ma musique"));
            var protectedFolder = CommandLine.QuoteAlways(Path.Combine(folder, "sous"));
            var icacls = Path.Combine(System32, "icacls.exe");
            await RunAsync(icacls, $"{CommandLine.QuoteAlways(Path.Combine(folder, Content[1]))} /setowner \"NT SERVICE\\TrustedInstaller\" /Q");
            await RunAsync(icacls, $"{protectedFolder} /setowner \"NT SERVICE\\TrustedInstaller\" /Q");
            await RunAsync(icacls, $"{protectedFolder} /inheritance:r /grant:r *S-1-5-18:(OI)(CI)F *S-1-5-32-544:(OI)(CI)RX /Q");
        }

        // /NoRpFix : la jonction vers l'extérieur du dossier est capturée telle quelle, comme celles d'une image de Windows.
        await RunAsync(Dism, $"/English /Capture-Image /ImageFile:\"{ImageFile}\" /CaptureDir:\"{source}\" /Name:essai /Compress:none /NoRpFix");
    }

    /// <summary>Crée une jonction vers un dossier de cet ordinateur.</summary>
    private Task<string> LinkAsync(string path) =>
        RunAsync(Path.Combine(System32, "cmd.exe"), $"/d /c mklink /J {CommandLine.QuoteAlways(path)} {CommandLine.QuoteAlways(Host)}");

    private PlanAction PatternRemoval(string pattern)
    {
        var preset = new Preset();
        preset.Components.RemovePaths = [pattern];
        var step = Assert.Single(SystemContentPlanner.Remove(TestContexts.Create(preset, tools: SystemTools)));
        var action = Assert.IsType<PowerShellAction>(Assert.Single(step.Actions));
        return action with { Script = action.Script.Replace(@"C:\NTLike\Mount\Install", Mount, StringComparison.Ordinal) };
    }

    private static TestTools SystemTools => new()
    {
        DismPath = Dism,
        IcaclsPath = Path.Combine(System32, "icacls.exe"),
        PowerShellPath = Path.Combine(System32, "WindowsPowerShell", "v1.0", "powershell.exe"),
    };

    private BuildPlan Plan(params PlanAction[] actions) => new()
    {
        Title = "Image montée",
        PresetName = "Test",
        CreatedAt = TestContexts.FixedTime,
        Layout = new WorkspaceLayout(_directory.Combine("travail")),
        Steps = [TestPlans.Step("suppression", actions)],
    };

    private async Task<ExecutionResult> ExecuteAsync(params PlanAction[] actions)
    {
        var observer = new RecordingObserver();
        var result = await new PlanExecutor(_runner, _files, new FakeDismService(), SystemTools, services: new Holders()).ExecuteAsync(Plan(actions), observer: observer);
        foreach (var line in result.Warnings)
        {
            output.WriteLine(line);
        }

        return result;
    }

    private async Task RunExportedScriptAsync(params PlanAction[] actions)
    {
        var script = _directory.Combine("plan.ps1");
        File.WriteAllText(script, new PowerShellScriptExporter().Export(Plan(actions), new ScriptExportOptions { Tools = SystemTools }), PowerShellScriptExporter.FileEncoding);
        // Seul le script exporté utilise ce dossier pour NTLike\construction.lock.
        await RunAsync(
            SystemTools.PowerShellPath,
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\" -LogPath \"{_directory.Combine("script.log")}\" -TempDirectory \"{_directory.Combine("temporaire")}\"",
            new Dictionary<string, string> { ["ProgramData"] = _directory.Combine("ProgramData") });
        Assert.DoesNotContain("AVERTISSEMENT", File.ReadAllText(_directory.Combine("script.log")), StringComparison.Ordinal);
    }

    private async Task<string> RunAsync(string program, string arguments, IReadOnlyDictionary<string, string>? environment = null)
    {
        var result = await _runner.RunAsync(new ProcessRequest(program, arguments) { Environment = environment, Timeout = Limit });
        Assert.True(result.ExitCode == 0, $"{program} {arguments} : code {result.ExitCode}{Environment.NewLine}{result.StandardOutput}{result.StandardError}");
        return result.StandardOutput;
    }

    private static IEnumerable<string> Relative(string root, IEnumerable<string> files) => files.Select(file => Path.GetRelativePath(root, file));

    private sealed class Holders : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IMountHolders) ? new WindowsMountHolders() : null;
    }
}
