using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.Source;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.Core.Dism;
using Ntlike.Core.Downloads;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Security;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Gui.Tests.Journey;
using Ntlike.Tests.Shared;

namespace Ntlike.Gui.Tests;

/// <summary>Le parcours de l'essai sur une vraie image (<c>--real</c>), sur l'image simulée : mêmes gestes, mêmes contrôles.</summary>
public class WindowJourneyTests
{
    [Fact]
    public void The_window_opens_changes_builds_and_stops_an_image()
    {
        using var bench = new JourneyBench();
        Play(bench, builds: true);
    }

    /// <summary>L'écran des ordinateurs de GitHub : les listes y cachent des colonnes.</summary>
    [Fact]
    public void The_window_is_used_on_a_small_screen()
    {
        using var bench = new JourneyBench(new Size(1024, 740));
        Play(bench, builds: false);
    }

    private static void Play(JourneyBench bench, bool builds)
    {
        bench.Journey.Run(builds, leaves: true);
        bench.Journey.Summarize();
        Assert.True(bench.Log.Finish() == 0, bench.Text);
    }
}

/// <summary>Fenêtre branchée sur une image simulée, avec un DISM et des programmes assez lents pour être vus au travail.</summary>
internal sealed class JourneyBench : IJourneyMachine, IDisposable
{
    private const string Iso = @"D:\ISO\Win11_24H2_French_x64.iso";
    private const string Media = @"E:\";

    private readonly StringWriter _text = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("ntlike-fenetre-").FullName;
    private readonly FakeFileSystem _files = SampleImage.CreateFiles();
    private readonly SlowPrograms _programs;
    private readonly List<string> _errors = [];
    private readonly RecordingShell _shell = new();
    private readonly BindingErrorListener _bindings;
    private readonly GuiSession _session;
    private readonly Heartbeat _heart;
    private FakeDismService _dism = null!;

    public JourneyBench(Size? window = null)
    {
        Plan = new UserPlan
        {
            Window = window ?? new Size(1320, 860),
            Image = Iso,
            Feature = "WindowsMediaPlayer",
            DriverFolder = @"D:\Pilotes\essai",
            File = @"D:\Fichiers\essai-fenetre.txt",
            Iso = @"D:\Sortie\fenetre.iso",
            StoppedIso = @"D:\Sortie\arretee.iso",
            Preset = Path.Combine(_folder, "fenetre.ntlike.json"),
            Workspace = Path.Combine(_folder, "espace"),
            LeaveAfter = TimeSpan.Zero,
            StopAfter = TimeSpan.FromMilliseconds(300),
            FrozenAfter = Heartbeat.Stuck,
        };
        Log = new JourneyLog(TextWriter.Synchronized(_text), Plan.Password);
        _programs = new SlowPrograms(_files, Plan, () => Journey);
        var dialogs = new PlannedDialogs(Log);
        var inputs = new InMemoryPlanInputs();
        inputs.AddBytes(Iso, new byte[4096]);
        inputs.AddBytes(Plan.File, "essai"u8.ToArray());
        inputs.AddBytes(Plan.DriverFolder + @"\essai.inf", Encoding.ASCII.GetBytes("[Version]\r\nSignature=\"$WINDOWS NT$\"\r\nClass=Net\r\nProvider=Essai\r\nDriverVer=01/01/2026,1.0.0.0\r\n"));
        foreach (var file in new[] { Iso, Plan.File, Plan.DriverFolder + @"\essai.inf", Media + @"sources\install.wim", Media + @"sources\boot.wim", Media + "setup.exe" })
        {
            _files.AddFile(file);
        }

        inputs.AddBytes(Media + @"sources\install.wim", new byte[4096]);
        inputs.AddBytes(Media + @"sources\boot.wim", new byte[4096]);
        (_session, _bindings) = WpfHost.Run(() =>
        {
            var bindings = BindingErrorListener.Attach();
            var session = new GuiSession(
                new GuiScenario("parcours", (host, dism) =>
                {
                    _dism = dism;
                    dism.Images[Media + @"sources\install.wim"] = [SampleImage.Editions()[^1]];
                    host.Session.Settings.WorkspaceRoot = Plan.Workspace;
                    host.Main.Log.EntryAdded += (_, entry) =>
                    {
                        if (entry.Level == LogLevel.Warning)
                        {
                            Log!.Line("avertissement du programme : " + entry.Message);
                        }

                        if (entry.Level == LogLevel.Error)
                        {
                            _errors.Add("journal du programme : " + entry.Message);
                        }
                    };
                    host.Main.OpenStartupFile([Iso]);
                })
                {
                    Services = services =>
                    {
                        services.AddSingleton<IDialogService>(dialogs);
                        services.AddSingleton<IFileSystem>(_files);
                        services.AddSingleton<IProcessRunner>(_programs);
                        services.AddSingleton<IPlanInputs>(inputs);
                        services.AddSingleton<IDriveProbe>(new Drives());
                        services.AddSingleton<IFreeSpaceProbe>(new Space());
                        services.AddSingleton<IShellService>(_shell);
                        services.AddSingleton<ISecretProtector, FakeSecretProtector>();
                    },
                },
                Plan.Window);
            return (session, bindings);
        });
        var dispatcher = _session.Window.Dispatcher;
        var user = new WindowUser(dispatcher, () => _session.Window);
        _heart = new Heartbeat(dispatcher, () => $"{user.Page}, {user.Action}", () => user.OwnTime);
        Log.Failed = _ => Log.Evidence("page à cet instant", user.Texts().Take(40).Chunk(6).Select(c => string.Join(" / ", c)));
        Journey = new WindowJourney(user, Log, dialogs, _heart, Plan, Facts(), this);
    }

