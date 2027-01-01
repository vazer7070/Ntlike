using Ntlike.Core.Dism;
using Ntlike.Core.Files;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Security;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Planning;

/// <summary>Localisation des outils externes (dism.exe de l'ADK, oscdimg.exe...).</summary>
public interface IToolLocator
{
    /// <summary>dism.exe à utiliser (système ou ADK, plus récent pour servir des images récentes).</summary>
    string DismPath { get; }

    string RegPath { get; }

    /// <summary>Windows PowerShell 5.1 (powershell.exe).</summary>
    string PowerShellPath { get; }

    /// <summary>oscdimg.exe (ADK) ou null s'il est introuvable (repli IMAPI2).</summary>
    string? OscdimgPath { get; }

    /// <summary>Dossier « Windows Preinstallation Environment » de l'ADK (ex. <c>...\Windows Kits\10\Assessment and Deployment Kit\Windows Preinstallation Environment</c>) ou null.</summary>
    string? WinPEAddonPath { get; }

    /// <summary>djoin.exe (application d'un blob de jonction hors ligne) ; par défaut résolu via le PATH.</summary>
    string DjoinPath => "djoin.exe";

    /// <summary>expand.exe (extraction des paquets .cab, ex. mise à jour dynamique du programme d'installation) ; par défaut résolu via le PATH.</summary>
    string ExpandPath => "expand.exe";

    /// <summary>icacls.exe (droits des fichiers de l'image) ; par défaut résolu via le PATH.</summary>
    string IcaclsPath => "icacls.exe";

    /// <summary>takeown.exe (propriétaire des fichiers de l'image) ; par défaut résolu via le PATH.</summary>
    string TakeownPath => "takeown.exe";

    /// <summary>cmd.exe ; par défaut résolu via le PATH.</summary>
    string CommandProcessorPath => "cmd.exe";

    /// <summary>
    /// Version de fichier du dism.exe retenu, ou null si elle est inconnue. Permet d'avertir qu'une image est plus récente
    /// que l'outil (service non pris en charge).
    /// </summary>
    Version? DismVersion => null;
}

/// <summary>Outils par défaut (résolus via le PATH), sans ADK.</summary>
public sealed class DefaultToolLocator : IToolLocator
{
    public static DefaultToolLocator Instance { get; } = new();

    public string DismPath => "dism.exe";

    public string RegPath => "reg.exe";

    public string PowerShellPath => "powershell.exe";

    public string? OscdimgPath => null;

    public string? WinPEAddonPath => null;
}

/// <summary>Étape où un extrait PowerShell contribué est exécuté dans le script de post-installation.</summary>
public enum PostSetupHookStage
{
    /// <summary>Tout début (avant l'attente réseau).</summary>
    Early,

    /// <summary>Après l'attente réseau, avant les logiciels.</summary>
    BeforeSoftware,

    /// <summary>Après les logiciels, avant la jonction au domaine.</summary>
    AfterSoftware,

    /// <summary>Tout à la fin, avant le nettoyage et le redémarrage.</summary>
    Final,
}

/// <summary>Extrait PowerShell (5.1) contribué par un module et exécuté par le script de post-installation (SYSTEM).</summary>
public sealed class PostSetupHook
{
    public string Label { get; init; } = string.Empty;

    /// <summary>Code PowerShell 5.1. Lever une exception pour signaler un échec.</summary>
    public string PowerShell { get; init; } = string.Empty;

    public PostSetupHookStage Stage { get; init; } = PostSetupHookStage.Final;

    public int Order { get; init; }

    public bool ContinueOnError { get; init; } = true;

    /// <summary>Redémarrage de la phase système après l'extrait ; la suite reprend au démarrage suivant.</summary>
    public RestartBehavior RestartAfter { get; init; } = RestartBehavior.AtEnd;

    /// <summary>
    /// L'extrait contient un secret (ex. mot de passe de jonction) : le script qui l'inclut est écrit avec
    /// <c>Sensitive = true</c>, masqué dans les journaux et supprimé du poste à la fin de la post-installation.
    /// </summary>
    public bool ContainsSecret { get; init; }

    /// <summary>
    /// Secrets en clair écrits entre apostrophes dans <see cref="PowerShell"/> : le module Post-installation les en sort, pour
    /// qu'aucun journal de PowerShell (événement 4104) ne les garde.
    /// </summary>
    public IReadOnlyList<string> Secrets { get; init; } = [];
}

