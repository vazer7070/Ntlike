using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using Ntlike.App.Services;
using Ntlike.App.ViewModels;
using Ntlike.Core.Conversion;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Linux;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Import;
using Ntlike.Core.Languages.Files;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Planning;
using Ntlike.Core.Security;
using Ntlike.Core.Updates;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Journey;

/// <summary>
/// Le parcours dans le vrai programme : <see cref="App"/>, ses services, sa fenêtre et cet ordinateur. Seuls sont remplacés ce qui demande
/// une main (boîtes de Windows, ouverture d'un fichier par un autre programme) et l'endroit où le programme range ses fichiers.
/// </summary>
internal sealed class RealJourney : IJourneyMachine
{
    private readonly string _work;
    private readonly List<string> _errors = [];
    private readonly HashSet<int> _toolsBefore = [.. Tools().Select(t => t.Id)];
    private readonly RecordingShell _shell = new();
    private readonly bool _isOnline;
    private readonly bool _isServed;
    private BindingErrorListener? _bindings;

    /// <param name="isOnline">Les serveurs de Microsoft répondent à la page « Télécharger ».</param>
    /// <param name="isServed"><see cref="LocalPublisher"/> répond à leur place.</param>
    private RealJourney(string work, bool isOnline, bool isServed)
    {
        _work = work;
        _isOnline = isOnline;
        _isServed = isServed;
    }

    public IReadOnlyList<string> Opened => _shell.Opened;

