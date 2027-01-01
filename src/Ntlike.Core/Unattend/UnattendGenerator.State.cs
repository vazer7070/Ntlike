using System.Globalization;
using System.Xml.Linq;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Domain;
using Ntlike.Core.Files;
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
        private bool _setupKeyResolved;
        private string? _setupKey;
        private bool _mediaKeyResolved;
        private string? _mediaKey;

        public GenerationState(UnattendRequest request)
        {
            Request = request;
            Options = request.Options;
            Domain = DomainPlanner.EffectiveJoin(request.Options, request.Domain ?? new DomainJoinOptions());
            _secrets = request.Secrets ?? SecretResolver.Basic;

            var architecture = Options.Architecture ?? request.Architecture;
            if (architecture == ImageArchitecture.Unknown || !Enum.IsDefined(architecture))
            {
                Issues.Warn(
                    UnattendIssueCodes.ArchitectureUnknown,
                    "Architecture de l'image inconnue : fichier de réponses produit pour amd64.",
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

        /// <summary>Installation par la règle du disque, à la place de <see cref="DiskLayout"/> (null = aucune).</summary>
        public SetupDiskSettings? SetupDisk { get; set; }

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
                    _productKey = ResolveProductKey(Options.ProductKey, "unattend.productKey");
                    _productKeyResolved = true;
                }

                return _productKey;
            }
        }

        /// <summary>Clé écrite dans <c>PID.txt</c>, que l'installation de Windows lit sur le support (null = aucune ou invalide).</summary>
        public string? SetupProductKey
        {
            get
            {
                if (!_setupKeyResolved)
                {
                    _setupKey = ResolveProductKey(Request.Media?.SetupProductKey, "media.setupProductKey");
                    _setupKeyResolved = true;
                }

                return _setupKey;
            }
        }

        /// <summary>
        /// Clé d'une installation depuis un support : celle du fichier de réponses ; celle de <c>PID.txt</c> si la règle du disque prend la
        /// place de l'installation de Windows ; sinon la clé KMS publiée (GVLK) d'une édition serveur sélectionnée.
        /// </summary>
        public string? MediaProductKey
        {
            get
            {
                if (!_mediaKeyResolved)
                {
                    _mediaKey = UserProductKey ?? (SetupDisk is null ? null : SetupProductKey) ?? ResolveGvlk();
                    _mediaKeyResolved = true;
                }

                return _mediaKey;
            }
        }

        /// <summary>La machine est jointe au domaine avant l'OOBE (jonction par le fichier de réponses ou hors ligne).</summary>
        public bool JoinsDomainBeforeOobe => Domain.Mode is DomainJoinMode.Unattend or DomainJoinMode.OfflineBlob;

        public void MarkSecret() => ContainsSecrets = true;

        /// <summary>Éléments des fragments placés directement sous <c>unattend</c>.</summary>
        public List<XElement> RootElements { get; } = [];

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

        /// <summary>Retire un composant d'une passe ; sans architecture, toutes ses architectures.</summary>
        public void RemoveComponent(string pass, string name, string? architecture)
        {
            var other = architecture?.Trim().ToLowerInvariant();
            foreach (var key in _components.Keys.Where(k => k.Pass == pass).ToList())
            {
                var parts = key.Name.Split('|');
                if (parts[0].Equals(name, StringComparison.OrdinalIgnoreCase)
                    && (string.IsNullOrEmpty(other) || (parts.Length > 1 ? parts[1] : Architecture).Equals(other, StringComparison.OrdinalIgnoreCase)))
                {
                    _components.Remove(key);
                }
            }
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
                $"{ShortText.Cut(label, 60)} : coupé à {maxLength} caractères.",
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
                    "Des caractères interdits en XML ont été retirés du fichier de réponses.",
                    "unattend",
                    detail: "Caractères de contrôle et sauts de ligne.");
            }

            // « servicing » précède les passes ; les autres blocs, que Windows ignore, les suivent.
            root.AddFirst(RootElements.Where(e => e.Name == UnattendXml.Ns + "servicing"));
            root.Add(RootElements.Where(e => e.Name != UnattendXml.Ns + "servicing"));

            if (SetupDisk is { } disk)
            {
                root.Add(SetupDiskScript.Extensions(disk with { HasOfflineServicing = passes.Contains(OfflineServicingPass) }));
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
                        $"La langue d'affichage {ui} n'est pas dans l'édition : ajoutez son module linguistique.",
                        "unattend.uiLanguage",
                        detail: $"Langues de l'édition : {string.Join(", ", installed)}.");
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
                Issues.Error(UnattendIssueCodes.LanguageInvalid, $"Langue ignorée : {error}.", path);
                return null;
            }

            var entry = LocaleCatalog.Find(tag);
            if (entry is null)
            {
                Issues.Warn(
                    UnattendIssueCodes.LanguageUnknown,
                    $"Langue inconnue : {ShortText.Quote(tag)}.",
                    path);
                return tag;
            }

            if (display && !entry.IsDisplayLanguage)
            {
                Issues.Warn(
                    UnattendIssueCodes.UiLanguageNotDisplayLanguage,
                    $"{ShortText.Quote(entry.Tag)} n'est pas une langue d'affichage de Windows (ex. fr-FR).",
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
                Issues.Error(UnattendIssueCodes.InputLocaleInvalid, $"Clavier ignoré : {error}.", "unattend.inputLocale");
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
                    $"Fuseau horaire inconnu : {ShortText.Quote(id)} (ex. Romance Standard Time).",
                    "unattend.timeZone",
                    detail: "Liste : tzutil /l.");
                return id;
            }

            return entry.WindowsId;
        }

        private string? ResolveComputerName()
        {
            if (ComputerNameOption.Check(Options) is { } issue)
            {
                Issues.Add(issue);
                if (Options.ComputerNameMode != ComputerNameMode.Prompt)
                {
                    return "*";
                }
            }

            switch (Options.ComputerNameMode)
            {
                case ComputerNameMode.Random:
                    return "*";

                case ComputerNameMode.Fixed:
                    FixedComputerName = Options.ComputerName!.Trim();
                    return FixedComputerName;

                case ComputerNameMode.Prompt:
                    if (!Request.HasNameScript)
                    {
                        Issues.Warn(
                            UnattendIssueCodes.ComputerNamePrompt,
                            "Le nom n'est demandé que par une image faite avec ce preset ; ailleurs, il est aléatoire.",
                            "unattend.computerNameMode");
                    }

                    return "*";

                case ComputerNameMode.Pattern:
                    Issues.Info(
                        UnattendIssueCodes.ComputerNamePattern,
                        $"Le nom {ShortText.Quote(Options.ComputerName)} est calculé après l'installation ; un nom aléatoire sert d'ici là.",
                        "unattend.computerName");
                    return "*";

                default:
                    Issues.Error(
                        UnattendIssueCodes.ComputerNameInvalid,
                        $"Nommage inconnu ({Options.ComputerNameMode}) : un nom aléatoire est utilisé.",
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
                    "L'édition est indiquée par index et par nom : l'index est utilisé.",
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
                    $"Édition n° {index} : 1 ou plus attendu.",
                    "unattend.editionIndex");
            }

            var name = Request.InstallImageName ?? Options.EditionName;
            return string.IsNullOrWhiteSpace(name) ? null : ("/IMAGE/NAME", name.Trim());
        }

        private string? ResolveGvlk()
        {
            if (!Options.AutoProductKey || EditionSelection is null || !IsServer || ProductKeyCatalog.FindGvlk(EditionId, TargetBuild) is not { } gvlk)
            {
                return null;
            }

            Issues.Info(
                UnattendIssueCodes.GenericKeyInserted,
                $"Clé KMS publique ajoutée pour {ShortText.Quote(gvlk.Name)} : activez par un serveur KMS ou avec votre clé.",
                "unattend.productKey");
            return gvlk.Key;
        }

        private string? ResolveProductKey(string? raw, string path)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            if (UnattendValidation.CheckProductKey(raw) is { } error)
            {
                Issues.Error(UnattendIssueCodes.ProductKeyInvalid, $"Clé de produit invalide : {error}.", path);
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
                        "La clé de produit n'est pas écrite dans le fichier du client WDS, lisible par tout le réseau.",
                        "unattend.productKey",
                        detail: "Mettez-la dans le fichier de réponses de l'image, ou activez Windows après le déploiement (CVE-2026-0386).");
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
                    $"La clé de produit est celle de {ShortText.Quote(entry.Name)}, pas de l'édition traitée ({editionId}).",
                    path);
            }

            return key;
        }
    }
}
