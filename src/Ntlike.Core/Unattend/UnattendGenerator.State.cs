using System.Globalization;
using System.Xml.Linq;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Unattend;

/// <summary>
/// Libellés stables des secrets (ils servent de clé au cache des saisies de <see cref="SecretResolver"/> : un même secret
/// demandé par plusieurs générations n'est saisi qu'une fois).
/// </summary>
internal static class SecretPurposes
{
    public static string LocalAccount(string name) => $"Mot de passe du compte local « {name} »";

    public const string Administrator = "Mot de passe de l'administrateur intégré";

    public const string AutoLogon = "Mot de passe de connexion automatique";

    public const string DomainJoin = "Mot de passe du compte de jonction au domaine";

    public const string MachinePassword = "Mot de passe du compte ordinateur pré-créé";
}

public sealed partial class UnattendGenerator
{
    private const string WindowsPEPass = "windowsPE";
    private const string OfflineServicingPass = "offlineServicing";
    private const string GeneralizePass = "generalize";
    private const string SpecializePass = "specialize";
    private const string OobeSystemPass = "oobeSystem";

    /// <summary>Paramètres régionaux validés (null = élément omis).</summary>
    private sealed record LocaleSettings(string? UILanguage, string? InputLocale, string? SystemLocale, string? UserLocale, string? TimeZone);

    /// <summary>État d'une génération : composants par passe, problèmes, secrets et valeurs résolues une seule fois.</summary>
    private sealed class GenerationState
    {
        private readonly Dictionary<(string Pass, string Name), XElement> _components = new();
        private readonly ISecretResolver _secrets;
        private LocaleSettings? _locale;
        private bool _computerNameResolved;
        private string? _computerName;
        private bool _editionResolved;
        private (string Key, string Value)? _edition;
        private bool _productKeyResolved;
        private string? _productKey;

        public GenerationState(UnattendRequest request)
        {
            Request = request;
            Options = request.Options;
            Domain = request.Domain ?? new DomainJoinOptions();
            _secrets = request.Secrets ?? SecretResolver.Basic;

            var architecture = Options.Architecture ?? request.Architecture;
            if (architecture == ImageArchitecture.Unknown || !Enum.IsDefined(architecture))
            {
                Issues.Warn(
                    UnattendIssueCodes.ArchitectureUnknown,
                    "Architecture de l'image inconnue : les composants du fichier de réponses sont générés pour amd64.",
                    "unattend.architecture");
            }

            Architecture = UnattendXml.ArchitectureToken(architecture);
            TargetBuild = request.TargetImage?.Build ?? request.Build;
            var image = request.TargetImage;
            IsServer = image is not null
                && (image.IsServer || image.EditionId?.StartsWith("Server", StringComparison.OrdinalIgnoreCase) == true);
        }

        public UnattendRequest Request { get; }

        public UnattendOptions Options { get; }

        public DomainJoinOptions Domain { get; }

        public IssueSink Issues { get; } = new();

        /// <summary>Valeur de <c>processorArchitecture</c>.</summary>
        public string Architecture { get; }

        public int? TargetBuild { get; }

        /// <summary>Édition Windows Server (d'après l'image cible).</summary>
        public bool IsServer { get; }

        public string? EditionId => Request.TargetImage?.EditionId is { } id && !string.IsNullOrWhiteSpace(id) ? id.Trim() : null;

        public bool ContainsSecrets { get; private set; }

        /// <summary>Disposition de disque appliquée par la passe windowsPE (null = aucune).</summary>
        public DiskLayoutSpec? DiskLayout { get; set; }

        /// <summary>Nom fixe validé (mode <see cref="ComputerNameMode.Fixed"/>), pour les contrôles de cohérence.</summary>
        public string? FixedComputerName { get; private set; }

        public LocaleSettings Locale => _locale ??= ResolveLocale();

        /// <summary>Valeur de <c>ComputerName</c> (<c>*</c> = aléatoire) ; null = élément omis (nom demandé).</summary>
        public string? ComputerName
        {
            get
            {
                if (!_computerNameResolved)
                {
                    _computerName = ResolveComputerName();
                    _computerNameResolved = true;
                }

                return _computerName;
            }
        }

