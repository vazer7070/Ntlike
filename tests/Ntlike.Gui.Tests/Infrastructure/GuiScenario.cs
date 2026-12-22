using Ntlike.App.Tests.Infrastructure;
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

    private const string TemplatePrefix = "modele-";

    /// <summary>Preset vierge, image montée, un scénario par modèle livré avec NTLike, puis ceux des <see cref="IGuiScenarioSource"/>.</summary>
    public static IReadOnlyList<GuiScenario> All { get; } =
    [
        new(Empty, static (_, _) => { }),
        new(Image, static (host, dism) =>
        {
            host.Session.LoadPreset(PresetTemplates.Create("windows11-pro-allege"), @"C:\Presets\windows11-pro-allege.ntlike.json");
            SampleImage.Mount(host, dism);
        }),
        .. PresetTemplates.List().Select(t => new GuiScenario(
            TemplatePrefix + t.Id,
            (host, _) => host.Session.LoadPreset(PresetTemplates.Create(t.Id), @"C:\Presets\" + t.FileName))),
        .. typeof(GuiScenario).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false } && t.IsAssignableTo(typeof(IGuiScenarioSource)))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .SelectMany(t => ((IGuiScenarioSource)Activator.CreateInstance(t)!).Scenarios),
    ];

    public static GuiScenario Get(string name) =>
        All.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException($"Scénario inconnu : « {name} ». Scénarios : {string.Join(", ", All.Select(s => s.Name))}.");

    public override string ToString() => Name;
}

/// <summary>
/// Scénarios propres à un domaine, découverts par réflexion : une classe avec constructeur sans paramètre dans
/// <c>tests/Ntlike.Gui.Tests/Scenarios/&lt;Domaine&gt;Scenarios.cs</c>.
/// </summary>
internal interface IGuiScenarioSource
{
    IEnumerable<GuiScenario> Scenarios { get; }
}
