using System.Globalization;
using System.Text;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Components.Dependencies;

/// <summary>
/// Qui a besoin de quoi : liens lus dans l'image (<see cref="ImageDependencyFacts"/>), complétés par ce qu'elle ne peut pas dire
/// (<c>protections.json</c>, sous-fonctionnalités de <c>features.json</c>). Sans image, le catalogue seul répond.
/// </summary>
public sealed class DependencyGraph
{
    private static readonly Lazy<DependencyGraph> CatalogOnly = new(() => From(null));

    private readonly Dictionary<(DependencyKind, string), DependencyItem> _items = [];
    private readonly List<DependencyLink> _links = [];
    private readonly HashSet<string> _known = new(StringComparer.Ordinal);
    private readonly ILookup<(DependencyKind, string), DependencyItem> _byAlias;
    private readonly ILookup<DependencyKind, DependencyItem> _patterns;
    private readonly ILookup<DependencyItem, DependencyLink> _needs;
    private readonly ILookup<DependencyItem, DependencyLink> _neededBy;

    private DependencyGraph(ImageDependencyFacts? facts, ProtectionCatalog protections)
    {
        HasImage = facts is not null;
        if (facts is not null)
        {
            AddServices(facts);
            AddApps(facts);
            AddPackages(facts);
            AddTasks(facts);
        }

        AddCatalog(protections);
        foreach (var item in _items.Values.Where(i => string.IsNullOrWhiteSpace(i.Title)))
        {
            item.Title = TitleOf(item);
        }

        _byAlias = _items.Values.SelectMany(i => i.Aliases.Select(a => (Item: i, Alias: a))).ToLookup(p => (p.Item.Kind, Key(p.Alias)), p => p.Item);
        _patterns = _items.Values.Where(i => i.Kind != DependencyKind.File && Wildcard.HasWildcards(i.Name)).ToLookup(i => i.Kind);
        _needs = _links.ToLookup(l => l.Item);
        _neededBy = _links.SelectMany(l => l.Needs.Select(n => (Item: n, Link: l))).ToLookup(p => p.Item, p => p.Link);
    }

    /// <summary>Graphe du seul catalogue, sans image.</summary>
    public static DependencyGraph Catalog => CatalogOnly.Value;

    /// <summary>Vrai si les liens viennent aussi d'une image.</summary>
    public bool HasImage { get; }

    public IReadOnlyCollection<DependencyItem> Items => _items.Values;

    public IReadOnlyList<DependencyLink> Links => _links;

    /// <param name="facts">Contenu de l'image, ou null pour le catalogue seul.</param>
    /// <param name="protections">Catalogue, ou null pour celui de NTLike.</param>
    public static DependencyGraph From(ImageDependencyFacts? facts, ProtectionCatalog? protections = null) => new(facts, protections ?? ProtectionCatalog.Default);

    /// <summary>
    /// Éléments désignés par l'un des noms d'une ligne (nom, identité, famille). Un chemin désigne aussi ce qu'il contient ; un
    /// motif du catalogue désigne le nom qui lui correspond.
    /// </summary>
    public IReadOnlyList<DependencyItem> Find(DependencyKind kind, params string?[] names)
    {
        var found = new List<DependencyItem>();
        foreach (var name in names.OfType<string>().Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (kind == DependencyKind.File)
            {
                found.AddRange(_items.Values.Where(i => i.Kind == kind && (ProtectedPaths.IsInside(i.Name, name) || ProtectedPaths.IsInside(name, i.Name))));
                continue;
            }

            if (_items.TryGetValue((kind, Key(name)), out var exact))
            {
                found.Add(exact);
            }

            found.AddRange(_byAlias[(kind, Key(name))]);
            found.AddRange(_patterns[kind].Where(i => Wildcard.IsMatch(name, i.Name)));
        }

        return found.Distinct().ToList();
    }

    /// <summary>Ce dont ces éléments ont besoin, directement.</summary>
    public IReadOnlyList<DependencyLink> DependsOn(IEnumerable<DependencyItem> items) => items.SelectMany(i => _needs[i]).Distinct().ToList();

    /// <summary>Ce qui a besoin de l'un de ces éléments, directement.</summary>
    public IReadOnlyList<DependencyLink> RequiredBy(IEnumerable<DependencyItem> items) => items.SelectMany(i => _neededBy[i]).Distinct().ToList();

