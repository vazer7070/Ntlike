using System.Globalization;
using Ntlike.Core.Catalog;
using Ntlike.Core.Components;
using Ntlike.Core.Components.Bundles;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Reports;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Installed;

/// <summary>Application que le preset ajoute. <paramref name="Match"/> : son nom de paquet, ou null si le fichier ne le dit pas.</summary>
public sealed record ReferenceApp(string Name, string? Match);

/// <summary>Mode de démarrage voulu : <c>Start</c> du registre, et le différé.</summary>
public sealed record ReferenceService(string Name, int Start, bool Delayed);

/// <summary>Dépendances que le service n'a plus.</summary>
public sealed record ReferenceServiceDependencies(string Name, IReadOnlyList<string> Dependencies);

/// <summary>Mise à jour que le preset installe.</summary>
/// <param name="Name">Numéro KB et type.</param>
/// <param name="Kb">Numéro KB.</param>
/// <param name="Cumulative">Une plus récente la remplace.</param>
/// <param name="Revision">Révision de Windows qu'elle apporte, si elle est connue.</param>
/// <param name="Editions">Éditions qui la reçoivent, si l'ordinateur n'est pas connu ; null = toutes.</param>
public sealed record ReferenceUpdate(string Name, int? Kb, bool Cumulative, int? Revision = null, IReadOnlyList<string>? Editions = null);

/// <summary>Surveillance de Sysmon à démarrer. <paramref name="Configuration"/> : son fichier XML en Base64, ou null.</summary>
public sealed record ReferenceSysmon(string? Configuration);

/// <summary>Valeur ou clé voulue, avec le réglage dont elle vient. La donnée d'un secret n'y est jamais (<see cref="Hidden"/>).</summary>
public sealed record ReferenceOperation
{
    public required string Id { get; init; }

    /// <summary>Ce que l'utilisateur connaît : nom du réglage, fichier, ou clé et valeur.</summary>
    public required string Setting { get; init; }

    public string Section { get; init; } = ReportSections.Settings;

    /// <summary><c>setValue</c>, <c>deleteValue</c>, <c>createKey</c> ou <c>deleteKey</c>.</summary>
    public required string Kind { get; init; }

    public required string Key { get; init; }

    public string Name { get; init; } = string.Empty;

    /// <summary>Type natif (<c>REG_*</c>).</summary>
    public int Type { get; init; }

    /// <summary>Donnée écrite, en hexadécimal.</summary>
    public string? Bytes { get; init; }

    /// <summary>Donnée comparée, telle que le script lit celle de Windows.</summary>
    public string? Text { get; init; }

    public bool IfKey { get; init; }

    /// <summary>Fichier, relatif à la racine, que la valeur désigne : sans lui, elle n'est pas écrite.</summary>
    public string? File { get; init; }

    public bool Hidden { get; init; }
}

/// <summary>
/// Ce qu'un preset demande à un Windows installé : retraits réellement faits, ajouts, réglages, services, mises à jour. C'est la seule
/// source de la comparaison, de la correction, de la tâche qui refait les retraits et du snapin ; elle ne contient aucun secret.
/// </summary>
public sealed record InstalledReference
{
    public string Preset { get; init; } = string.Empty;

    /// <summary>Motifs par liste (<c>appx</c>, <c>systemApps</c>…), avec leurs <c>!</c>.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Remove { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>« fonction|motif » des fonctions protégées, par liste.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Protected { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    public bool RemovePayload { get; init; }

    public IReadOnlyList<ReferenceApp> AddApps { get; init; } = [];

    public IReadOnlyList<string> AddCapabilities { get; init; } = [];

    public string? CapabilitySource { get; init; }

    /// <summary>Sources de langues du preset qui ont une capacité à ajouter, lues avant <see cref="CapabilitySource"/>.</summary>
    public IReadOnlyList<string> LanguageSources { get; init; } = [];

    public IReadOnlyList<string> EnableFeatures { get; init; } = [];

    public string? FeatureSource { get; init; }

    public ReferenceSysmon? Sysmon { get; init; }

    public IReadOnlyList<string> EnableTasks { get; init; } = [];

    public bool LimitAccess { get; init; }

