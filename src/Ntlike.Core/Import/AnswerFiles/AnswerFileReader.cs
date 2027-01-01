using System.Text;
using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Import;

/// <summary>
/// Lit un fichier de réponses (WSIM, NTLite, générateur en ligne, NTLike…) sans rien en perdre. Les réglages connus vont dans leur
/// champ ; le fichier que NTLike écrirait alors est comparé à l'original, et tout ce qui les sépare est gardé en fragments. Le
/// fichier est enfin regénéré et comparé une dernière fois : ce qui reste différent est dans <see cref="AnswerFileImport.Differences"/>.
/// </summary>
public static partial class AnswerFileReader
{
    private const string Setup = "Microsoft-Windows-Setup";
    private const string Shell = "Microsoft-Windows-Shell-Setup";
    private const string International = "Microsoft-Windows-International-Core";
    private const string Join = "Microsoft-Windows-UnattendedJoin";
    private const string WindowsPE = "windowsPE";
    private const string OfflineServicing = "offlineServicing";
    private const string Generalize = "generalize";
    private const string Specialize = "specialize";
    private const string OobeSystem = "oobeSystem";

    /// <summary>Texte que Windows écrit à la place d'un mot de passe dans les copies de <c>Panther</c>.</summary>
    private const string ErasedPassword = "*SENSITIVE*DATA*DELETED*";

    /// <summary>Le texte a la forme d'un fichier de réponses.</summary>
    public static bool IsAnswerFile(string text)
    {
        try
        {
            AnswerFileModel.Parse(text);
            return true;
        }
        catch (Exception ex) when (ex is XmlException or ImportException)
        {
            return false;
        }
    }

    /// <summary>Lit les octets d'un fichier : l'encodage est celui de sa marque ou de sa déclaration XML.</summary>
    /// <exception cref="ImportException">Le contenu n'est pas un fichier de réponses.</exception>
    public static AnswerFileImport Read(byte[] content, AnswerFileImportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        return Read(ImportText.Decode(content), options);
    }

    /// <summary>Lit le texte d'un fichier de réponses.</summary>
    /// <exception cref="ImportException">Le contenu n'est pas un fichier de réponses.</exception>
    public static AnswerFileImport Read(string text, AnswerFileImportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        AnswerFileModel original;
        try
        {
            original = AnswerFileModel.Parse(text);
        }
        catch (XmlException ex)
        {
            throw new ImportException($"XML invalide, ligne {ex.LineNumber}, colonne {ex.LinePosition}.", ex);
        }

        options ??= new AnswerFileImportOptions();
        var result = new Reading(original, options, readRule: true).Run();

        // Règle du disque modifiée à la main : ses scripts et ses commandes sont gardés tels quels.
        return result.Differences.Any(d => d.Path.StartsWith("unattend/", StringComparison.Ordinal)) ? new Reading(AnswerFileModel.Parse(text), options, readRule: false).Run() : result;
    }

    /// <summary>Lecture d'un fichier : champs, puis fragments, puis contrôle.</summary>
    private sealed partial class Reading(AnswerFileModel original, AnswerFileImportOptions settings, bool readRule)
    {
        private readonly UnattendOptions _options = new() { Enabled = true };
        private readonly DomainJoinOptions _domain = new();
        private readonly List<UnattendCommand> _ownWinPE = [];
        private readonly List<UnattendCommand> _ownSpecialize = [];
        private readonly List<UnattendCommand> _ownFirstLogon = [];
        private readonly List<ValidationIssue> _issues = [];
        private UnattendScenario _scenario;
        private WdsOptions? _wds;
        private MediaOptions? _media;
        private bool _hasDomain;
        private bool _hasRule;
        private bool _isErased;