    public WindowJourney Journey { get; private set; }

    public JourneyLog Log { get; }

    public UserPlan Plan { get; }

    public string Text => _text.ToString();

    public IReadOnlyList<string> Opened => _shell.Opened;

    public bool FileExists(string path) => _files.FileExists(path) || File.Exists(path);

    public string ReadText(string path) => _files.FileExists(path) ? _files.ReadAllText(path) : File.ReadAllText(path);

    public IReadOnlyList<string> MountedImages() => _programs.Mounted;

    public IReadOnlyList<string> LoadedHives() => [];

    public IReadOnlyList<string> RunningTools() => _programs.Running;

    public IReadOnlyList<string> TakeErrors() => WpfHost.Run(() =>
    {
        var errors = _errors.Concat(_session.TakeExceptions()).Concat(_bindings.TakeErrors()).ToList();
        _errors.Clear();
        return errors;
    });

    public void Dispose()
    {
        _heart.Dispose();
        WpfHost.Run(() =>
        {
            _bindings.Dispose();
            _session.Dispose();
        });
        TestFolder.Delete(_folder);
    }

    /// <summary>Les données de l'image simulée, lues sans passer par NTLike.</summary>
    private static ImageFacts Facts()
    {
        var (dism, inventory, edition) = (SampleImage.CreateDism(), SampleInventory.Create(), SampleImage.Editions()[^1]);
        return new ImageFacts
        {
            Name = edition.Name,
            EditionId = edition.EditionId ?? string.Empty,
            Build = "26100.1742",
            Size = edition.SizeBytes,
            Apps = [.. dism.Appx.Select(a => a.DisplayName)],
            Capabilities = [.. dism.Capabilities.Where(c => c.State == InstallState.Installed).Select(c => c.Name)],
            Features = [.. dism.Features.Select(f => f.Name)],
            EnabledFeatures = [.. dism.Features.Where(f => f.State == FeatureState.Enabled).Select(f => f.Name)],
            Packages = [.. dism.Packages.Select(p => p.Identity)],
            Services = [.. inventory.Services.Where(s => !s.IsDriver).Select(s => s.Name)],
            Tasks = [.. inventory.Tasks.Select(t => t.Path)],
            Drivers = [.. dism.Drivers.Select(d => d.OriginalFileName).OfType<string>()],
            Languages = ["fr-FR"],
        };
    }

    private sealed class Drives : IDriveProbe
    {
        public DriveDetails? Find(string path) => path.StartsWith("E:", StringComparison.OrdinalIgnoreCase)
            ? new DriveDetails(Media, DriveType.CDRom, "UDF", 0, 7L << 30)
            : new DriveDetails(path[..1] + @":\", DriveType.Fixed, "NTFS", 200L << 30, 500L << 30);
    }

    private sealed class Space : IFreeSpaceProbe
    {
        public long? GetFreeBytes(string path) => 200L << 30;
    }

    /// <summary>
    /// Programmes simulés : chacun dure un instant et s'arrête quand on l'annule ; les montages sont tenus à jour. Aux moments que
    /// l'utilisateur doit voir, ils attendent qu'il les ait vus : la vitesse de l'ordinateur ne change pas le résultat.
    /// </summary>
    private sealed class SlowPrograms(FakeFileSystem files, UserPlan plan, Func<WindowJourney?> journey) : IProcessRunner
    {
        /// <summary>Un utilisateur qui ne voit jamais le moment attendu : l'essai continue, et le dit.</summary>
        private static readonly TimeSpan Longest = TimeSpan.FromMinutes(3);

