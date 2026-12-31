using Ntlike.Core.Components;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Languages.Planning;

/// <summary>Ce que le preset demande pour l'image courante, une fois les langues de base et la répartition appliquées.</summary>
internal sealed record LanguageRequest
{
    /// <summary>Langues de l'image, telles que son fichier les annonce ; vide si elles n'ont pas été lues.</summary>
    public IReadOnlyList<string> Installed { get; init; } = [];

    /// <summary>Langues à ajouter, base comprise, dans l'ordre d'ajout.</summary>
    public IReadOnlyList<string> Add { get; init; } = [];

    /// <summary>Composants à ajouter, tous ceux d'un genre avant le suivant ; aucun avant Windows 10, qui les a apportés.</summary>
    public IReadOnlyList<LanguageCapability> Features { get; init; } = [];

    /// <summary>Motifs des langues à retirer.</summary>
    public IReadOnlyList<string> Remove { get; init; } = [];

    /// <summary>Langues qu'un motif ne retire pas.</summary>
    public IReadOnlyList<string> Keep { get; init; } = [];

    public string? Default { get; init; }

    public int? Build { get; init; }

    public bool IsServer { get; init; }

    /// <summary>Langues de base ajoutées par NTLike, avec la langue qui les demande.</summary>
    public IReadOnlyList<(string Base, string For)> Bases { get; init; } = [];

    /// <summary>Interfaces livrées en paquet .cab, ou composants : leurs fichiers doivent être mis à jour ensuite.</summary>
    public bool AddsPackages => Features.Count > 0 || Packages.Any(t => !Installed.Contains(t, StringComparer.OrdinalIgnoreCase));

    public IReadOnlyList<string> Packages => [.. Add.Where(t => LanguageCatalog.Find(t) is not { } l || l.IsPackage(Build))];

    /// <summary>Interfaces livrées en application.</summary>
    public IReadOnlyList<string> Apps => [.. Add.Where(t => LanguageCatalog.Find(t)?.IsApp(Build) == true)];

    /// <summary>L'image change de langues.</summary>
    public bool ChangesLanguages => Add.Count > 0 || Remove.Count > 0 || Default is not null;

    /// <summary>Langues de l'image après la construction : celles que le plan peut affirmer.</summary>
    public IReadOnlyList<string> Final =>
    [
        .. Installed.Where(t => !IsRemoved(t)).Concat(Add.Where(t => LanguageCatalog.Find(t)?.Kind != LanguageKind.Region))
            .Distinct(StringComparer.OrdinalIgnoreCase),
    ];

    public bool IsRemoved(string tag) =>
        !Keep.Any(k => Wildcard.IsMatch(tag, k)) && Remove.Any(r => Wildcard.IsMatch(tag, r));

    /// <summary>Demande pour l'édition ou l'image courante du plan.</summary>
    public static LanguageRequest Of(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var info = context.Target?.Info;
        var edition = context.Target is { Kind: ImageTargetKind.Install or ImageTargetKind.WinRE } target ? context.EditionLanguages.GetValueOrDefault(EditionIndex(context, target)) : null;
        return Of(context.Preset.Languages, info?.Languages ?? [], PlanningSupport.ResolveBuild(context), info?.IsServer ?? context.Request.KnownImages.Exists(i => i.IsServer), edition);
    }