    /// <summary>Tout ce dont ces éléments ont besoin, de proche en proche, eux-mêmes exclus.</summary>
    public IReadOnlyCollection<DependencyItem> AllNeeds(IEnumerable<DependencyItem> items) => Walk(items, i => _needs[i].SelectMany(l => l.Needs));

    /// <summary>Tout ce qui a besoin de l'un de ces éléments, de proche en proche, eux-mêmes exclus.</summary>
    public IReadOnlyCollection<DependencyItem> AllDependents(IEnumerable<DependencyItem> items) => Walk(items, i => _neededBy[i].Select(l => l.Item));

    /// <summary>
    /// Ce qui resterait dans l'image sans pouvoir fonctionner, de proche en proche. Un besoin que plusieurs éléments peuvent
    /// satisfaire n'est perdu que si tous partent ; un élément déjà incomplet dans l'image n'est pas compté.
    /// </summary>
    /// <param name="isRemoved">Vrai si le preset retire l'élément (<see cref="RemovedBy"/>).</param>
    /// <param name="among">Seulement les conséquences de ces retraits ; null = de tous.</param>
    public IReadOnlyList<BrokenDependency> Broken(Func<DependencyItem, bool> isRemoved, IEnumerable<DependencyItem>? among = null)
    {
        ArgumentNullException.ThrowIfNull(isRemoved);
        var causes = new Dictionary<DependencyItem, DependencyItem>();
        var queue = new Queue<DependencyItem>();
        foreach (var item in (among ?? _items.Values).Where(i => IsUsable(i) && isRemoved(i)))
        {
            if (causes.TryAdd(item, item))
            {
                queue.Enqueue(item);
            }
        }

        bool IsLost(DependencyItem item) => !IsUsable(item) || causes.ContainsKey(item) || isRemoved(item);
        var broken = new List<BrokenDependency>();
        while (queue.TryDequeue(out var lost))
        {
            foreach (var link in _neededBy[lost])
            {
                if (causes.ContainsKey(link.Item) || isRemoved(link.Item) || !IsUsable(link.Item) || !link.Needs.All(IsLost))
                {
                    continue;
                }

                causes.Add(link.Item, causes[lost]);
                broken.Add(new BrokenDependency(link.Item, causes[lost]));
                queue.Enqueue(link.Item);
            }
        }

        return broken;
    }

    /// <summary>Éléments que retire (ou, pour un service, désactive) un preset dont les retraits effectifs sont donnés.</summary>
    public static Func<DependencyItem, bool> RemovedBy(EffectiveRemovals removals)
    {
        ArgumentNullException.ThrowIfNull(removals);
        var sets = RemovalLists.All.ToDictionary(l => l, l => RemovalPatterns.Parse(RemovalLists.Of(removals.Preset, l)));
        var disabled = (removals.Preset.Services?.Changes ?? []).Where(c => c?.StartMode == ServiceStartMode.Disabled).Select(c => c.Name?.Trim() ?? string.Empty).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var paths = sets[RemovalList.Paths];
        return item => item.List switch
        {
            null => false,
            RemovalList.Paths => paths.Remove.Any(p => Inside(item.Name, p) || (item.NeedsContent && Inside(p, item.Name)))
                && !paths.Keep.Any(p => Inside(item.Name, p) || Inside(p, item.Name)),
            RemovalList.Services => disabled.Contains(item.Name) || sets[RemovalList.Services].Match(item.Name) is not null,
            RemovalList.Tasks => new[] { RemovalList.Tasks, RemovalList.DisabledTasks }.Any(l => sets[l].Match([item.Name, item.Name.TrimStart('\\')]) is not null),
            RemovalList.InboxDrivers => new[] { RemovalList.InboxDrivers, RemovalList.Drivers }.Any(l => sets[l].Match(item.Name) is not null),
            { } list => sets[list].Match([.. item.Names]) is not null,
        };

        static bool Inside(string path, string parent) => ProtectedPaths.IsInside(ImagePathGuard.Check(path).RelativePath ?? path, ImagePathGuard.Check(parent).RelativePath ?? parent);
    }