        public AnswerFileImport Run()
        {
            foreach (var erased in original.Root.Descendants().Where(e => !e.HasElements && e.Value == ErasedPassword))
            {
                erased.Value = string.Empty;
                _isErased = true;
            }

            _scenario = Scenario();
            _options.Architecture = original.Architecture switch
            {
                "x86" => ImageArchitecture.X86,
                "arm64" => ImageArchitecture.Arm64,
                _ => null,
            };
            _options.WriteToMedia = _scenario == UnattendScenario.MediaInstall;
            _options.EmbedInImage = _scenario is UnattendScenario.ImageEmbedded or UnattendScenario.Sysprep;
            ReadLocale();
            ReadWindowsPE();
            ReadOtherPasses();
            ReadSpecialize();
            ReadOobe();

            _options.Fragments = AnswerFileResidual.Compute(original, Generate());
            var differences = AnswerFileComparer.Compare(original, Generate());
            if (differences.Count > 0)
            {
                differences = CompleteFragments(differences);
            }

            if (differences.Count > 0)
            {
                differences = ReplaceComponents(differences);
            }

            if (_wds is not null)
            {
                _wds.ImageGroup = _wds.ImageGroup.Length > 0 ? _wds.ImageGroup : new WdsOptions().ImageGroup;
                differences = [.. differences, .. AnswerFileComparer.Compare(original, Generate(asWritten: true)).Where(d => differences.All(k => k.Path != d.Path))];
            }

            differences = [.. differences, .. _lost];
            Report(differences);
            ProtectSecrets();
            return new AnswerFileImport(_scenario, _options, _hasDomain ? _domain : null, _wds, _media, differences, _issues) { Given = Given() };
        }

        /// <summary>Réglages écrits dans le fichier dont la valeur peut être celle d'un preset neuf.</summary>
        private List<string> Given()
        {
            var pages = At(original.Component(OobeSystem, Shell), "OOBE");
            (string Name, string? Value)[] read =
            [
                ("unattend.uiLanguage", _options.UILanguage),
                ("unattend.inputLocale", _options.InputLocale),
                ("unattend.systemLocale", _options.SystemLocale),
                ("unattend.userLocale", _options.UserLocale),
                ("unattend.timeZone", _options.TimeZone),
                ("unattend.acceptEula", Value(original.Component(WindowsPE, Setup), "UserData", "AcceptEula")),
                ("unattend.disableCeip", Value(original.Component(Specialize, "Microsoft-Windows-SQMApi"), "CEIPEnabled")),
                ("unattend.hideEulaPage", Value(pages, "HideEULAPage")),
                ("unattend.hideOemRegistration", Value(pages, "HideOEMRegistrationScreen")),
                ("unattend.hideOnlineAccountScreens", Value(pages, "HideOnlineAccountScreens")),
                ("unattend.hideLocalAccountScreen", Value(pages, "HideLocalAccountScreen")),
                ("unattend.protectYourPc", Value(pages, "ProtectYourPC")),
                ("domain.workgroup", _domain.Mode == DomainJoinMode.Workgroup ? _domain.Workgroup : null),
            ];
            return read.Where(r => !string.IsNullOrEmpty(r.Value)).Select(r => r.Name).ToList();
        }

        /// <summary>
        /// Un fragment peut faire écrire autre chose à NTLike (attributs d'une partition de récupération) : ce qui en vient est
        /// retiré par un second calcul.
        /// </summary>
        private IReadOnlyList<AnswerFileDifference> CompleteFragments(IReadOnlyList<AnswerFileDifference> differences)
        {
            var kept = _options.Fragments;
            _options.Fragments = [.. kept, .. AnswerFileResidual.Compute(original, Generate())];
            var result = AnswerFileComparer.Compare(original, Generate());
            if (result.Count < differences.Count)
            {
                return result;
            }

            _options.Fragments = kept;
            return differences;
        }