    public IReadOnlyList<ReferenceService> Services { get; init; } = [];

    public IReadOnlyList<ReferenceServiceDependencies> ServiceDependencies { get; init; } = [];

    public IReadOnlyList<ReferenceOperation> Registry { get; init; } = [];

    /// <summary>Écrit les réglages <c>HKCU\Software\Classes</c> à la première session d'un nouveau compte ; null s'il n'y en a pas.</summary>
    public string? ClassesScript { get; init; }

    public IReadOnlyList<ReferenceUpdate> Updates { get; init; } = [];

    /// <summary>Le preset demande aussi les mises à jour du catalogue Microsoft : une comparaison ne les cherche pas.</summary>
    public bool CatalogUpdates { get; init; }

    /// <summary>Les périphériques sans pilote sont des différences.</summary>
    public bool CheckDevices { get; init; }

    public ReferenceLanguages? Languages { get; init; }

    public ReferenceEdition? Edition { get; init; }

    /// <summary>Données secrètes à écrire, par <see cref="ReferenceOperation.Id"/> : à part, jamais dans un script.</summary>
    internal IReadOnlyDictionary<string, string> Secrets { get; init; } = new Dictionary<string, string>();

    /// <summary>Le preset retire quelque chose qu'une mise à jour peut remettre.</summary>
    public bool RemovesAnything =>
        Languages is { Remove.Count: > 0 } || Remove.Values.Any(p => !RemovalPatterns.Parse(p.Except(InstalledLanguages.CleanupTasks, StringComparer.OrdinalIgnoreCase)).IsEmpty);

    private static readonly (RemovalList List, string Name)[] Lists =
    [
        (RemovalList.Appx, "appx"),
        (RemovalList.SystemApps, "systemApps"),
        (RemovalList.Capabilities, "capabilities"),
        (RemovalList.Features, "features"),
        (RemovalList.Packages, "packages"),
        (RemovalList.Paths, "paths"),
        (RemovalList.Tasks, "tasks"),
        (RemovalList.DisabledTasks, "disabledTasks"),
        (RemovalList.Services, "services"),
        (RemovalList.Drivers, "drivers"),
    ];

    /// <summary>Référence d'un preset pour la cible de <paramref name="context"/> ; les réserves vont dans <see cref="PlanContext.Issues"/>.</summary>
    /// <param name="context">Contexte dont <see cref="PlanContext.Preset"/> a déjà ses retraits réels (<see cref="EffectiveRemovals"/>).</param>
    internal static InstalledReference Of(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var preset = context.Preset;
        var features = preset.Features ?? new FeatureOptions();
        var (registry, secrets, classes) = Operations(context);
        var edition = InstalledEdition.Reference(context, secrets);
        return new InstalledReference
        {
            Preset = string.IsNullOrWhiteSpace(preset.Name) ? "NTLike" : preset.Name.Trim(),
            Remove = Lists.Select(l => (l.Name, Patterns: Patterns(preset, l.List))).Where(l => l.Patterns.Count > 0).ToDictionary(l => l.Name, l => l.Patterns),
            Protected = Lists.Select(l => (l.Name, Patterns: Guards(preset, l.List))).Where(l => l.Patterns.Count > 0).ToDictionary(l => l.Name, l => l.Patterns),
            RemovePayload = preset.Components?.RemoveFeaturePayload == true,
            AddApps = [.. features.AddAppx.Where(a => a is { Enabled: true } && !string.IsNullOrWhiteSpace(a.PackagePath)).Select(App)],
            AddCapabilities = Names(features.AddCapabilities),
            CapabilitySource = Source(context, features.CapabilitySource),
            LanguageSources = LanguageSourcesOf(context),
            EnableFeatures = Names(features.EnableFeatures),
            FeatureSource = Source(context, features.FeatureSource),
            LimitAccess = features.LimitAccess,
            Sysmon = features.StartSysmon ? new ReferenceSysmon(Components.Sysmon.Configuration(context) is { } file && context.Inputs.TryReadBytes(file) is { } xml ? Convert.ToBase64String(xml) : null) : null,
            EnableTasks = RemovalPatterns.Parse(preset.Components?.EnableTasks).IsEmpty ? [] : RemovalPatterns.Normalize(preset.Components?.EnableTasks),
            Services = ServiceModes(preset),
            ServiceDependencies = [.. Components.Dependencies.ServiceDependencies.Of(preset).Select(r => new ReferenceServiceDependencies(r.Service, r.Dependencies))],
            Registry = registry,
            Languages = InstalledLanguages.Reference(context),
            Edition = edition,
            Secrets = secrets,
            ClassesScript = classes.Count == 0 ? null : UserClassesHookBuilder.BuildScript(classes),
            Updates = [.. (preset.Updates?.Packages ?? [])
                .Where(p => p is { Enabled: true } && p.Targets.HasFlag(ImageTargets.Install) && !string.IsNullOrWhiteSpace(p.Path))
                .Where(p => context.Target?.Info is not { } info || EditionSelector.Matches(p.Editions, context.Target.Index, info))
                .SelectMany(p => UpdatesOf(context, p))],
            CatalogUpdates = preset.Updates?.Online is { Enabled: true },
            CheckDevices = preset.Drivers is { } drivers && (drivers.Sources.Any(s => s is { Enabled: true }) || drivers.Packs.Any(p => p is { Enabled: true })),
        };
    }

