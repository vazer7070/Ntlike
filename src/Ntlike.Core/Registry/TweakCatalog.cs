using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Ntlike.Core.Catalog;
using Ntlike.Core.Imaging;
using Ntlike.Core.Serialization;

namespace Ntlike.Core.Registry;

/// <summary>
/// Réglage du catalogue intégré (<c>Catalog/Data/tweaks.json</c>) : opérations de registre exprimées avec des chemins
/// « en ligne » (traduits vers l'image par <see cref="OfflineRegistryTranslator"/>), restrictions et variantes par
/// édition, partie à exécuter en ligne (SetupComplete) et indicateurs pour l'interface.
/// </summary>
public sealed class TweakEntry : CatalogEntry
{
    /// <summary>Opérations par défaut (variante sûre, valable pour toutes les éditions visées).</summary>
    public List<RegistryOperation> Operations { get; set; } = new();

    /// <summary>
    /// Éditions sur lesquelles le réglage s'applique (familles de <see cref="WindowsEditions"/> ou EditionId exacts) ;
    /// vide = toutes. Sur une autre édition connue, le réglage est ignoré avec un avertissement.
    /// </summary>
    public List<string> Editions { get; set; } = new();

    /// <summary>
    /// Variantes par édition, évaluées dans l'ordre : la première qui correspond à l'édition remplace <see cref="Operations"/>.
    /// Si l'édition est inconnue, la variante par défaut (sûre) est appliquée avec un avertissement.
    /// </summary>
    public List<TweakVariant> Variants { get; set; } = new();

    /// <summary>
    /// Valeur protégée par UCPD (User Choice Protection Driver, 24H2+) : l'export PowerShell (reg.exe, processus filtré) est
    /// bloqué sur un hôte concerné ; l'écriture native de NTLike (processus non filtré) est prévue pour y parvenir, sans
    /// vérification à ce jour.
    /// </summary>
    public bool UcpdProtected { get; set; }

    /// <summary>
    /// Partie à exécuter sur le poste installé (Windows PowerShell 5.1, en SYSTEM, par le script de post-installation),
    /// ex. activation d'un groupe de règles de pare-feu. Peut utiliser les fonctions de <c>PayloadConventions</c>.
    /// </summary>
    public string? SetupCompleteScript { get; set; }

    /// <summary>Identifiants de réglages incompatibles (le dernier appliqué l'emporte).</summary>
    public List<string> Conflicts { get; set; } = new();

    /// <summary>Fait partie de la sélection recommandée proposée par l'interface.</summary>
    public bool Recommended { get; set; }

    /// <summary>Mise en garde affichée (avertissement de planification) chaque fois que le réglage est appliqué.</summary>
    public string? ApplyWarning { get; set; }

    /// <summary>
    /// Valeurs que Windows a sans le réglage, quand il ne suffit pas de supprimer celles que le réglage écrit
    /// (<see cref="GetRevertOperations"/>).
    /// </summary>
    public List<RegistryOperation> Revert { get; set; } = new();

    /// <summary>Le réglage ne peut pas être annulé dans l'image (clé supprimée, valeur d'origine inconnue).</summary>
    public bool Irreversible { get; set; }

    /// <summary>Origine de l'information (documentation, modèle d'administration, projet) ; non affichée.</summary>
    public string? Source { get; set; }

    /// <summary>
    /// Vrai si une opération vise <c>HKCU\Software\Classes</c> (UsrClass.dat, absent hors ligne) : cette partie est
    /// appliquée par un script à la première ouverture de session de chaque utilisateur.
    /// </summary>
    [JsonIgnore]
    public bool UserClasses => AllOperations().Any(o => OfflineRegistryTranslator.IsUserClassesKey(o.Key));

    /// <summary>Vrai si le réglage comporte une partie exécutée en ligne (<see cref="SetupCompleteScript"/>).</summary>
    [JsonIgnore]
    public bool HasOnlinePart => !string.IsNullOrWhiteSpace(SetupCompleteScript);

    /// <summary>Opérations de toutes les variantes (par défaut puis variantes).</summary>
    public IEnumerable<RegistryOperation> AllOperations() => Operations.Concat(Variants.SelectMany(v => v.Operations));