        /// <summary>Un composant encore différent est repris en entier, à la place de celui que NTLike écrirait.</summary>
        private IReadOnlyList<AnswerFileDifference> ReplaceComponents(IReadOnlyList<AnswerFileDifference> differences)
        {
            var places = differences.Select(d => string.Join('/', d.Path.Split('/').Take(2)).Split('|')[0]).Distinct().ToList();
            var kept = _options.Fragments;
            _options.Fragments = [];
            var bare = Generate();
            _options.Fragments = [.. kept];
            foreach (var component in original.Components.Where(c => places.Contains(c.Pass + "/" + c.Name)))
            {
                var pass = (UnattendPass)UnattendXml.PassOrder.ToList().IndexOf(component.Pass);
                _options.Fragments.RemoveAll(f => f.Pass == pass && (UnattendFragments.Parse(f, out _, out _) ?? []).Any(p => p.Name.Equals(component.Name, StringComparison.OrdinalIgnoreCase)));
                _options.Fragments.Add(AnswerFileResidual.Whole(component, original, bare.Find(component.Pass, component.Name, component.Architecture) is not null));
            }

            var result = AnswerFileComparer.Compare(original, Generate());
            if (result.Count >= differences.Count)
            {
                _options.Fragments = kept;
                return differences;
            }

            return result;
        }

        private UnattendScenario Scenario()
        {
            var setup = original.Component(WindowsPE, Setup)?.Element(UnattendXml.Ns + "WindowsDeploymentServices");
            if (setup is not null && original.Components.All(c => c.Pass == WindowsPE))
            {
                return UnattendScenario.WdsClient;
            }

            return original.HasPass(WindowsPE) || original.HasPass(OfflineServicing) ? UnattendScenario.MediaInstall
                : original.HasPass(Generalize) ? UnattendScenario.Sysprep
                : UnattendScenario.ImageEmbedded;
        }

        /// <summary>Fichier que NTLike écrit avec les réglages lus jusqu'ici.</summary>
        /// <param name="asWritten">
        /// Client WDS seulement : comme une construction l'écrit, avec une image toujours nommée et sans le compte, que le preset
        /// importé n'accepte pas d'y mettre. Sinon, avec ce que le fichier lu contient.
        /// </param>
        private AnswerFileModel Generate(bool asWritten = false)
        {
            var document = new UnattendGenerator().GenerateDocument(new UnattendRequest
            {
                Scenario = _scenario,
                Options = _options,
                HasNameScript = true,
                Domain = _domain,
                Media = _media,
                Architecture = ImageArchitecture.Amd64,
                Wds = _wds is null ? null : new WdsClientSettings
                {
                    Domain = asWritten ? null : _wds.ClientDomain,
                    Username = asWritten ? null : _wds.ClientUsername,
                    Password = asWritten ? null : _wds.ClientPassword?.Data,
                    ImageGroup = _wds.ImageGroup,
                    ImageName = _wds.InstallImageName ?? (asWritten ? "nom du preset" : null),
                },
                ExtraWinPECommands = _ownWinPE,
                ExtraSpecializeCommands = _ownSpecialize,
                ExtraFirstLogonCommands = _ownFirstLogon,
            });
            var model = AnswerFileModel.Parse(document.Text);
            if (_hasRule)
            {
                DiskRuleReader.Unify(model, original);
            }

            return model;
        }

