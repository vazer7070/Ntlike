using System.Text.Json;
using System.Windows;

namespace Ntlike.Gui.Tests.Journey;

/// <summary>Ce qu'un autre que NTLike dit de l'image : DISM et le registre sur un ordinateur, les données de l'image simulée dans un test.</summary>
internal sealed record ImageFacts
{
    public string Name { get; init; } = string.Empty;

    public string EditionId { get; init; } = string.Empty;

    /// <summary>« 26200.6584 ».</summary>
    public string Build { get; init; } = string.Empty;

    public long Size { get; init; }

    /// <summary>Applications fournies aux nouveaux comptes (nom d'affichage de DISM).</summary>
    public IReadOnlyList<string> Apps { get; init; } = [];

    /// <summary>Capacités installées.</summary>
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    /// <summary>Toutes les fonctionnalités.</summary>
    public IReadOnlyList<string> Features { get; init; } = [];

    public IReadOnlyList<string> EnabledFeatures { get; init; } = [];

    /// <summary>Services, sans les pilotes.</summary>
    public IReadOnlyList<string> Services { get; init; } = [];

    /// <summary>Tâches planifiées, « \Microsoft\Windows\… ».</summary>
    public IReadOnlyList<string> Tasks { get; init; } = [];

    /// <summary>Paquets, par leur identité.</summary>
    public IReadOnlyList<string> Packages { get; init; } = [];

    /// <summary>Pilotes tiers, par leur fichier d'origine.</summary>
    public IReadOnlyList<string> Drivers { get; init; } = [];

    public IReadOnlyList<string> Languages { get; init; } = [];

    public static ImageFacts Load(string file) =>
        JsonSerializer.Deserialize<ImageFacts>(File.ReadAllText(file), new JsonSerializerOptions(JsonSerializerDefaults.Web))
        ?? throw new InvalidDataException(file);
}

/// <summary>Ce que l'utilisateur fait à l'image et où il range ses fichiers.</summary>
internal sealed record UserPlan
{
    public required string Image { get; init; }

    /// <summary>Applications retirées ; la troisième est cochée puis annulée par Ctrl+Z.</summary>
    public IReadOnlyList<string> Apps { get; init; } = ["Microsoft.BingWeather", "Microsoft.BingNews", "Clipchamp.Clipchamp"];

    public string Capability { get; init; } = "App.StepsRecorder~~~~0.0.1.0";

    /// <summary>Fonctionnalité désactivée.</summary>
    public string Feature { get; init; } = "WorkFolders-Client";

    /// <summary>Service désactivé.</summary>
    public string Service { get; init; } = "MapsBroker";

    /// <summary>Réglage appliqué ; il écrit une valeur sous <c>HKLM\SOFTWARE\Policies</c>.</summary>
    public string Tweak { get; init; } = "Désactiver l'identifiant de publicité";

    public string ComputerName { get; init; } = "ESSAI-FENETRE";

    public string Account { get; init; } = "Atelier";

    /// <summary>Mot de passe inventé pour l'essai, masqué dans le journal.</summary>
    public string Password { get; init; } = "Fenetre!" + Guid.NewGuid().ToString("N")[..10];

    public required string DriverFolder { get; init; }

    public required string File { get; init; }

    public string FileDestination { get; init; } = @"Windows\Setup\Files\";

    public required string Iso { get; init; }

    /// <summary>ISO de la seconde construction, arrêtée avant la fin.</summary>
    public required string StoppedIso { get; init; }

    public required string Preset { get; init; }

    /// <summary>Dossier de travail de NTLike.</summary>
    public required string Workspace { get; init; }

    /// <summary>Dossier des images de la fenêtre ; null : aucune.</summary>
    public string? Pictures { get; init; }

    /// <summary>Remplace ce que l'image n'a pas : une autre édition ou une autre version n'a pas les mêmes composants.</summary>
    public UserPlan For(ImageFacts facts) => this with
    {
        Apps = [.. Present(facts.Apps, [.. Apps, "Microsoft.MicrosoftSolitaireCollection", "Microsoft.Todos", "Microsoft.PowerAutomateDesktop"]).Take(3)],
        Capability = Present(facts.Capabilities, [Capability, "MathRecognizer", "Hello.Face", "Media.WindowsMediaPlayer"])[0],
        Feature = Present(facts.EnabledFeatures, [Feature, "WindowsMediaPlayer", "MediaPlayback"])[0],
        Service = Present(facts.Services, [Service, "Fax", "RetailDemo", "WSearch"])[0],
    };

    private static List<string> Present(IReadOnlyList<string> names, IReadOnlyList<string> wanted)
    {
        var found = wanted.Select(w => names.FirstOrDefault(n => n.StartsWith(w, StringComparison.OrdinalIgnoreCase))).OfType<string>().Distinct().ToList();
        return found.Count > 0 ? found : throw new UserException($"L'image n'a aucun de ces composants : {string.Join(", ", wanted)}");
    }

    /// <summary>Taille demandée à la fenêtre ; un écran plus petit la réduit.</summary>
    public Size Window { get; init; } = new(1320, 860);

    public TimeSpan OpenTime { get; init; } = TimeSpan.FromMinutes(5);

    public TimeSpan MountTime { get; init; } = TimeSpan.FromMinutes(10);

    public TimeSpan ReadTime { get; init; } = TimeSpan.FromMinutes(5);

    public TimeSpan BuildTime { get; init; } = TimeSpan.FromMinutes(45);

    /// <summary>Temps laissé à la seconde construction une fois l'image montée, avant de l'arrêter.</summary>
    public TimeSpan StopAfter { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Temps laissé à DISM avant de quitter la page qu'il lit.</summary>
    public TimeSpan LeaveAfter { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Attente à partir de laquelle la fenêtre est dite figée, ce qui est un échec.</summary>
    public TimeSpan FrozenAfter { get; init; } = Heartbeat.Frozen;
}

/// <summary>L'ordinateur, vu par l'essai et non par NTLike.</summary>
internal interface IJourneyMachine
{
    bool FileExists(string path);

    string ReadText(string path);

    /// <summary>Dossiers où une image est montée.</summary>
    IReadOnlyList<string> MountedImages();

    /// <summary>Ruches d'une image encore chargées dans le registre.</summary>
    IReadOnlyList<string> LoadedHives();

    /// <summary>Programmes de construction encore en marche.</summary>
    IReadOnlyList<string> RunningTools();

    /// <summary>Fichiers que la fenêtre a demandé à Windows d'ouvrir.</summary>
    IReadOnlyList<string> Opened { get; }

    /// <summary>Erreurs relevées depuis le dernier appel : liaisons, exceptions, journal du programme, réseau.</summary>
    IReadOnlyList<string> TakeErrors();
}