/// <summary>Contributions croisées entre modules pour l'édition en cours (réinitialisées pour chaque édition).</summary>
public sealed class PlanContributions
{
    /// <summary>Extraits exécutés par le script de post-installation (consommés par le module Post-installation).</summary>
    public List<PostSetupHook> SetupCompleteHooks { get; } = new();

    /// <summary>Commandes à ajouter au fichier de réponses (consommées par le module Unattend).</summary>
    public List<UnattendCommand> WinPECommands { get; } = new();

    public List<UnattendCommand> SpecializeCommands { get; } = new();

    public List<UnattendCommand> FirstLogonCommands { get; } = new();

    /// <summary>
    /// Scripts PowerShell exécutés à la première ouverture de session de <b>chaque</b> utilisateur (mécanisme Active Setup
    /// rendu par le module Post-installation) : réglages HKCU absents du profil par défaut (ex. <c>HKCU\Software\Classes</c>,
    /// stocké dans UsrClass.dat créé à la première connexion). S'exécutent sans élévation, dans le contexte de l'utilisateur.
    /// </summary>
    public List<PostSetupHook> UserFirstLogonHooks { get; } = new();

    /// <summary>Indique qu'un redémarrage est requis à la fin de la post-installation (ex. jonction au domaine).</summary>
    public bool RebootRequired { get; set; }

    /// <summary>
    /// FirstLogon.ps1 lance lui-même les commandes de première session du preset, après les redémarrages de la phase système : les
    /// fichiers de réponses de la construction ne les contiennent pas.
    /// </summary>
    public bool RunsFirstLogonCommands { get; set; }

    public PlanContributions Clone()
    {
        var copy = new PlanContributions { RebootRequired = RebootRequired, RunsFirstLogonCommands = RunsFirstLogonCommands };
        copy.SetupCompleteHooks.AddRange(SetupCompleteHooks);
        copy.WinPECommands.AddRange(WinPECommands);
        copy.SpecializeCommands.AddRange(SpecializeCommands);
        copy.FirstLogonCommands.AddRange(FirstLogonCommands);
        copy.UserFirstLogonHooks.AddRange(UserFirstLogonHooks);
        return copy;
    }
}

/// <summary>
/// Contexte partagé pendant la construction d'un plan. Les planificateurs de chaque module lisent le preset,
/// la cible courante (<see cref="Target"/>) et produisent des <see cref="PlanStep"/>.
/// </summary>
public sealed class PlanContext
{
    /// <summary>Code du problème « secret impossible à résoudre » (<see cref="ResolveSecret"/>).</summary>
    public const string SecretIssueCode = "NTL-SECRET-001";

    private int _sequence;
    private int _lastEditionOrdinal;

    public PlanContext(Preset preset, BuildRequest request, WorkspaceLayout layout, ISecretResolver secrets, IToolLocator? tools = null, IPlanInputs? inputs = null)
    {
        Inputs = inputs ?? NoPlanInputs.Instance;
        Preset = preset ?? throw new ArgumentNullException(nameof(preset));
        Request = request ?? throw new ArgumentNullException(nameof(request));
        Layout = layout ?? throw new ArgumentNullException(nameof(layout));
        Secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        Tools = tools ?? DefaultToolLocator.Instance;
        SourceKind = request.ResolveSourceKind();
        Timestamp = request.Timestamp ?? DateTimeOffset.Now;
        Identity = BuildIdentity.For(preset.Name, Timestamp, layout.Root);
        if (request.BuildId is { Length: > 0 } id)
        {
            Identity = Identity with { Id = id };
        }

        switch (SourceKind)
        {
            case SourceKind.Iso:
                MediaRoot = layout.MediaDirectory;
                InstallImagePath = layout.DefaultInstallWim;
                break;
            case SourceKind.MediaFolder:
                MediaRoot = request.CopySourceToWorkspace ? layout.MediaDirectory : WinPath.Normalize(request.SourcePath);
                InstallImagePath = WinPath.Combine(MediaRoot, "sources", "install.wim");
                break;
            default:
                MediaRoot = null;
                InstallImagePath = WinPath.Normalize(request.SourcePath);
                break;
        }
    }

    public Preset Preset { get; }

    public BuildRequest Request { get; }

    public WorkspaceLayout Layout { get; }

    public ISecretResolver Secrets { get; }

    public IToolLocator Tools { get; }

    /// <summary>Lecture seule des fichiers d'entrée du preset (.reg, blob djoin, dossiers de pilotes…) ; voir <see cref="IPlanInputs"/>.</summary>
    public IPlanInputs Inputs { get; }

    public SourceKind SourceKind { get; }

    public DateTimeOffset Timestamp { get; }