    /// <param name="options">Section « langues » du preset.</param>
    /// <param name="installed">Langues de l'image.</param>
    /// <param name="build">Build de l'image.</param>
    /// <param name="isServer">Windows Server.</param>
    /// <param name="only">Seule langue de cette édition (une édition par langue), ou null.</param>
    public static LanguageRequest Of(LanguageOptions? options, IReadOnlyList<string> installed, int? build, bool isServer, string? only = null)
    {
        if (options is null)
        {
            return new LanguageRequest { Build = build, IsServer = isServer };
        }

        List<string> present = [.. installed.Where(l => !string.IsNullOrWhiteSpace(l)).Select(LanguageCatalog.Normalize).Distinct(StringComparer.OrdinalIgnoreCase)];
        var add = Tags(options.Add);
        if (only is not null)
        {
            add = [.. add.Where(t => t.Equals(only, StringComparison.OrdinalIgnoreCase) || LanguageCatalog.Find(t)?.Kind == LanguageKind.Region && SameLanguage(t, only))];
        }

        // Un module d'interface ne fonctionne qu'au-dessus d'une langue de base.
        var bases = new List<(string Base, string For)>();
        foreach (var tag in add)
        {
            if (LanguageCatalog.Find(tag) is { Kind: LanguageKind.Interface, Bases.Count: > 0 } language
                && present.Count > 0
                && !language.Bases.Any(b => present.Concat(add).Concat(bases.Select(x => x.Base)).Contains(b, StringComparer.OrdinalIgnoreCase)))
            {
                bases.Add((language.Bases[0], tag));
            }
        }

        add = [.. bases.Select(b => b.Base), .. add];
        var patterns = options.Remove.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
        var main = only ?? Tag(options.Default);
        var fallback = Tag(options.Fallback);
        string[] needed =
        [
            .. add,
            .. main is null ? [] : (string[])[main, .. BaseOf(main, [.. present, .. add]) is { } b ? [b] : (string[])[]],
            .. fallback is null ? [] : (string[])[fallback],
            .. add.SelectMany(t => LanguageCatalog.Find(t)?.Bases ?? []).Where(present.Contains).Take(1),
        ];
        if (only is not null)
        {
            patterns.AddRange(present.Where(t => !needed.Contains(t, StringComparer.OrdinalIgnoreCase)));
        }

        var wildcard = only is not null || patterns.Exists(Wildcard.HasWildcards);
        var wanted = add.Select(t => (Tag: t, Language: LanguageCatalog.Find(t))).ToList();
        var capabilities = wanted.SelectMany(w => (w.Language ?? new LanguageInfo { Tag = w.Tag, Features = LanguageCapability.Order }).Capabilities(options.Features ?? [])).Distinct().ToList();
        return new LanguageRequest
        {
            Installed = present,
            Add = [.. add.Where(t => LanguageCatalog.Find(t)?.Kind != LanguageKind.Region)],
            Features = build < PlanningSupport.FirstCapabilityBuild ? [] : [.. capabilities.OrderBy(c => c.Feature == LanguageFeature.Fonts ? -1 : LanguageCapability.Order.ToList().IndexOf(c.Feature))],
            Remove = [.. patterns.Where(p => !p.StartsWith('!')).Select(p => Wildcard.HasWildcards(p) ? p : LanguageCatalog.Normalize(p)).Distinct(StringComparer.OrdinalIgnoreCase)],
            Keep = [.. patterns.Where(p => p.StartsWith('!')).Select(p => p[1..].Trim()).Concat(wildcard ? needed : add).Distinct(StringComparer.OrdinalIgnoreCase)],
            Default = main,
            Build = build,
            IsServer = isServer,
            Bases = bases,
        };
    }

    /// <summary>Langue de base présente d'un module d'interface, ou null s'il n'en a pas besoin.</summary>
    public static string? BaseOf(string tag, IReadOnlyList<string> present) =>
        LanguageCatalog.Find(tag) is { Kind: LanguageKind.Interface, Bases: { Count: > 0 } bases } ? bases.FirstOrDefault(b => present.Contains(b, StringComparer.OrdinalIgnoreCase)) ?? bases[0] : null;

    private static string? Tag(string? value) => string.IsNullOrWhiteSpace(value) ? null : LanguageCatalog.Normalize(value);

    private static List<string> Tags(List<string>? values) => [.. (values ?? []).Select(Tag).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];

    private static bool SameLanguage(string a, string b) => a.Split('-')[0].Equals(b.Split('-')[0], StringComparison.OrdinalIgnoreCase);

    /// <summary>WinRE a l'index 1 dans son propre fichier : son édition est celle en cours.</summary>
    private static int EditionIndex(PlanContext context, ImageTarget target) => target.Kind == ImageTargetKind.Install ? target.Index : context.EditionIndex;
}