        /// <summary>Sélection de l'édition (<c>/IMAGE/INDEX</c> ou <c>/IMAGE/NAME</c>) du scénario MediaInstall.</summary>
        public (string Key, string Value)? EditionSelection
        {
            get
            {
                if (!_editionResolved)
                {
                    _edition = ResolveEdition();
                    _editionResolved = true;
                }

                return _edition;
            }
        }

        /// <summary>Clé de produit fournie, validée et normalisée (null = aucune ou invalide).</summary>
        public string? UserProductKey
        {
            get
            {
                if (!_productKeyResolved)
                {
                    _productKey = ResolveUserProductKey();
                    _productKeyResolved = true;
                }

                return _productKey;
            }
        }

        /// <summary>La machine est jointe au domaine avant l'OOBE (jonction par le fichier de réponses ou hors ligne).</summary>
        public bool JoinsDomainBeforeOobe => Domain.Mode is DomainJoinMode.Unattend or DomainJoinMode.OfflineBlob;

        public void MarkSecret() => ContainsSecrets = true;

        /// <summary>Composant d'une passe (créé au besoin ; les composants vides ne sont pas écrits).</summary>
        public XElement Component(string pass, string name)
        {
            if (!_components.TryGetValue((pass, name), out var component))
            {
                component = UnattendXml.Component(name, Architecture);
                _components.Add((pass, name), component);
            }

            return component;
        }

        /// <summary>
        /// Composant qui reçoit celui d'un fragment : celui de la passe, ou un composant distinct si le fragment vise une autre
        /// architecture. Un composant créé reprend les attributs du fragment.
        /// </summary>
        public XElement FragmentTarget(string pass, string name, string? architecture, XElement source)
        {
            var other = !string.IsNullOrWhiteSpace(architecture) && !architecture.Trim().Equals(Architecture, StringComparison.OrdinalIgnoreCase);
            var key = (pass, _components.Keys.FirstOrDefault(k => k.Pass == pass && k.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Name ?? name);
            if (other)
            {
                key.Item2 += "|" + architecture!.Trim().ToLowerInvariant();
            }

            if (!_components.TryGetValue(key, out var component))
            {
                component = UnattendXml.Component(name, other ? architecture!.Trim() : Architecture);
                foreach (var attribute in source.Attributes())
                {
                    component.SetAttributeValue(attribute.Name, attribute.Value);
                }

                _components.Add(key, component);
            }

            return component;
        }

        /// <summary>Résout un secret : (valeur, échec). Une valeur vide est rendue comme null ; un échec est signalé (NTL-SECRET-001).</summary>
        public (string? Value, bool Failed) Secret(SecretValue? secret, string purpose, string path)
        {
            if (secret is null)
            {
                return (null, false);
            }

            try
            {
                var value = _secrets.Resolve(secret, purpose);
                return (string.IsNullOrEmpty(value) ? null : value, false);
            }
            catch (SecretResolutionException ex)
            {
                Issues.Error("NTL-SECRET-001", ex.Message, path);
                return (null, true);
            }
        }

        /// <summary>Texte facultatif limité à <paramref name="maxLength"/> caractères (tronqué et signalé au-delà).</summary>
        public string? LimitedText(string? value, int maxLength, string path, string label)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            var text = value.Trim();
            if (text.Length <= maxLength)
            {
                return text;
            }

            Issues.Warn(
                UnattendIssueCodes.TextTooLong,
                $"{label} dépasse {maxLength} caractères : la valeur est tronquée.",
                path);
            return text[..maxLength];
        }