    /// <summary>Identité de cette construction, écrite dans l'image et dans le rapport.</summary>
    public BuildIdentity Identity { get; }

    /// <summary>Racine du support Windows (contient <c>sources\</c>), ou null si la source est un simple fichier image.</summary>
    public string? MediaRoot { get; set; }

    /// <summary>
    /// install.wim à servir. Peut être modifié par la préparation (ex. conversion d'un .esd en .wim).
    /// Pour une source ISO/dossier, vaut <c>Media\sources\install.wim</c> (un .esd éventuel est converti à l'exécution).
    /// </summary>
    public string InstallImagePath { get; set; }

    /// <summary>
    /// Image d'installation finale, mémorisée par <see cref="ImagePlanner.FinalizeInstallImage"/> au moment où elle met à
    /// jour <see cref="InstallImagePath"/> ; null avant la finalisation. Les modules appellent plutôt
    /// <see cref="ImagePlanner.DescribeFinalInstallImage"/>, qui donne la même réponse avant et après la finalisation.
    /// </summary>
    public FinalInstallImage? FinalInstallImage { get; internal set; }

    /// <summary>Image en cours de traitement ; null pour les étapes globales.</summary>
    public ImageTarget? Target { get; set; }

    /// <summary>
    /// Rang (à partir de 1) de l'édition d'install.wim en cours, dans l'ordre de traitement du plan ; 0 hors d'une édition
    /// (étapes globales, boot.wim). Il ne change pas pendant le traitement du Winre.wim de l'édition.
    /// </summary>
    public int EditionOrdinal { get; private set; }

    /// <summary>Nombre d'éditions d'install.wim traitées par le plan.</summary>
    public int EditionCount => PlanBuilder.ResolveEditions(Request).Count;

    /// <summary>
    /// L'édition en cours est la première du plan : moment où faire ce qui ne doit l'être qu'une fois pour toutes les
    /// éditions (ex. mise à jour dynamique du programme d'installation, dans le support).
    /// </summary>
    public bool IsFirstEdition => EditionOrdinal == 1;

    /// <summary>L'édition en cours est la dernière du plan.</summary>
    public bool IsLastEdition => EditionOrdinal > 0 && EditionOrdinal == EditionCount;

    public PlanContributions Contributions { get; private set; } = new();

    /// <summary>
    /// Ce qui a été ajouté à l'édition en cours depuis la mise à jour cumulative (<see cref="UpdatePlanner.RequestCumulative"/>).
    /// </summary>
    internal List<string> AddedWithoutCumulative { get; } = [];

    /// <summary>Une étape au moins copie des mises à jour dans l'espace de travail (<see cref="UpdatePlanner.ReleaseCopies"/>).</summary>
    internal bool CopiesUpdates { get; set; }

    /// <summary>Éditions reprises d'une construction précédente.</summary>
    internal List<(int Index, string File)> ServicedImages { get; } = [];

    /// <summary>Langue de chaque édition quand le preset en demande une par langue (<see cref="Languages.Planning.LanguageEditions"/>).</summary>
    internal IReadOnlyDictionary<int, string> EditionLanguages { get; init; } = new Dictionary<int, string>();

    /// <summary>Fichiers de langue trouvés, à télécharger ou introuvables ; calculés une fois.</summary>
    internal Languages.Planning.LanguageNeeds LanguageNeeds => field ??= Languages.Planning.LanguageNeeds.Of(this);

    /// <summary>Index de la dernière édition commencée, WinRE compris.</summary>
    internal int EditionIndex { get; private set; }

    /// <summary>Contributions de la dernière édition traitée (pour l'autounattend du support).</summary>
    public PlanContributions? LastEditionContributions { get; private set; }

    public List<ValidationIssue> Issues { get; } = new();

    public ImageTarget RequireTarget() =>
        Target ?? throw new InvalidOperationException("Cette étape nécessite une image cible (PlanContext.Target).");

    /// <summary>
    /// Démarre le traitement d'une édition d'install.wim : nouvelle cible, contributions vierges et rang de l'édition
    /// (<see cref="EditionOrdinal"/>), déduit de sa place parmi les éditions demandées. Sert aussi aux images de boot.wim,
    /// qui n'ont pas de rang.
    /// </summary>
    public void BeginEdition(ImageTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        Target = target;
        Contributions = new PlanContributions();
        AddedWithoutCumulative.Clear();
        EditionOrdinal = 0;
        if (target.Kind == ImageTargetKind.Install)
        {
            // Une édition absente de la demande (cible construite à la main) est placée à la suite des précédentes.
            var position = PlanBuilder.ResolveEditions(Request).ToList().FindIndex(e => e.Index == target.Index);
            EditionOrdinal = position >= 0 ? position + 1 : _lastEditionOrdinal + 1;
            _lastEditionOrdinal = EditionOrdinal;
            EditionIndex = target.Index;
        }
    }