    /// <param name="image">ISO, ou dossier d'un support ; null pour ouvrir la fenêtre sans fichier.</param>
    /// <param name="part"><c>parcours</c>, <c>telechargement</c>, <c>coupure</c> ou <c>abandon</c>.</param>
    /// <param name="esd">Fichier que <c>telechargement</c> reçoit au lieu d'aller sur internet.</param>
    public static int Run(string? image, string work, string report, string? factsFile, bool isQuick, string part, string? esd)
    {
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        Directory.CreateDirectory(work);
        var facts = factsFile is null ? new ImageFacts() : ImageFacts.Load(factsFile);
        var plan = new UserPlan
        {
            Image = image ?? string.Empty,
            DriverFolder = Path.Combine(work, "pilote"),
            File = Path.Combine(work, "essai-fenetre.txt"),
            Iso = Path.Combine(work, "sortie", "fenetre.iso"),
            StoppedIso = Path.Combine(work, "sortie", "arretee.iso"),
            Preset = Path.Combine(work, "fenetre.ntlike.json"),
            Workspace = Path.Combine(work, "espace"),
            Pictures = Path.Combine(report, "pages"),
        };
        if (part == "parcours")
        {
            plan = plan.For(facts);
        }

        var log = new JourneyLog(Console.Out, plan.Password);
        var isDownload = part == "telechargement";

        // Pour l'appelant, qui relit le résultat sans NTLike.
        Directory.CreateDirectory(report);
        File.WriteAllText(Path.Combine(report, $"prevu-{part}.json"), JsonSerializer.Serialize(
            new { apps = plan.Apps.Take(2), kept = plan.Apps[^1], plan.Capability, plan.Feature, plan.Service, plan.ComputerName, plan.Account, plan.DriverFolder, plan.File, plan.FileDestination, plan.Iso, plan.StoppedIso, plan.Preset },
            new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var code = new RealJourney(work, isDownload && esd is null, isDownload && esd is not null).Run(plan, facts, log, part, isQuick, esd);

        // Un programme qui s'arrête en route peut rendre 0 : sans ce fichier, l'appelant sait que le parcours n'est pas allé au bout.
        File.WriteAllText(Path.Combine(report, $"bilan-{part}.txt"), code.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return code;
    }

    private int Run(UserPlan plan, ImageFacts facts, JourneyLog log, string part, bool isQuick, string? esd)
    {
        using var network = new NetworkWatch();
        var dialogs = new PlannedDialogs(log);
        using var boxes = new MessageBoxWatch(log);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => log.Fail("exception", e.ExceptionObject.ToString() ?? "?");
        TaskScheduler.UnobservedTaskException += (_, e) => Note("exception oubliée : " + e.Exception);

        var publisher = esd is null ? null : new LocalPublisher(esd, SpeedFor(esd));
        App? app = null;
        var ready = new ManualResetEventSlim();
        var start = Stopwatch.StartNew();
        var thread = new Thread(() =>
        {
            try
            {
                _bindings = BindingErrorListener.Attach();
                app = new App(services => Redirect(services, _work, plan, dialogs, _shell, publisher), plan.Image.Length > 0 && part != "telechargement" ? [plan.Image] : []);
                app.DispatcherUnhandledException += (_, e) => Note("exception : " + e.Exception);
                app.InitializeComponent();
                app.Activated += (_, _) => ready.Set();
                ready.Set();
                app.Run();
            }
            catch (Exception exception)
            {
                log.Fail("programme", exception.ToString());
                ready.Set();
            }
        })
        { Name = "Fenêtre" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        var dispatcher = Dispatcher.FromThread(thread);
        if (app is null || dispatcher is null)
        {
            log.Fail("programme", "la fenêtre n'a pas de fil");
            return log.Finish();
        }

        var user = new WindowUser(dispatcher, () => app.MainWindow);
        using var heart = new Heartbeat(dispatcher, () => $"{user.Page}, {user.Action}", () => user.OwnTime);
        var journey = new WindowJourney(user, log, dialogs, heart, plan, facts, this);
        log.Failed = name =>
        {
            try
            {
                user.Capture(Path.Combine(plan.Pictures!, $"echec-{string.Join('-', name.Split(' ', '\''))}.png"));
                log.Evidence("page à cet instant", user.Texts().Take(30).Chunk(6).Select(c => string.Join(" / ", c)));
            }
            catch (UserException exception)
            {
                log.Line(exception.Message);
            }
        };

        const string opening = "La fenêtre s'ouvre";
        log.Part(opening, () =>
        {
            user.Wait("fenêtre", () => app.MainWindow is { IsLoaded: true, DataContext: MainViewModel }, TimeSpan.FromMinutes(1));
            var shown = start.Elapsed;

            // Le démarrage occupe le fil avant que la fenêtre existe : ce n'est pas une fenêtre figée.
            user.Settle();
            heart.Take();
            log.Line($"affichée en {shown.TotalSeconds:0.0} s, elle répond après {start.Elapsed.TotalSeconds:0.0} s");
            user.Read(() =>
            {
                var activity = ((MainViewModel)app.MainWindow.DataContext).Log;
                activity.EntryAdded += (_, entry) => NoteEntry(entry);
                foreach (var entry in activity.Entries)
                {
                    NoteEntry(entry);
                }

                return true;
            });
        });

        switch (part)
        {
            case "telechargement":
                new DownloadJourney(journey, user, log, publisher, plan.Window).Run(TimeSpan.FromMinutes(70));
                break;
            case "coupure":
                journey.Step("Reprise d'une construction arrêtée", journey.ResumeAndLeave, opening);
                if (log.Failures.Count == 0)
                {
                    // Fin brutale, comme une panne : ni fermeture, ni démontage.
                    log.Finish();
                    Process.GetCurrentProcess().Kill();
                }

                journey.Step("Fermeture", journey.Close);
                break;
            case "abandon":
                journey.Step("Construction abandonnée", journey.Abandon, opening);
                journey.Step("Fermeture", journey.Close);
                break;
            default:
                journey.Run(builds: !isQuick, leaves: isQuick);
                break;
        }

        journey.Summarize();
        var close = Stopwatch.StartNew();
        var hasEnded = thread.Join(TimeSpan.FromMinutes(3));
        log.Check("le programme se termine", hasEnded, hasEnded ? $"{close.Elapsed.TotalSeconds:0.0} s après la fermeture" : "toujours là après 3 min");
        journey.ConfirmNothingLeft(isClosed: true);
        foreach (var error in TakeErrors())
        {
            log.Fail("erreur à la fermeture", error);
        }

        if (_isOnline)
        {
            log.Evidence("adresses contactées", NetworkWatch.Take());
        }

        if (log.Failures.Count > 0)
        {
            log.Evidence("journal du programme", LastLines());
        }

        var code = log.Finish();
        if (!hasEnded)
        {
            Environment.Exit(code);
        }

        // Aucun arrêt forcé : si le programme laissait un fil en marche, ce processus resterait, et l'appelant le verrait.
        return code;
    }

    /// <summary>Débit de l'image servie ici : 40 Mo/s, mais jamais moins de cinq secondes, le temps de voir la barre avancer.</summary>
    private static long SpeedFor(string esd) => Math.Min(40 << 20, Math.Max(1, new FileInfo(esd).Length / 5));

    /// <summary>Les seuls services remplacés : ce qui demande une main, et l'endroit où le programme range ses fichiers.</summary>
    /// <param name="publisher">Répond à la place de Microsoft ; null : les vrais serveurs, si la page « Télécharger » est ouverte.</param>
    internal static void Redirect(IServiceCollection services, string work, UserPlan plan, IDialogService dialogs, IShellService shell, LocalPublisher? publisher)
    {
        string At(string name) => Path.Combine(work, "profil", name);
        var settings = new JsonAppSettingsStore(At("settings.json"));
        if (!File.Exists(At("settings.json")))
        {
            settings.Save(new AppSettings { WorkspaceRoot = plan.Workspace, ImagesFolder = Path.Combine(work, "images") });
        }

        services.AddSingleton(dialogs);
        services.AddSingleton(shell);
        services.AddSingleton<IAppSettingsStore>(settings);
        services.AddSingleton(_ => new PackageCache(At("Paquets")));
        services.AddSingleton(_ => new LanguageSourceMemory(At("sources-langues.json")));
        services.AddSingleton(_ => new LinuxPackageIndexStore(At("Listes")));
        services.AddSingleton(_ => new BuildQueue(At("constructions.json")));
        services.AddSingleton(sp => new PresetHistory(At("Historique"), sp.GetServices<ISecretProtector>()));
        services.AddSingleton(sp => new PresetAutosave(At("En cours"), sp.GetServices<ISecretProtector>()));
        if (publisher is not null)
        {
            var client = DownloadHttp.Configure(new HttpClient(publisher));
            services.AddSingleton(sp => new DownloadCatalogService(client, sp.GetRequiredService<IProcessRunner>(), At("Catalogues"), tools: sp.GetService<IToolLocator>(), direct: client));
            services.AddSingleton(sp => new ImageDownloader(new FileDownloader(client), new MediaPreparer(sp.GetRequiredService<IDismService>())));
        }
    }

    // ----- Cet ordinateur -----

    public bool FileExists(string path) => File.Exists(path);

    public string ReadText(string path) => File.ReadAllText(path);

    /// <summary>Images montées d'après le registre de Windows, que DISM tient à jour ; la lecture est immédiate.</summary>
    public IReadOnlyList<string> MountedImages()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\WIMMount\Mounted Images");
        return (key?.GetSubKeyNames() ?? []).Select(name =>
        {
            using var image = key!.OpenSubKey(name);
            return image?.GetValue("Mount Path") as string;
        }).OfType<string>().Where(path => path.TrimStart('\\', '?').StartsWith(_work, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public IReadOnlyList<string> LoadedHives()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\hivelist");
        var folder = Path.GetFullPath(_work)[2..];
        return (key?.GetValueNames() ?? []).Where(name => (key!.GetValue(name) as string)?.Contains(folder, StringComparison.OrdinalIgnoreCase) == true).ToList();
    }

    public IReadOnlyList<string> RunningTools() =>
        Tools().Where(t => !_toolsBefore.Contains(t.Id)).Select(t => $"{t.Name} ({t.Id})").ToList();

    public IReadOnlyList<string> TakeErrors()
    {
        var errors = new List<string>();
        lock (_errors)
        {
            errors.AddRange(_errors);
            _errors.Clear();
        }

        errors.AddRange((_bindings?.TakeErrors() ?? []).Select(e => "liaison : " + e));
        if (!_isOnline)
        {
            // Une demande servie ici ne cherche aucun nom et n'ouvre aucune connexion.
            errors.AddRange(NetworkWatch.Take().Where(c => !_isServed || !c.Contains("://", StringComparison.Ordinal)).Select(c => "contact avec " + c));
        }

        return errors;
    }

    private static IEnumerable<(string Name, int Id)> Tools()
    {
        foreach (var process in new[] { "dism", "DismHost", "oscdimg" }.SelectMany(Process.GetProcessesByName))
        {
            using (process)
            {
                yield return (process.ProcessName, process.Id);
            }
        }
    }

    private void Note(string error)
    {
        lock (_errors)
        {
            _errors.Add(error);
        }
    }

    private void NoteEntry(LogEntry entry)
    {
        if (entry.Level == LogLevel.Error)
        {
            Note("journal du programme : " + entry.Message);
        }
    }

    private List<string> LastLines()
    {
        var folder = Path.Combine(_work, "espace", "Logs");
        var file = Directory.Exists(folder) ? new DirectoryInfo(folder).GetFiles("ntlike-*.log").MaxBy(f => f.LastWriteTimeUtc) : null;
        return file is null ? ["aucun"] : [file.Name, .. File.ReadLines(file.FullName).TakeLast(25)];
    }
}

/// <summary>Note ce que la fenêtre veut ouvrir au lieu de lancer l'Explorateur ou un navigateur.</summary>
internal sealed class RecordingShell : IShellService
{
    private readonly List<string> _opened = [];

    public IReadOnlyList<string> Opened
    {
        get
        {
            lock (_opened)
            {
                return [.. _opened];
            }
        }
    }

    public void OpenFolder(string path) => Add(path);

    public void ShowInFolder(string filePath) => Add(filePath);

    public void OpenFile(string path) => Add(path);

    public void OpenUrl(string url) => Add(url);

    private void Add(string path)
    {
        lock (_opened)
        {
            _opened.Add(path);
        }
    }
}
