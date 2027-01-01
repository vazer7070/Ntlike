using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Presets;

namespace Ntlike.Gui.Tests.Infrastructure;

/// <summary>État de l'application dans lequel les pages sont affichées.</summary>
/// <param name="Name">Identifiant utilisé en ligne de commande et dans le nom des captures.</param>
/// <param name="Prepare">Prépare le projet avant l'ouverture de la fenêtre.</param>
internal sealed record GuiScenario(string Name, Action<TestHost, FakeDismService> Prepare)
{
    /// <summary>Preset vierge, aucune source : premier lancement.</summary>
    public const string Empty = "vide";

    /// <summary>Preset « Windows 11 Pro allégé » avec une édition montée : toutes les listes sont remplies.</summary>
    public const string Image = "image";

    /// <summary>Panneau « Journal » ouvert.</summary>
    public const string Log = "journal";

    private const string TemplatePrefix = "modele-";

    /// <summary>Pages que ce scénario change ; vide = toutes.</summary>
    public IReadOnlyList<Type> Pages { get; init; } = [];

    /// <summary>Remplace des services, par exemple <c>ILinuxRootReader</c> par un système en mémoire.</summary>
    public Action<IServiceCollection>? Services { get; init; }

    /// <summary>L'état à montrer est une lecture sans fin : la page reste occupée.</summary>
    public bool StaysBusy { get; init; }

    /// <summary>L'état à montrer est un échec, écrit au journal.</summary>
    public bool LogsErrors { get; init; }

    /// <summary>Preset vierge, image montée, journal ouvert, un scénario par modèle livré avec NTLike, puis ceux des <see cref="IGuiScenarioSource"/>.</summary>
    public static IReadOnlyList<GuiScenario> All { get; } =
    [
        new(Empty, static (_, _) => { }),
        new(Image, static (host, dism) =>
        {
            host.Session.LoadPreset(PresetTemplates.Create("windows11-pro-allege"), @"C:\Presets\windows11-pro-allege.ntlike.json");
            SampleImage.Mount(host, dism);
        }),
        new(Log, static (host, _) =>
        {
            host.Main.Log.Info(@"Analyse de C:\NTLike\Media\Win11_24H2_French_x64\sources\install.wim");
            host.Main.Log.Success("3 éditions trouvées.");
            host.Main.Log.Warning("Espace disque faible : 18 Go libres, 25 Go conseillés.");
            host.Main.IsLogVisible = true;
        })
        {
            Pages = [typeof(HomeViewModel), typeof(SourceViewModel), typeof(ApplyViewModel)],
        },
        .. PresetTemplates.List().Select(t => new GuiScenario(
            TemplatePrefix + t.Id,
            (host, _) => host.Session.LoadPreset(PresetTemplates.Create(t.Id), @"C:\Presets\" + t.FileName))),
        .. typeof(GuiScenario).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false } && t.IsAssignableTo(typeof(IGuiScenarioSource)))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .Select(t => (IGuiScenarioSource)Activator.CreateInstance(t)!)
            .SelectMany(source => source.Scenarios.Select(s => s.Pages.Count > 0 ? s : s with { Pages = source.Pages })),
    ];

    public static GuiScenario Get(string name) =>
        All.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException($"Scénario inconnu : « {name} ». Scénarios : {string.Join(", ", All.Select(s => s.Name))}.");

    public bool Concerns(PageViewModel page) => Pages.Count == 0 || Pages.Any(t => t.IsInstanceOfType(page));

    public override string ToString() => Name;
}

/// <summary>
/// Scénarios propres à un domaine, découverts par réflexion : une classe avec constructeur sans paramètre dans
/// <c>tests/Ntlike.Gui.Tests/Scenarios/&lt;Domaine&gt;Scenarios.cs</c>.
/// </summary>
internal interface IGuiScenarioSource
{
    IEnumerable<GuiScenario> Scenarios { get; }

    /// <summary>Pages que ces scénarios changent : les autres sont déjà affichées par les scénarios communs.</summary>
    IReadOnlyList<Type> Pages { get; }
}