    /// <summary>
    /// Termine l'édition en cours. Seules les éditions d'install.wim alimentent <see cref="LastEditionContributions"/> :
    /// le traitement de boot.wim (qui passe aussi par <see cref="BeginEdition"/>) ne doit pas les écraser.
    /// </summary>
    public void EndEdition()
    {
        if (Target is null || Target.Kind == ImageTargetKind.Install)
        {
            LastEditionContributions = Contributions.Clone();
        }

        Target = null;
        EditionOrdinal = 0;
    }

    /// <summary>Identifiant d'étape unique, préfixé par la portée de la cible courante.</summary>
    public string StepId(string name) => $"{Target?.ScopeId ?? "global"}:{name}:{++_sequence:D3}";

    /// <summary>Chemin absolu dans l'image montée courante.</summary>
    public string InImage(string relativePath) => WinPath.InImage(RequireTarget().MountDirectory, relativePath);

    /// <summary>Chemin dans le dossier temporaire de l'espace de travail, propre à la cible courante.</summary>
    public string TempPath(params string[] parts)
    {
        var scope = (Target?.ScopeId ?? "global").Replace('#', '_');
        return WinPath.Combine([Layout.TempDirectory, scope, .. parts]);
    }

    /// <summary>
    /// Remplace les jetons <c>{media}</c>, <c>{workspace}</c>, <c>{mount}</c>, <c>{temp}</c>, <c>{output}</c> et <c>{preset}</c>
    /// (dossier du fichier preset, <see cref="BuildRequest.PresetDirectory"/>).
    /// </summary>
    public string ExpandTokens(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var result = value
            .Replace("{workspace}", Layout.Root, StringComparison.OrdinalIgnoreCase)
            .Replace("{temp}", Layout.TempDirectory, StringComparison.OrdinalIgnoreCase)
            .Replace("{output}", Layout.OutputDirectory, StringComparison.OrdinalIgnoreCase);
        if (result.Contains("{preset}", StringComparison.OrdinalIgnoreCase))
        {
            var presetDirectory = string.IsNullOrWhiteSpace(Request.PresetDirectory)
                ? Layout.Root
                : WinPath.TrimTrailingSeparator(WinPath.Normalize(Request.PresetDirectory));
            result = result.Replace("{preset}", presetDirectory, StringComparison.OrdinalIgnoreCase);
        }

        if (result.Contains("{media}", StringComparison.OrdinalIgnoreCase))
        {
            result = result.Replace("{media}", MediaRoot ?? Layout.MediaDirectory, StringComparison.OrdinalIgnoreCase);
        }

        if (result.Contains("{mount}", StringComparison.OrdinalIgnoreCase))
        {
            result = result.Replace("{mount}", RequireTarget().MountDirectory, StringComparison.OrdinalIgnoreCase);
        }

        return result;
    }

    /// <summary>Consigne un problème ; un message trop long passe en partie dans le détail (<see cref="ShortText"/>).</summary>
    public void AddIssue(IssueSeverity severity, string code, string message, string? path = null, string? detail = null) =>
        Issues.Add(ShortText.Fit(new ValidationIssue(severity, code, message) { Path = path, Detail = detail }));

    public void Warn(string code, string message, string? path = null, string? detail = null) => AddIssue(IssueSeverity.Warning, code, message, path, detail);

    /// <summary>
    /// Résout un secret ; en cas d'échec, consigne une erreur (<see cref="SecretIssueCode"/>) et retourne null. Les
    /// planificateurs étant appelés pour chaque édition, l'échec d'un même secret n'est signalé qu'une fois : par chemin
    /// de preset s'il est connu (<paramref name="path"/>, sans tenir compte de la casse), sinon par message.
    /// </summary>
    public string? ResolveSecret(SecretValue? secret, string purpose, string? path = null)
    {
        try
        {
            return Secrets.Resolve(secret, purpose, path);
        }
        catch (SecretResolutionException ex)
        {
            var reported = Issues.Any(i => i.Code == SecretIssueCode
                && string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase)
                && (path is not null || i.Message == ex.Message));
            if (!reported)
            {
                AddIssue(IssueSeverity.Error, SecretIssueCode, ex.Message, path);
            }

            return null;
        }
    }
}