    /// <summary>
    /// Recherche « nécessaire à : impression » (ce dont l'élément a besoin) ou « dépend de : spooler » (ce qui a besoin de
    /// l'élément) ; null si le texte n'est pas l'une de ces deux formes.
    /// </summary>
    public IReadOnlyCollection<DependencyItem>? Search(string? text)
    {
        if (ParseSearch(text) is not var (needs, name))
        {
            return null;
        }

        var words = Fold(name).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return [];
        }

        var found = _items.Values.Where(i => words.All(w => Fold($"{i.Name} {i.Title}").Contains(w, StringComparison.Ordinal))).ToList();

        // Une fonction du catalogue de ce nom est ce qui est cherché, plutôt que chaque élément qui la cite.
        if (found.Exists(i => i.Kind == DependencyKind.Function))
        {
            found.RemoveAll(i => i.Kind != DependencyKind.Function);
        }

        return needs ? AllNeeds(found) : AllDependents(found);
    }

    /// <summary>Sens et nom d'une recherche de dépendances ; null si le texte est une recherche ordinaire.</summary>
    public static (bool Needs, string Name)? ParseSearch(string? text)
    {
        var separator = text?.IndexOf(':', StringComparison.Ordinal) ?? -1;
        return separator < 0 ? null : Fold(text![..separator]) switch
        {
            "necessaire a" or "necessaire" or "requis par" => (true, text[(separator + 1)..].Trim()),
            "depend de" or "depend" => (false, text[(separator + 1)..].Trim()),
            _ => null,
        };
    }

    /// <summary>
    /// Sans image, un élément du catalogue compte comme présent. Une fonction reste toujours atteignable : elle est l'effet à
    /// montrer, même si l'image n'en a qu'une partie.
    /// </summary>
    private bool IsUsable(DependencyItem item) => item.IsPresent || !HasImage || item.Kind == DependencyKind.Function;

    private static HashSet<DependencyItem> Walk(IEnumerable<DependencyItem> start, Func<DependencyItem, IEnumerable<DependencyItem>> next)
    {
        var origin = start.ToHashSet();
        var seen = new HashSet<DependencyItem>();
        var queue = new Queue<DependencyItem>(origin);
        while (queue.TryDequeue(out var item))
        {
            foreach (var other in next(item))
            {
                if (!origin.Contains(other) && seen.Add(other))
                {
                    queue.Enqueue(other);
                }
            }
        }

        return seen;
    }

    private DependencyItem Item(DependencyKind kind, string name, bool present = false)
    {
        if (!_items.TryGetValue((kind, Key(name)), out var item))
        {
            item = new DependencyItem(kind, name);
            _items.Add((kind, Key(name)), item);
        }

        item.IsPresent |= present;
        return item;
    }

    private void Link(DependencyItem item, IEnumerable<DependencyItem> needs, string reason)
    {
        var alternatives = needs.Where(n => n != item).Distinct().ToList();
        if (alternatives.Count > 0 && _known.Add($"{item.Kind}|{item.Name}>{string.Join('|', alternatives.Select(a => $"{a.Kind}|{a.Name}"))}"))
        {
            _links.Add(new DependencyLink(item, alternatives, reason));
        }
    }

    private void AddServices(ImageDependencyFacts facts)
    {
        foreach (var service in facts.Services)
        {
            Item(DependencyKind.Service, service.Name, present: true).Title = service.DisplayName;
        }

        var groups = facts.Services.Where(s => s.Group is not null).ToLookup(s => s.Group!, s => s.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var service in facts.Services)
        {
            var item = Item(DependencyKind.Service, service.Name);
            foreach (var needed in service.Dependencies.Where(d => !string.IsNullOrWhiteSpace(d)))
            {
                // « +Groupe » : forme de DependOnGroup admise dans la liste des services.
                Link(item, needed.StartsWith('+') ? groups[needed[1..]].Select(n => Item(DependencyKind.Service, n)) : [Item(DependencyKind.Service, needed.Trim())], "DependOnService");
            }

            foreach (var group in service.GroupDependencies.Where(g => !string.IsNullOrWhiteSpace(g)))
            {
                Link(item, groups[group.Trim()].Select(n => Item(DependencyKind.Service, n)), $"DependOnGroup : {group.Trim()}");
            }

            // « netrtl.inf », ou « <service>.inf » suivi d'autres pilotes : chacun suffit à l'installer.
            Link(item, service.Owners.Where(o => o.EndsWith(".inf", StringComparison.OrdinalIgnoreCase)).Select(o => Item(DependencyKind.Driver, o.Trim(), present: true)), "Owners");

            // svchost.exe héberge la bibliothèque : seule celle-ci distingue le service.
            var program = service.IsDriver ? null : service.ServiceDll ?? service.ImagePath;
            foreach (var file in (program is null ? [] : DependencyFactsReader.FilesOf(program)).Concat(DriverFile(service)))
            {
                Link(item, [Item(DependencyKind.File, file, present: true)], service.IsDriver ? "ImagePath" : "programme du service");
            }
        }
    }

    /// <summary>Fichier d'un pilote : <c>system32\drivers\x.sys</c>, <c>\SystemRoot\…</c>, ou <c>System32\drivers\&lt;nom&gt;.sys</c> par défaut.</summary>
    private static IEnumerable<string> DriverFile(ImageServiceInfo service)
    {
        if (!service.IsDriver)
        {
            yield break;
        }

        var path = service.ImagePath is { Length: > 0 } image ? IndirectStringResolver.ToImagePath(image) : $@"Windows\System32\drivers\{service.Name}.sys";
        if (path is not null)
        {
            yield return path.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase) ? @"Windows\" + path : path;
        }
    }

    private void AddApps(ImageDependencyFacts facts)
    {
        DependencyItem ItemOf(ImageAppManifest app) => Item(app.IsSystem ? DependencyKind.SystemApp : DependencyKind.App, app.IsSystem ? app.FolderName : app.Name);
        var apps = facts.Apps.Where(a => !a.IsResource).ToList();
        foreach (var app in apps)
        {
            var item = ItemOf(app);
            item.IsPresent = true;
            var parts = app.FolderName.Split('_');
            item.Aliases.UnionWith([app.Name, app.FolderName, .. parts.Length > 2 ? new[] { $"{parts[0]}_{parts[^1]}", $"{parts[0]}_{parts[1]}_neutral_~_{parts[^1]}" } : []]);
        }

        var byName = apps.ToLookup(a => a.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var app in apps)
        {
            var item = ItemOf(app);
            foreach (var (name, minimum) in app.Dependencies)
            {
                var found = byName[name].Where(a => minimum is null || a.Version is null || a.Version >= minimum).Select(ItemOf).ToList();
                Link(item, found.Count > 0 ? found : [Item(DependencyKind.App, name)], "manifeste");
            }

            Link(item, [Item(DependencyKind.File, app.RelativePath, present: true)], "dossier");
        }
    }

    private void AddPackages(ImageDependencyFacts facts)
    {
        foreach (var package in facts.Packages)
        {
            Item(DependencyKind.Package, package.Identity, present: true);
        }

        var byName = facts.Packages.ToLookup(p => WithoutVersion(p.Identity), p => p.Identity, StringComparer.OrdinalIgnoreCase);
        IEnumerable<DependencyItem> Packages(string identity) => _items.TryGetValue((DependencyKind.Package, Key(identity)), out var exact) && exact.IsPresent
            ? [exact]
            : byName[WithoutVersion(identity)].Select(i => Item(DependencyKind.Package, i));

        foreach (var package in facts.Packages)
        {
            var item = Item(DependencyKind.Package, package.Identity);
            Link(item, package.Parents.SelectMany(Packages), "paquet parent");
            foreach (var child in package.Children.SelectMany(Packages))
            {
                Link(child, [item], "paquet parent");
            }

            foreach (var name in package.Capabilities)
            {
                var capability = Item(DependencyKind.Capability, name, present: true);
                capability.Aliases.Add(name.Split('~')[0]);
                Link(capability, [item], "paquet");
                foreach (var required in package.RequiredCapabilities)
                {
                    Link(capability, [Item(DependencyKind.Capability, required)], "capacité requise");
                }
            }

            foreach (var (name, parents) in package.Features)
            {
                var feature = Item(DependencyKind.Feature, name, present: true);
                Link(feature, [item], "paquet");
                foreach (var parent in parents)
                {
                    Link(feature, [Item(DependencyKind.Feature, parent)], "fonctionnalité parente");
                }
            }
        }
    }

    private void AddTasks(ImageDependencyFacts facts)
    {
        foreach (var task in facts.Tasks)
        {
            var item = Item(DependencyKind.Task, task.Path, present: true);
            foreach (var service in task.Services)
            {
                Link(item, [Item(DependencyKind.Service, service)], "classe COM");
            }

            foreach (var file in task.Files)
            {
                Link(item, [Item(DependencyKind.File, file, present: true)], "programme de la tâche");
            }
        }

        // Un programme rangé dans le dossier d'une application lui appartient.
        var folders = facts.Apps.Where(a => !a.IsResource).ToList();
        foreach (var file in _items.Values.Where(i => i.Kind == DependencyKind.File).ToList())
        {
            if (folders.Find(a => file.Name.StartsWith(a.RelativePath + "\\", StringComparison.OrdinalIgnoreCase)) is { } app)
            {
                Link(file, [Item(app.IsSystem ? DependencyKind.SystemApp : DependencyKind.App, app.IsSystem ? app.FolderName : app.Name)], "dossier");
            }
        }
    }

    private void AddCatalog(ProtectionCatalog protections)
    {
        foreach (var feature in FeatureCatalog.Default.Entries.Where(f => f.Children.Count > 0))
        {
            foreach (var child in feature.Children)
            {
                Link(Item(DependencyKind.Feature, child), [Item(DependencyKind.Feature, feature.FeatureName)], "catalogue");
            }
        }

        var functions = protections.Entries.ToDictionary(f => f.Id, f =>
        {
            var item = Item(DependencyKind.Function, f.Id, present: true);
            item.Title = f.Name;
            return item;
        }, StringComparer.OrdinalIgnoreCase);
        var present = _items.Values.Where(i => i.IsPresent && i.Kind != DependencyKind.Function).ToLookup(i => i.Kind);
        foreach (var function in protections.Entries)
        {
            var item = functions[function.Id];
            foreach (var required in function.Requires.Where(functions.ContainsKey))
            {
                Link(item, [functions[required]], "catalogue");
            }

            foreach (var kind in Enum.GetValues<DependencyKind>())
            {
                if (DependencyItem.ListOf(kind) is not { } list)
                {
                    continue;
                }

                foreach (var pattern in function.Of(list).Concat(kind == DependencyKind.File ? function.Folders : []))
                {
                    var found = kind == DependencyKind.File || !HasImage
                        ? []
                        : present[kind].Where(i => i.Names.Any(n => Wildcard.IsMatch(n, pattern))).ToList();

                    // Chacun est nécessaire : une ligne par élément trouvé, le motif lui-même sans image.
                    foreach (var needed in found.Count > 0 ? found : [Item(kind, pattern, present: kind == DependencyKind.File)])
                    {
                        needed.NeedsContent |= kind == DependencyKind.File && function.Paths.Contains(pattern);
                        Link(item, [needed], "catalogue");
                    }
                }
            }
        }
    }

    /// <summary>Nom que les catalogues donnent à un élément, avec sa langue ; null s'ils ne le connaissent pas.</summary>
    private static string? TitleOf(DependencyItem item)
    {
        ComponentCatalogEntry? entry = item.Kind switch
        {
            DependencyKind.App => CatalogMatcher.FindAppx(item.Name),
            DependencyKind.Capability => CatalogMatcher.FindCapability(item.Name),
            DependencyKind.Feature => CatalogMatcher.FindFeature(item.Name),
            DependencyKind.Package => CatalogMatcher.FindPackage(item.Name),
            _ => null,
        };
        return entry is null ? null : item.Name.Split('~') is { Length: >= 5 } parts && parts[3].Length > 0 ? $"{entry.Name} — {parts[3]}" : entry.Name;
    }

    private static string WithoutVersion(string identity) => identity.LastIndexOf('~') is > 0 and var end ? identity[..end] : identity;

    private static string Key(string name) => name.ToUpperInvariant();

    private static string Fold(string text)
    {
        var builder = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark))
        {
            builder.Append(char.IsWhiteSpace(c) ? ' ' : char.ToLowerInvariant(c));
        }

        return builder.ToString().Trim();
    }
}
