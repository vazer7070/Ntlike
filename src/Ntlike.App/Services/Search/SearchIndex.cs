using Ntlike.App.Services.Exchange;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Remove;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Catalog;
using Ntlike.Core.Catalog.Linux;
using Ntlike.Core.Components;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Imaging;
using Ntlike.Core.Import;
using Ntlike.Core.Languages;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Services;
using Ntlike.Core.Linux.Settings;
using Ntlike.Core.Linux.Software;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.App.Services.Search;

/// <summary>Ce que la recherche trouve : page, réglage, ou élément d'un catalogue ou de l'image.</summary>
/// <param name="Name">Nom montré.</param>
/// <param name="PageTypeName">Page qui le montre (nom de type, voir <see cref="IssuePages"/>).</param>
/// <param name="Path">Réglage ou liste du preset ; null pour une page.</param>
public sealed record SearchEntry(string Name, string PageTypeName, string? Path = null)
{
    /// <summary>Élément à chercher dans la liste de la page ; null pour une page ou un réglage.</summary>
    public string? Item { get; init; }

    /// <summary>Texte à côté du champ ; null hors d'un réglage.</summary>
    public string? Label { get; init; }

    /// <summary>« Composants », « Services : réglage »…</summary>
    public string Place { get; init; } = string.Empty;

    /// <summary>Autre nom, montré après le premier : <c>Microsoft.BingNews</c>.</summary>
    public string? Detail { get; init; }

    /// <summary>Explication, pour l'infobulle.</summary>
    public string? ToolTip { get; init; }

    internal string NameKey { get; init; } = string.Empty;

    internal string OtherKey { get; init; } = string.Empty;

    /// <summary>Choix d'un réglage : texte de la page, puis texte comparé.</summary>
    internal IReadOnlyList<(string Text, string Key)> Choices { get; init; } = [];
}

/// <summary>Cherche dans les pages, les réglages, les catalogues et le contenu de l'image ouverte.</summary>
public sealed class SearchIndex
{
    /// <summary>Résultats montrés au plus.</summary>
    public const int MaxResults = 60;

    private readonly IReadOnlyList<SearchEntry> _entries;

    private SearchIndex(IReadOnlyList<SearchEntry> entries) => _entries = entries;

    internal IReadOnlyList<SearchEntry> Entries => _entries;

    /// <summary>Rassemble tout ce que ces pages montrent.</summary>
    /// <param name="pages">Pages visibles.</param>
    /// <param name="bundles">Ensembles à retirer.</param>
    /// <param name="image">Éléments lus dans l'image (liste du preset, nom technique, nom affiché) ; ceux des catalogues n'y sont pas répétés.</param>
    /// <param name="edition">Édition choisie : les pages ne montrent que les langues et les capacités qu'elle accepte.</param>
    /// <param name="linux">Image Linux ouverte : sa page ne montre que les logiciels qu'elle sait installer.</param>
    public static SearchIndex Build(IReadOnlyCollection<(string TypeName, string Title)> pages, RemovalCatalogs bundles, IEnumerable<(string Path, string Id, string? Name)> image, WimImageInfo? edition = null, LinuxImageInfo? linux = null)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(bundles);
        ArgumentNullException.ThrowIfNull(image);
        var titles = pages.ToDictionary(p => p.TypeName, p => p.Title, StringComparer.Ordinal);
        var entries = pages.Select(p => Key(new SearchEntry(p.Title, p.TypeName) { Place = "Page" })).ToList();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        entries.AddRange(PresetNames.Settings.Select(s => Entry(s.Path.Replace("[]", string.Empty, StringComparison.Ordinal), s.Name, null, null) is { } entry
            ? Key(entry with
            {
                Path = s.Path,
                Label = s.Label,
                Item = null,
                ToolTip = SettingDescriptions.Find(s.Path),
                Choices = [.. PresetNames.Choices(s.Path).Select(c => (c, ChecklistViewModel.Fold(c)))],
            })
            : null).OfType<SearchEntry>());