    /// <summary>
    /// Opérations qui remettent les valeurs de Windows : celles de <see cref="Revert"/>, puis la suppression des autres valeurs
    /// écrites et des clés créées. Vide si le réglage est irréversible.
    /// </summary>
    public IReadOnlyList<RegistryOperation> GetRevertOperations()
    {
        if (Irreversible)
        {
            return [];
        }

        var result = new List<RegistryOperation>(Revert);
        foreach (var operation in AllOperations().Where(o => !result.Any(r => Covers(r, o))))
        {
            switch (operation.Kind)
            {
                case RegistryOperationKind.SetValue:
                    result.Add(new RegistryOperation { Kind = RegistryOperationKind.DeleteValue, Key = operation.Key, Name = operation.Name });
                    break;
                case RegistryOperationKind.CreateKey:
                    result.Add(RegistryOperation.DeleteKey(operation.Key));
                    break;
                default:
                    return [];
            }
        }

        return result;

        static bool Covers(RegistryOperation revert, RegistryOperation operation) =>
            revert.Kind == RegistryOperationKind.DeleteKey
                ? (operation.Key + "\\").StartsWith(revert.Key + "\\", StringComparison.OrdinalIgnoreCase)
                : revert.Key.Equals(operation.Key, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(revert.Name ?? string.Empty, operation.Name ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Détermine si le réglage s'applique à une image et quelles opérations écrire.</summary>
    /// <param name="build">Build de l'image (null = inconnue : pas de filtrage).</param>
    /// <param name="info">Informations d'édition (null = inconnues).</param>
    public TweakResolution Resolve(int? build, WimImageInfo? info)
    {
        if (!AppliesToBuild(build))
        {
            return new TweakResolution { Entry = this, Applicability = TweakApplicability.BuildNotSupported };
        }

        var editionUnknown = false;
        if (Editions.Count > 0)
        {
            switch (WindowsEditions.MatchesAny(Editions, info))
            {
                case false:
                    return new TweakResolution { Entry = this, Applicability = TweakApplicability.EditionNotSupported };
                case null:
                    editionUnknown = true;
                    break;
            }
        }

        TweakVariant? chosen = null;
        foreach (var variant in Variants)
        {
            var match = WindowsEditions.MatchesAny(variant.Editions, info);
            if (match is null)
            {
                editionUnknown = true;
                break;
            }

            if (match == true)
            {
                chosen = variant;
                break;
            }
        }

        return new TweakResolution
        {
            Entry = this,
            Applicability = TweakApplicability.Applicable,
            Variant = chosen,
            Operations = chosen?.Operations ?? Operations,
            EditionUnknown = editionUnknown,
        };
    }
}

/// <summary>Variante d'un réglage pour certaines éditions (ex. <c>AllowTelemetry=0</c> sur Enterprise/Education/Server).</summary>
public sealed class TweakVariant
{
    /// <summary>Éditions concernées (familles de <see cref="WindowsEditions"/> ou EditionId exacts), non vide.</summary>
    public List<string> Editions { get; set; } = new();

    /// <summary>Opérations de la variante (remplacent celles par défaut).</summary>
    public List<RegistryOperation> Operations { get; set; } = new();

    /// <summary>Remarque (français).</summary>
    public string? Notes { get; set; }
}

/// <summary>Applicabilité d'un réglage à une image.</summary>
public enum TweakApplicability
{
    Applicable,

    /// <summary>Hors de l'intervalle <see cref="CatalogEntry.MinBuild"/>–<see cref="CatalogEntry.MaxBuild"/>.</summary>
    BuildNotSupported,

    /// <summary>Édition connue et absente de <see cref="TweakEntry.Editions"/>.</summary>
    EditionNotSupported,
}

/// <summary>Résultat de <see cref="TweakEntry.Resolve"/>.</summary>
public sealed class TweakResolution
{
    /// <summary>Réglage résolu.</summary>
    public required TweakEntry Entry { get; init; }

    /// <summary>Applicabilité à la build et à l'édition ciblées.</summary>
    public TweakApplicability Applicability { get; init; }

    /// <summary>Opérations à écrire (chemins en ligne) ; vide si le réglage ne s'applique pas.</summary>
    public IReadOnlyList<RegistryOperation> Operations { get; init; } = [];

    /// <summary>Variante retenue ; null = opérations par défaut.</summary>
    public TweakVariant? Variant { get; init; }

    /// <summary>L'édition n'a pas pu être déterminée : variante sûre appliquée ou restriction non vérifiée.</summary>
    public bool EditionUnknown { get; init; }

    /// <summary>Vrai si le réglage s'applique (opérations à écrire).</summary>
    public bool IsApplicable => Applicability == TweakApplicability.Applicable;
}

/// <summary>
/// Catalogue des réglages de registre (<c>tweaks.json</c>, ressource intégrée). Les identifiants sont stables (référencés
/// par les presets) ; le chargement valide l'ensemble (identifiants uniques, opérations non vides et traduisibles,
/// éditions et conflits cohérents).
/// </summary>
public sealed partial class TweakCatalog
{
    /// <summary>Nom du fichier de catalogue intégré.</summary>
    public const string FileName = "tweaks.json";

    private static readonly Lazy<TweakCatalog> DefaultCatalog = new(() => FromJson(EmbeddedCatalog.ReadText(FileName)));

    private readonly Dictionary<string, TweakEntry> _byId;

    /// <summary>Crée un catalogue après validation.</summary>
    /// <exception cref="InvalidDataException">Le catalogue est invalide (liste des problèmes dans le message).</exception>
    public TweakCatalog(IEnumerable<TweakEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var list = entries.ToList();
        var problems = Validate(list);
        if (problems.Count > 0)
        {
            throw new InvalidDataException("Catalogue de réglages invalide :" + Environment.NewLine + string.Join(Environment.NewLine, problems));
        }

        Entries = list;
        _byId = list.ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Catalogue intégré (chargé et validé au premier accès).</summary>
    public static TweakCatalog Default => DefaultCatalog.Value;

    /// <summary>
    /// Identifiants canoniques garantis par le catalogue intégré (référencés par les autres modules et les presets d'exemple).
    /// </summary>
    public static IReadOnlyList<string> CanonicalIds { get; } =
    [
        "privacy.disable-telemetry",
        "privacy.disable-advertising-id",
        "privacy.disable-tailored-experiences",
        "privacy.disable-activity-history",
        "privacy.disable-location",
        "privacy.disable-feedback",
        "consumer.disable-consumer-features",
        "consumer.disable-content-delivery",
        "consumer.disable-start-recommendations",
        "consumer.disable-lockscreen-tips",
        "ai.disable-copilot",
        "ai.disable-recall",
        "shell.disable-widgets",
        "shell.disable-web-search",
        "shell.taskbar-align-left",
        "shell.hide-task-view",
        "shell.show-file-extensions",
        "shell.show-hidden-files",
        "shell.classic-context-menu",
        "shell.disable-chat-icon",
        "onedrive.disable-setup",
        "edge.disable-first-run",
        "edge.disable-desktop-shortcut",
        "system.prevent-device-encryption",
        "system.enable-long-paths",
        "system.disable-fast-startup",
        "system.disable-hibernation",
        "system.disable-reserved-storage",
        "update.exclude-drivers",
        "update.disable-auto-reboot",
        "oobe.bypass-nro",
        "oobe.disable-privacy-experience",
        "remote.enable-rdp",
        "security.disable-smartscreen",
        "security.disable-uac",
    ];

    /// <summary>Réglages, dans l'ordre du fichier.</summary>
    public IReadOnlyList<TweakEntry> Entries { get; }

    /// <summary>Catégories distinctes, dans l'ordre d'apparition.</summary>
    public IReadOnlyList<string> Categories => Entries.Select(e => e.Category ?? string.Empty).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>Réglages recommandés.</summary>
    public IEnumerable<TweakEntry> Recommended => Entries.Where(e => e.Recommended);

    /// <summary>Réglage par identifiant (insensible à la casse), ou null.</summary>
    public TweakEntry? Find(string? id) =>
        id is not null && _byId.TryGetValue(id.Trim(), out var entry) ? entry : null;

    /// <summary>Vrai si l'identifiant désigne un réglage du catalogue (insensible à la casse).</summary>
    public bool Contains(string? id) => Find(id) is not null;

    /// <summary>Charge un catalogue JSON (<c>{ "schemaVersion": 1, "tweaks": [ … ] }</c>) et le valide.</summary>
    /// <exception cref="InvalidDataException">JSON invalide ou catalogue incohérent.</exception>
    public static TweakCatalog FromJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        TweakCatalogDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<TweakCatalogDocument>(json, NtlikeJson.Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Catalogue de réglages illisible : {ex.Message}", ex);
        }

        if (document?.Tweaks is null)
        {
            throw new InvalidDataException("Catalogue de réglages vide ou sans propriété « tweaks ».");
        }

        return new TweakCatalog(document.Tweaks);
    }

    /// <summary>Problèmes d'un ensemble de réglages (français) ; vide si le catalogue est valide.</summary>
    public static IReadOnlyList<string> Validate(IReadOnlyCollection<TweakEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var problems = new List<string>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var label = string.IsNullOrWhiteSpace(entry.Id) ? "(sans identifiant)" : entry.Id;
            if (string.IsNullOrWhiteSpace(entry.Id) || !IdPattern().IsMatch(entry.Id))
            {
                problems.Add($"{label} : identifiant invalide (attendu : minuscules, chiffres, tirets et points, ex. privacy.disable-telemetry).");
            }
            else if (!ids.Add(entry.Id))
            {
                problems.Add($"{label} : identifiant en double.");
            }

            if (string.IsNullOrWhiteSpace(entry.Name))
            {
                problems.Add($"{label} : nom manquant.");
            }

            if (string.IsNullOrWhiteSpace(entry.Category))
            {
                problems.Add($"{label} : catégorie manquante.");
            }

            if (!Enum.IsDefined(entry.Risk))
            {
                problems.Add($"{label} : niveau de risque inconnu.");
            }

            if (entry.MinBuild is { } min && entry.MaxBuild is { } max && min > max)
            {
                problems.Add($"{label} : MinBuild ({min}) supérieure à MaxBuild ({max}).");
            }

            if (entry.Operations.Count == 0)
            {
                problems.Add($"{label} : aucune opération.");
            }

            ValidateOperations(label, "opérations", entry.Operations, problems);
            ValidateOperations(label, "annulation", entry.Revert, problems);
            if (!entry.Irreversible && entry.Operations.Count > 0 && entry.GetRevertOperations().Count == 0)
            {
                problems.Add($"{label} : annulation manquante.");
            }

            ValidateEditions(label, "éditions", entry.Editions, problems, allowEmpty: true);

            for (var i = 0; i < entry.Variants.Count; i++)
            {
                var variant = entry.Variants[i];
                var where = $"variante {i + 1}";
                if (variant.Operations.Count == 0)
                {
                    problems.Add($"{label} : {where} sans opération.");
                }

                ValidateOperations(label, where, variant.Operations, problems);
                ValidateEditions(label, where, variant.Editions, problems, allowEmpty: false);
            }

            if (entry.SetupCompleteScript is { } script && string.IsNullOrWhiteSpace(script))
            {
                problems.Add($"{label} : script SetupComplete vide.");
            }
        }

        foreach (var entry in entries)
        {
            foreach (var conflict in entry.Conflicts)
            {
                if (string.Equals(conflict, entry.Id, StringComparison.OrdinalIgnoreCase))
                {
                    problems.Add($"{entry.Id} : un réglage ne peut pas être en conflit avec lui-même.");
                }
                else if (!ids.Contains(conflict))
                {
                    problems.Add($"{entry.Id} : conflit avec un réglage inconnu « {conflict} ».");
                }
            }
        }

        return problems;
    }

    private static void ValidateOperations(string label, string where, IReadOnlyList<RegistryOperation> operations, List<string> problems)
    {
        for (var i = 0; i < operations.Count; i++)
        {
            var operation = operations[i];
            if (operation is null)
            {
                problems.Add($"{label} : {where} n° {i + 1} nulle.");
                continue;
            }

            if (RegistryValueEncoder.Validate(operation) is { } error)
            {
                problems.Add($"{label} : {where} n° {i + 1} : {error}");
                continue;
            }

            var translation = OfflineRegistryTranslator.TranslateKey(operation.Key);
            if (!translation.IsSupported)
            {
                problems.Add($"{label} : {where} n° {i + 1} : {translation.Issue?.Message}");
            }
            else if (translation.Issue is not null)
            {
                problems.Add($"{label} : {where} n° {i + 1} : utiliser CurrentControlSet plutôt qu'un ControlSet00N explicite.");
            }
        }
    }

    private static void ValidateEditions(string label, string where, IReadOnlyList<string> editions, List<string> problems, bool allowEmpty)
    {
        if (!allowEmpty && editions.Count == 0)
        {
            problems.Add($"{label} : {where} sans édition.");
        }

        foreach (var edition in editions)
        {
            if (!WindowsEditions.IsValidToken(edition))
            {
                problems.Add($"{label} : {where} : édition invalide « {edition} ».");
            }
        }
    }

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*(\\.[a-z0-9]+(-[a-z0-9]+)*)*$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    private sealed class TweakCatalogDocument
    {
        public int SchemaVersion { get; set; }

        public List<TweakEntry>? Tweaks { get; set; }
    }
}