        private void Report(IReadOnlyList<AnswerFileDifference> differences)
        {
            foreach (var difference in differences)
            {
                Issue(IssueSeverity.Warning, ImportIssueCodes.NotEquivalent, $"Non équivalent : {ShortText.Cut(difference.Path, 80)}.", "unattend", difference.ToString());
            }

            foreach (var part in original.Unread)
            {
                Issue(IssueSeverity.Warning, ImportIssueCodes.NotReadByWindows, $"Non repris, Windows ne le lit pas : {ShortText.Cut(part, 60)}.", "unattend", "Un composant se place dans une passe (élément <settings>) que Windows connaît.");
            }

            if (_isErased)
            {
                Issue(IssueSeverity.Warning, ImportIssueCodes.PasswordErased, "Mots de passe effacés par Windows dans ce fichier : à saisir.", "unattend", "Windows efface les mots de passe des copies gardées dans Windows\\Panther.");
            }

            var kept = _options.Fragments;
            if (kept.Count > 0)
            {
                Issue(IssueSeverity.Info, ImportIssueCodes.KeptAsXml, kept.Count == 1 ? $"Gardé en XML : {ShortText.Cut(kept[0].Name, 60)}." : $"{kept.Count} réglages gardés en XML.", "unattend.fragments", kept.Count == 1 ? null : string.Join(", ", kept.Select(f => f.Name)) + ".");
            }

            if (kept.FindIndex(f => AnswerFileSecretScan.Find(WithoutRemovals(f.Xml)) != AnswerFileSecrets.None) is >= 0 and var secret)
            {
                Issue(IssueSeverity.Warning, ImportIssueCodes.SecretKeptAsXml, $"Secret en clair dans le réglage gardé {ShortText.Quote(kept[secret].Name, 40)}.", $"unattend.fragments[{secret}].xml", "Le preset contient ce mot de passe ou cette clé.");
            }

            foreach (var command in _ownWinPE.Concat(_ownSpecialize).Concat(_ownFirstLogon))
            {
                Issue(IssueSeverity.Info, ImportIssueCodes.OwnCommand, $"Commande de NTLike non reprise : {ShortText.Cut(command.Description ?? command.CommandLine, 60)}.", "unattend", "NTLike la remet quand le preset en a besoin. Fichier d'où viennent ses scripts : preset d'origine.");
            }

            if (original.HasComments)
            {
                Issue(IssueSeverity.Info, ImportIssueCodes.CommentsLost, "Commentaires du fichier non repris.", "unattend");
            }
        }

        /// <summary>Un retrait ne contient pas de secret, même s'il nomme un élément qui en porte un.</summary>
        private static string WithoutRemovals(string xml) =>
            System.Text.RegularExpressions.Regex.Replace(xml, "<[^<>]*wcm:action=\"remove\"[^<>]*/>", string.Empty);

        private void Issue(IssueSeverity severity, string code, string message, string? path = null, string? detail = null) =>
            _issues.Add(ShortText.Fit(new ValidationIssue(severity, code, message) { Path = path, Detail = detail }));

        private void ProtectSecrets()
        {
            SecretValue? Protect(SecretValue? secret) => secret?.Data is { Length: > 0 } text ? settings.Secret(text) : secret;

            foreach (var account in _options.LocalAccounts)
            {
                account.Password = Protect(account.Password);
            }

            _options.AdministratorPassword = Protect(_options.AdministratorPassword);
            _options.AutoLogon.Password = Protect(_options.AutoLogon.Password);
            _domain.Password = Protect(_domain.Password);
            _domain.MachinePassword = Protect(_domain.MachinePassword);
            if (_wds is not null)
            {
                _wds.ClientPassword = Protect(_wds.ClientPassword);
            }
        }

        private static XElement? At(XElement? element, params string[] path)
        {
            foreach (var name in path)
            {
                element = element?.Element(UnattendXml.Ns + name);
            }

            return element;
        }

        private static string? Value(XElement? element, params string[] path) => At(element, path) is { HasElements: false } found && found.Value.Trim() is { Length: > 0 } value ? value : null;

        private static bool IsTrue(string? value) => value is not null && (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1");

        /// <summary>Mot de passe lu ; vide s'il n'y en a pas, null si sa forme n'est pas connue.</summary>
        private string? Password(XElement? element)
        {
            if (element is null)
            {
                return string.Empty;
            }

            var password = AnswerFileCanon.ReadPassword(element, out var hidden);
            if (password is { Length: > 0 })
            {
                _hidden += hidden ? 1 : 0;
                _plain += hidden ? 0 : 1;
            }

            return password;
        }

        private int _hidden;
        private int _plain;
    }
}