        /// <summary>
        /// Assemble le document : passes dans l'ordre d'exécution, composants triés par nom, éléments vides (sans attribut,
        /// enfant ni texte) retirés sauf <c>Key</c> et <c>Value</c>, composants devenus vides omis.
        /// </summary>
        public UnattendDocument Build()
        {
            // L'espace de noms par défaut est déclaré en premier, comme dans les exemples de la documentation Microsoft.
            var root = new XElement(UnattendXml.Ns + "unattend", new XAttribute("xmlns", UnattendXml.Ns.NamespaceName));
            var passes = new List<string>();
            foreach (var component in _components.Values)
            {
                UnattendXml.RemoveEmptyElements(component);
            }

            foreach (var pass in UnattendXml.PassOrder)
            {
                var components = _components
                    .Where(c => c.Key.Pass == pass && c.Value.HasElements)
                    .OrderBy(c => c.Key.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(c => c.Value)
                    .ToList();
                if (components.Count == 0)
                {
                    continue;
                }

                passes.Add(pass);
                root.Add(new XElement(UnattendXml.Ns + "settings", new XAttribute("pass", pass), components));
            }

            if (UnattendXml.CleanTree(root))
            {
                Issues.Warn(
                    UnattendIssueCodes.InvalidCharacters,
                    "Des caractères interdits dans un fichier XML (caractères de contrôle, sauts de ligne) ont été retirés de valeurs du fichier de réponses.",
                    "unattend");
            }

            var bytes = UnattendXml.Serialize(new XDocument(root));
            return new UnattendDocument(Request.Scenario, bytes, ContainsSecrets, passes, Issues.Issues.ToList());
        }

        private LocaleSettings ResolveLocale()
        {
            var ui = Language(Options.UILanguage, "unattend.uiLanguage", display: true);
            if (ui is not null && Request.TargetImage is { Languages.Count: > 0 } image)
            {
                var installed = image.Languages
                    .Where(l => !string.IsNullOrWhiteSpace(l))
                    .Select(l => l.Trim().Split(' ', '(')[0])
                    .Where(l => l.Length > 0)
                    .ToList();
                if (installed.Count > 0 && !installed.Contains(ui, StringComparer.OrdinalIgnoreCase))
                {
                    Issues.Warn(
                        UnattendIssueCodes.UiLanguageNotInImage,
                        $"La langue d'affichage « {ui} » n'est pas installée dans l'édition (langues : {string.Join(", ", installed)}) : ajoutez le module linguistique ou choisissez une langue installée.",
                        "unattend.uiLanguage");
                }
            }

            return new LocaleSettings(
                ui,
                InputLocale(Options.InputLocale),
                Language(Options.SystemLocale, "unattend.systemLocale", display: false),
                Language(Options.UserLocale, "unattend.userLocale", display: false),
                TimeZoneId(Options.TimeZone));
        }

        private string? Language(string? value, string path, bool display)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            var tag = value.Trim();
            if (UnattendValidation.CheckLanguageTag(tag) is { } error)
            {
                Issues.Error(UnattendIssueCodes.LanguageInvalid, $"Langue invalide : {error} ; l'élément est omis.", path);
                return null;
            }

            var entry = LocaleCatalog.Find(tag);
            if (entry is null)
            {
                Issues.Warn(
                    UnattendIssueCodes.LanguageUnknown,
                    $"Langue « {tag} » absente du catalogue des langues : vérifiez qu'elle est prise en charge par Windows.",
                    path);
                return tag;
            }

            if (display && !entry.IsDisplayLanguage)
            {
                Issues.Warn(
                    UnattendIssueCodes.UiLanguageNotDisplayLanguage,
                    $"« {entry.Tag} » n'est pas une langue d'affichage de Windows : UILanguage doit désigner un module linguistique (ex. fr-FR).",
                    path);
            }

            return entry.Tag;
        }

        private string? InputLocale(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            var text = value.Trim();
            if (UnattendValidation.CheckInputLocale(text) is { } error)
            {
                Issues.Error(UnattendIssueCodes.InputLocaleInvalid, $"Disposition de clavier invalide : {error} ; l'élément est omis.", "unattend.inputLocale");
                return null;
            }

            var parts = text.Split(';').Select(p => p.Trim());
            return string.Join(";", parts.Select(p => p.Length == 13 && p[4] == ':' ? p.ToLowerInvariant() : p));
        }

        private string? TimeZoneId(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            var id = value.Trim();
            var entry = TimeZoneCatalog.Find(id);
            if (entry is null)
            {
                Issues.Warn(
                    UnattendIssueCodes.TimeZoneUnknown,
                    $"Fuseau horaire « {id} » inconnu : indiquez un identifiant Windows (ex. Romance Standard Time, liste : tzutil /l).",
                    "unattend.timeZone");
                return id;
            }

            return entry.WindowsId;
        }