    /// <summary>Chemins relatifs, puis le reste : les retraits que rien ne désigne sur un Windows sont écartés par le script.</summary>
    private static IReadOnlyList<string> Patterns(Preset preset, RemovalList list)
    {
        if (list == RemovalList.Drivers && preset.Drivers?.RemoveDriverTargets.HasFlag(ImageTargets.Install) == false)
        {
            // Retraits réservés à WinPE ou à WinRE.
            return [];
        }

        var patterns = RemovalPatterns.Normalize(RemovalLists.Of(preset, list));
        if (list == RemovalList.DisabledTasks && preset.Languages?.KeepUnused == true)
        {
            // Sans elles, Windows retire les langues que personne n'utilise.
            patterns = [.. patterns, .. InstalledLanguages.CleanupTasks.Except(patterns, StringComparer.OrdinalIgnoreCase)];
        }

        if (list == RemovalList.Paths)
        {
            patterns = [.. patterns.Select(p => (RemovalPatterns.IsKeep(p) ? "!" : string.Empty) + RemovalPatterns.Bare(p).Replace('/', '\\').Trim('\\')).Where(IsSafePath)];
        }

        return RemovalPatterns.Parse(patterns).IsEmpty ? [] : patterns;
    }

    /// <summary>Même refus que pour une image : un motif ne sort pas de la racine et ne désigne pas un dossier entier de Windows.</summary>
    private static bool IsSafePath(string pattern) =>
        RemovalPatterns.IsKeep(pattern) || ImagePathGuard.Check(pattern).IsAllowed;

    private static IReadOnlyList<string> Guards(Preset preset, RemovalList list) =>
        [.. EffectiveRemovals.PatternsOf(preset, list).Select(p => $"{p.Purpose}|{p.Pattern}")];