        Catalog("components.removeBundles", bundles.Bundles.Entries, _ => null);
        Catalog("components.protect", ProtectionCatalog.Default.Entries, _ => null);
        Catalog("components.removeAppx", ComponentCatalogs.Appx.Entries, e => e.PrimaryName);
        Catalog("components.removeCapabilities", ComponentCatalogs.Capabilities.Entries.Where(e => e.CanRemove), e => e.PrimaryName);
        Catalog("components.disableFeatures", ComponentCatalogs.Features.Entries, e => e.PrimaryName);
        Catalog("components.removePackages", ComponentCatalogs.Packages.Entries, e => e.PrimaryName);
        Catalog("registry.tweaks", TweakCatalog.Default.Entries, _ => null);
        Catalog("services.changes", ServiceCatalog.Default.Entries, e => e.ServiceName);
        Catalog("postSetup.software", SoftwareCatalog.Entries, _ => null);
        Catalog("linux.settings.apply", LinuxSettingCatalog.Default.Settings, _ => null);
        Catalog("linux.services.disable", LinuxServiceCatalog.Default.Services, e => string.Join(", ", e.Units), e => e.Units[0]);
        Catalog("linux.packages.removeGroups", LinuxPackageCatalog.Default.RemovalGroups, _ => null);
        Catalog("linux.packages.installGroups", LinuxPackageCatalog.Default.InstallGroups, _ => null);
        Catalog("linux.repositories.add", LinuxPackageCatalog.Default.Repositories, _ => null);
        Catalog("linux.software.items", LinuxSoftwareCatalog.Entries.Where(e => LinuxSoftwareCatalog.Methods(e, linux).Count > 0), _ => null);
        Items("components.removeTasks", KnownTasks.Paths.Select(t => (t, (string?)null)));
        Items("languages.add", LanguageCatalog.ForImage(edition?.Build, edition?.IsServer == true).Select(l => (l.Tag, (string?)l.Name)));
        var offered = CapabilityNames.Suggest(edition, "fr-FR").Select(s => s.Identity.Split('~')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Items("features.addCapabilities", FeatureOnDemandCatalog.All.Where(f => offered.Contains(f.Name)).Select(f => (f.Name, f.Label.Length == 0 ? null : (string?)f.Label)));
        foreach (var (path, id, name) in image)
        {
            Items(path, [(id, name)]);
        }

        return new SearchIndex(entries);

        // Un élément à plusieurs noms (deux unités d'un service) se cherche dans sa page par l'un d'eux.
        void Catalog<T>(string path, IEnumerable<T> catalog, Func<T, string?> id, Func<T, string?>? first = null)
            where T : CatalogEntry
        {
            foreach (var item in catalog)
            {
                var detail = id(item);
                if (Entry(path, item.Name, detail, item.Description) is { } entry && known.Add(path + "|" + (detail ?? item.Name)))
                {
                    entries.Add(Key(first is null ? entry : entry with { Item = first(item) ?? entry.Item }, string.Join(' ', item.Tags)));
                }
            }
        }

        void Items(string path, IEnumerable<(string Id, string? Name)> items)
        {
            foreach (var (id, name) in items)
            {
                if (Entry(path, name ?? id, name is null || name == id ? null : id, null) is { } entry && known.Add(path + "|" + id))
                {
                    entries.Add(Key(entry));
                }
            }
        }

        SearchEntry? Entry(string path, string name, string? detail, string? toolTip) =>
            IssuePages.FromPath(path)?.PageTypeName is { } page && titles.TryGetValue(page, out var title)
                ? new SearchEntry(name, page, path) { Item = detail ?? name, Place = title, Detail = detail, ToolTip = toolTip }
                : null;
    }

    /// <summary>Résultats, les plus proches d'abord : tous les mots doivent s'y trouver, sans accents ni majuscules.</summary>
    public IReadOnlyList<SearchEntry> Find(string text)
    {
        var terms = ChecklistViewModel.Fold(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0)
        {
            return [];
        }

        return _entries
            .Select((entry, order) => (Entry: entry, Rank: Rank(entry, terms), Order: order))
            .Where(r => r.Rank > 0)
            .OrderByDescending(r => r.Rank)
            .ThenBy(r => r.Order)
            .Take(MaxResults)
            .Select(r => ChoiceOf(r.Entry, terms) is { } choice ? r.Entry with { Detail = choice } : r.Entry)
            .ToList();
    }

    /// <summary>Choix par lequel un réglage est trouvé ; null si son nom suffit.</summary>
    private static string? ChoiceOf(SearchEntry entry, string[] terms)
    {
        var others = terms.Where(t => !entry.NameKey.Contains(t, StringComparison.Ordinal)).ToList();
        return others.Count == 0 ? null : entry.Choices.FirstOrDefault(c => others.All(t => c.Key.Contains(t, StringComparison.Ordinal))).Text;
    }

    private static SearchEntry Key(SearchEntry entry, string more = "") => entry with
    {
        NameKey = ChecklistViewModel.Fold(entry.Name),
        OtherKey = ChecklistViewModel.Fold(string.Join(' ', entry.Place, entry.Detail, entry.Path, entry.ToolTip, more)),
    };

    /// <summary>0 si un mot manque ; sinon d'autant plus grand que le nom ressemble au texte.</summary>
    private static int Rank(SearchEntry entry, string[] terms)
    {
        var rank = 0;
        foreach (var term in terms)
        {
            var at = entry.NameKey.IndexOf(term, StringComparison.Ordinal);
            var found = at switch
            {
                0 => 40,
                > 0 when !char.IsLetterOrDigit(entry.NameKey[at - 1]) => 30,
                > 0 => 15,
                _ when entry.Choices.Any(c => c.Key.Contains(term, StringComparison.Ordinal)) => 10,
                _ => entry.OtherKey.Contains(term, StringComparison.Ordinal) ? 5 : 0,
            };
            if (found == 0)
            {
                return 0;
            }

            rank += found;
        }

        // Le nom entier, puis les pages, puis les noms courts.
        rank = (rank * 10) - Math.Min(entry.NameKey.Length / 10, 9);
        return rank + (entry.NameKey == string.Join(' ', terms) ? 500 : 0) + (entry.Path is null && rank > 100 ? 100 : 0);
    }
}