        private string? ResolveComputerName()
        {
            if (ComputerNameOption.Check(Options) is { } issue)
            {
                Issues.Add(issue);
                return "*";
            }

            switch (Options.ComputerNameMode)
            {
                case ComputerNameMode.Random:
                    return "*";

                case ComputerNameMode.Fixed:
                    FixedComputerName = Options.ComputerName!.Trim();
                    return FixedComputerName;

                case ComputerNameMode.Prompt:
                    Issues.Info(
                        UnattendIssueCodes.ComputerNamePrompt,
                        "Nom de l'ordinateur non imposé : selon la version de Windows, l'OOBE le demande ou Windows génère un nom aléatoire.",
                        "unattend.computerNameMode");
                    return null;

                case ComputerNameMode.Pattern:
                    Issues.Info(
                        UnattendIssueCodes.ComputerNamePattern,
                        $"Nom calculé après l'installation selon le modèle « {Options.ComputerName!.Trim()} » : un nom aléatoire (*) est utilisé pendant l'installation.",
                        "unattend.computerName");
                    return "*";

                default:
                    Issues.Error(
                        UnattendIssueCodes.ComputerNameInvalid,
                        $"Mode de nommage inconnu ({Options.ComputerNameMode}) : un nom aléatoire (*) est utilisé.",
                        "unattend.computerNameMode");
                    return "*";
            }
        }

        private (string Key, string Value)? ResolveEdition()
        {
            if (Request.UseResolvedEdition)
            {
                if (Request.InstallImageIndex is >= 1)
                {
                    return ("/IMAGE/INDEX", Request.InstallImageIndex.Value.ToString(CultureInfo.InvariantCulture));
                }

                return string.IsNullOrWhiteSpace(Request.InstallImageName) ? null : ("/IMAGE/NAME", Request.InstallImageName.Trim());
            }

            if (Options.EditionIndex is not null && !string.IsNullOrWhiteSpace(Options.EditionName))
            {
                Issues.Warn(
                    UnattendIssueCodes.EditionIndexAndName,
                    "L'édition est sélectionnée à la fois par index et par nom : l'index est utilisé.",
                    "unattend.editionName");
            }

            var index = Request.InstallImageIndex ?? Options.EditionIndex;
            if (index is not null)
            {
                if (index >= 1)
                {
                    return ("/IMAGE/INDEX", index.Value.ToString(CultureInfo.InvariantCulture));
                }

                Issues.Error(
                    UnattendIssueCodes.EditionIndexInvalid,
                    $"Index d'édition invalide ({index}) : il doit être supérieur ou égal à 1.",
                    "unattend.editionIndex");
            }

            var name = Request.InstallImageName ?? Options.EditionName;
            return string.IsNullOrWhiteSpace(name) ? null : ("/IMAGE/NAME", name.Trim());
        }

        private string? ResolveUserProductKey()
        {
            var raw = Options.ProductKey;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            if (UnattendValidation.CheckProductKey(raw) is { } error)
            {
                Issues.Error(UnattendIssueCodes.ProductKeyInvalid, $"Clé de produit invalide : {error} ; elle est ignorée.", "unattend.productKey");
                return null;
            }

            var key = UnattendValidation.NormalizeProductKey(raw);
            var entry = ProductKeyCatalog.FindByKey(key);
            if (entry is null)
            {
                if (Request.Scenario == UnattendScenario.WdsClient)
                {
                    Issues.Warn(
                        UnattendIssueCodes.WdsProductKey,
                        "La clé de produit n'est pas écrite dans le fichier de réponses du client WDS, lisible par les postes du réseau sans authentification "
                        + "(CVE-2026-0386) : indiquez-la dans le fichier de réponses de l'image ou activez Windows après le déploiement.",
                        "unattend.productKey");
                    return null;
                }

                // Clé non publiée (MAK, commerciale) : le fichier devient sensible.
                MarkSecret();
            }
            else if (EditionId is { } editionId && entry.EditionIds.Count > 0
                && !entry.EditionIds.Contains(editionId, StringComparer.OrdinalIgnoreCase))
            {
                Issues.Warn(
                    UnattendIssueCodes.ProductKeyEditionMismatch,
                    $"La clé de produit est la clé KMS publiée pour « {entry.Name} », qui ne correspond pas à l'édition cible ({editionId}).",
                    "unattend.productKey");
            }

            return key;
        }
    }
}