    private static IReadOnlyList<string> Names(IEnumerable<string?>? names) =>
        [.. (names ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// Une source que NTLike ne peut pas lire d'ici contient peut-être les capacités. Sans aucune autre, les introuvables restent : l'ordinateur les
    /// signale, et Windows Update ne les remplace pas.
    /// </summary>
    private static IReadOnlyList<string> LanguageSourcesOf(PlanContext context)
    {
        if (ComponentPlanner.RequestedCapabilities(context.Preset) is not { Count: > 0 } added)
        {
            return [];
        }

        var sources = context.LanguageNeeds.Sources.Where(s => s.Option?.StartsWith("languages.sources", StringComparison.Ordinal) == true).ToList();
        var usable = sources
            .Where(s => s.Suits(context.Target?.Info) && (s.Content is not { } content || added.Any(c => content.Holds(c, context.Target?.Architecture ?? ImageArchitecture.Unknown))))
            .Select(s => s.Path).ToList();
        return usable.Count > 0 ? usable : [.. sources.Where(s => s.IsUnusable).Select(s => s.Path)];
    }

    /// <summary>Dossier source ; null s'il est dans un support que cet ordinateur n'a pas.</summary>
    private static string? Source(PlanContext context, string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : PlanningSupport.ExpandPath(context, path, out _);

    /// <summary><c>Microsoft.PowerToys_0.90.1.0_x64__8wekyb3d8bbwe.msixbundle</c> → <c>Microsoft.PowerToys</c>.</summary>
    private static ReferenceApp App(AppxProvisioning app)
    {
        var name = WinPath.GetFileName(app.PackagePath.Trim());
        var stem = name[..^WinPath.GetExtension(name).Length];
        var at = stem.IndexOf('_', StringComparison.Ordinal);
        return new ReferenceApp(at > 0 ? stem[..at] : stem, at > 0 ? stem[..at] : null);
    }

    private static IReadOnlyList<ReferenceService> ServiceModes(Preset preset) =>
        [.. (preset.Services?.Changes ?? [])
            .Where(c => c is not null && ServiceCatalog.IsValidServiceName(c.Name) && Enum.IsDefined(c.StartMode))
            .GroupBy(c => c.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.Last())
            .Select(c => new ReferenceService(c.Name.Trim(), c.StartMode == ServiceStartMode.AutomaticDelayed ? 2 : (int)c.StartMode, c.StartMode == ServiceStartMode.AutomaticDelayed))];

    private static IEnumerable<ReferenceUpdate> UpdatesOf(PlanContext context, UpdatePackage package)
    {
        var path = PlanningSupport.ExpandPath(context, package.Path, out _) ?? package.Path.Trim();
        var files = UpdateClassifier.PackageExtensions.Contains(WinPath.GetExtension(path), StringComparer.OrdinalIgnoreCase)
            ? [path]
            : context.Inputs.IsAvailable && context.Inputs.DirectoryExists(path)
                ? UpdateClassifier.PackageExtensions.SelectMany(e => context.Inputs.EnumerateFiles(path, "*" + e, package.Recurse)).Order(StringComparer.OrdinalIgnoreCase)
                : (IEnumerable<string>)[];
        foreach (var file in files)
        {
            var info = UpdateClassifier.Classify(file, package.Kind);
            if (UpdateClassifier.AppliesTo(info.Kind, ImageTargetKind.Install) && !UpdateClassifier.IgnoredFileNames.Contains(info.FileName, StringComparer.OrdinalIgnoreCase))
            {
                string[] editions = context.Target?.Info is null ? [.. (package.Editions ?? []).Where(e => !string.IsNullOrWhiteSpace(e)).Select(e => e.Trim())] : [];
                yield return new ReferenceUpdate(info.Display, info.KbNumber, info.Kind == UpdateKind.Cumulative, UpdateStore.RevisionOf(file) ?? UpdateStore.RevisionOf(package.Path.Trim()), editions.Length == 0 ? null : editions);
            }
        }
    }

    /// <summary>
    /// Opérations de registre du preset ; pour une même valeur, la dernière écriture compte, et la suppression d'une clé remplie ensuite ne
    /// se compare pas.
    /// </summary>
    private static (IReadOnlyList<ReferenceOperation> Operations, Dictionary<string, string> Secrets, IReadOnlyList<RegistryOperation> Classes) Operations(PlanContext context)
    {
        var all = RegistryPlanner.OnlineOperations(context)
            .Select(o => (o.Path, o.Operation))
            .Concat((context.Preset.Languages?.KeepUnused == true ? InstalledLanguages.KeepUnused : []).Select(o => (Path: "languages.keepUnused", Operation: o)))
            .Select(o => (o.Path, o.Operation, Key: OfflineRegistryTranslator.NormalizeKey(o.Operation.Key) ?? o.Operation.Key.Trim('\\')))
            .ToList();
        var operations = new List<ReferenceOperation>();
        var secrets = new Dictionary<string, string>();
        var classes = new List<RegistryOperation>();
        for (var i = 0; i < all.Count; i++)
        {
            var (path, operation, key) = all[i];
            if (all.Skip(i + 1).Any(later => Replaces(later.Operation, later.Key, operation, key)))
            {
                continue;
            }

            var isLogo = path == "settings.oem" && operation.Name == "Logo";
            var id = "v" + operations.Count.ToString(CultureInfo.InvariantCulture);
            var isValue = operation.Kind == RegistryOperationKind.SetValue;
            if (!operation.HidesData && OfflineRegistryTranslator.TranslateKey(key, forwardSlashIsSeparator: false).Destination == RegistryKeyDestination.UserClassesAtFirstLogon)
            {
                classes.Add(operation.CopyWithKey(key));
            }

            var bytes = isValue ? Convert.ToHexStringLower(RegistryValueEncoder.Encode(operation.Type, operation.Data)) : null;
            if (operation.HidesData && bytes is not null)
            {
                secrets[id] = bytes;
            }

            operations.Add(new ReferenceOperation
            {
                Id = id,
                Setting = isLogo ? "Logo OEM" : Setting(context.Preset, path, operation, key),
                Kind = operation.Kind switch
                {
                    RegistryOperationKind.DeleteKey => "deleteKey",
                    RegistryOperationKind.DeleteValue => "deleteValue",
                    RegistryOperationKind.CreateKey => "createKey",
                    _ => "setValue",
                },
                Key = key,
                Name = operation.Name ?? string.Empty,
                Type = isValue ? RegistryValueEncoder.NativeType(operation.Type) : 0,
                Bytes = operation.HidesData ? null : bytes,
                Text = !isValue || operation.HidesData ? null : Text(operation, bytes!),
                IfKey = operation.OnlyIfKeyExists,
                File = isLogo ? RegistryPlanner.OemLogoImagePath : null,
                Hidden = isValue && operation.HidesData,
            });
        }

        return (operations, secrets, classes);
    }

    private static bool Replaces(RegistryOperation later, string laterKey, RegistryOperation earlier, string key)
    {
        var same = laterKey.Equals(key, StringComparison.OrdinalIgnoreCase);
        return (later.Kind, earlier.Kind) switch
        {
            (RegistryOperationKind.DeleteKey, _) => same || key.StartsWith(laterKey + "\\", StringComparison.OrdinalIgnoreCase),
            (RegistryOperationKind.SetValue or RegistryOperationKind.CreateKey, RegistryOperationKind.DeleteKey) => same || laterKey.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase),
            (RegistryOperationKind.SetValue or RegistryOperationKind.DeleteValue, RegistryOperationKind.SetValue or RegistryOperationKind.DeleteValue) =>
                same && string.Equals(later.Name ?? string.Empty, earlier.Name ?? string.Empty, StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    /// <summary>Nom du réglage dont vient une opération.</summary>
    private static string Setting(Preset preset, string path, RegistryOperation operation, string key)
    {
        var at = path.IndexOf('[', StringComparison.Ordinal);
        var index = at > 0 && int.TryParse(path[(at + 1)..path.IndexOf(']', StringComparison.Ordinal)], NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : -1;
        return (at < 0 ? path : path[..at]) switch
        {
            "registry.tweaks" when index >= 0 => TweakCatalog.Default.Find(preset.Registry.Tweaks[index])?.Name ?? preset.Registry.Tweaks[index],
            "registry.regFiles" when index >= 0 => WinPath.GetFileName(preset.Registry.RegFiles[index]),
            "components.removeBundles" => BundleExpansion.NameOf(operation),
            "settings.oem" => "Informations OEM",
            "settings.startFolders" => "Dossiers du menu Démarrer",
            "components.blockAppsReturn" => "Retour des applications bloqué",
            "languages.keepUnused" => "Langues inutilisées conservées",
            _ => string.IsNullOrEmpty(operation.Name) ? key : $"{key} : {operation.Name}",
        };
    }

    /// <summary>Même texte que <c>ConvertTo-NtlValueText</c>.</summary>
    private static string Text(RegistryOperation operation, string bytes) => operation.Type switch
    {
        RegistryValueType.DWord => uint.Parse(Reverse(bytes), NumberStyles.HexNumber, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
        RegistryValueType.String or RegistryValueType.ExpandString => operation.Data ?? string.Empty,
        RegistryValueType.MultiString => string.Join('\n', RegistryValueEncoder.SplitMultiString(operation.Data)),
        _ => bytes,
    };

    private static string Reverse(string bytes) => string.Concat(bytes.Chunk(2).Reverse().Select(c => new string(c)));
}