        private readonly Lock _gate = new();
        private readonly List<string> _mounted = [];
        private readonly List<string> _running = [];
        private volatile bool _isStopped;

        public IReadOnlyList<string> Mounted => Copy(_mounted);

        public IReadOnlyList<string> Running => Copy(_running);

        public async Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? outputLine = null, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var arguments = request.Arguments;
            if (arguments.Contains("Mount-DiskImage -ImagePath $iso -PassThru", StringComparison.Ordinal))
            {
                var answer = JsonSerializer.SerializeToUtf8Bytes(new { status = "ok", root = Media, label = "CCCOMA", alreadyAttached = false, assignedLetter = string.Empty });
                return new ProcessResult(0, "NTLIKE-RESULT:" + Convert.ToBase64String(answer) + "\r\n", string.Empty, TimeSpan.Zero);
            }

            lock (_gate)
            {
                _running.Add(arguments);
            }

            try
            {
                await WaitForUserAsync(arguments, cancellationToken).ConfigureAwait(false);
                var folder = CommandLineValue(arguments, "/MountDir:");
                if (folder is not null && arguments.Contains("/Mount-", StringComparison.OrdinalIgnoreCase))
                {
                    Change(l => l.Add(folder));
                }

                for (var percent = 25; percent <= 100; percent += 25)
                {
                    outputLine?.Invoke($"[====  {percent}.0%  ]");
                    await Task.Delay(60, cancellationToken).ConfigureAwait(false);
                }

                if (folder is not null && arguments.Contains("/Unmount-", StringComparison.OrdinalIgnoreCase))
                {
                    Change(l => l.Remove(folder));
                }

                if (CommandLineValue(arguments, "/DestinationImageFile:") is { } image)
                {
                    files.AddFile(image);
                }

                // Le script qui crée l'ISO, appelé par son fichier.
                var script = Ntlike.Core.Utilities.CommandLine.Split(arguments).Select(p => p.Trim('"')).FirstOrDefault(p => p.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase));
                if (script is not null && files.FileExists(script) && files.ReadAllText(script) is var text && text.Contains("$NtlPartialIso", StringComparison.Ordinal))
                {
                    foreach (var iso in new[] { plan.Iso, plan.StoppedIso }.Where(i => text.Contains(i, StringComparison.OrdinalIgnoreCase)))
                    {
                        files.AddFile(iso);
                    }
                }

                return new ProcessResult(0, string.Empty, string.Empty, TimeSpan.FromMilliseconds(240));
            }
            finally
            {
                lock (_gate)
                {
                    _running.Remove(arguments);
                }
            }

            void Change(Action<List<string>> change)
            {
                lock (_gate)
                {
                    change(_mounted);
                }
            }
        }

        /// <summary>
        /// Première construction : l'image n'est enregistrée qu'une fois un avancement et une sortie vus, et d'autres pages ouvertes. Seconde
        /// construction : l'image montée, le travail dure jusqu'à l'annulation ; le nettoyage qui suit n'attend rien.
        /// </summary>
        private async Task WaitForUserAsync(string arguments, CancellationToken cancellationToken)
        {
            var isUnmount = arguments.Contains("/Unmount-", StringComparison.OrdinalIgnoreCase);
            var isWork = arguments.Contains("/Image:", StringComparison.OrdinalIgnoreCase);
            var isSecond = files.FileExists(plan.Iso);
            if ((!isWork && !isUnmount) || journey() is not { } user || !Mounted.Any(m => !m.Contains("Browse", StringComparison.Ordinal)))
            {
                return;
            }

            Func<bool> isSeen = (isSecond, isUnmount) switch
            {
                (true, false) => () => _isStopped,
                (false, false) => () => user.Moves > 0 && user.Growths > 0,
                (false, true) => () => user is { HasVisited: true, Moves: > 1, Growths: > 1 },
                _ => () => true,
            };
            using var stop = cancellationToken.Register(() => _isStopped = true);
            for (var clock = Stopwatch.StartNew(); !isSeen() && clock.Elapsed < Longest;)
            {
                await Task.Delay(20, cancellationToken).ConfigureAwait(false);
            }
        }

        private static string? CommandLineValue(string arguments, string name) =>
            Ntlike.Core.Utilities.CommandLine.Split(arguments).FirstOrDefault(p => p.StartsWith(name, StringComparison.OrdinalIgnoreCase))?[name.Length..].Trim('"');

        private IReadOnlyList<string> Copy(List<string> list)
        {
            lock (_gate)
            {
                return [.. list];
            }
        }
    }
}
