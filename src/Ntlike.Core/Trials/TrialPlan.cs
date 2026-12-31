using System.Security.Cryptography;
using Ntlike.Core.Execution;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Trials;

/// <summary>Demande d'essai.</summary>
public sealed record TrialRequest
{
    /// <summary>Image à essayer (.iso, .wim, .esd, .vhd, .vhdx, disque Linux) ; vide pour un démarrage par le réseau.</summary>
    public string Image { get; init; } = string.Empty;

    /// <summary>Preset qui a fait l'image : ce que la machine doit contenir, et les réglages de l'essai.</summary>
    public required Preset Preset { get; init; }

    /// <summary>Construction qui a produit l'image, si elle est connue ; pour un démarrage par le réseau, la dernière de ce preset.</summary>
    public BuildJournal? Build { get; init; }

    /// <summary>Édition d'un .wim, ou d'une ISO sans fichier de réponses ; null = celle du preset.</summary>
    public int? Index { get; init; }

    public TrialEngine Engine { get; init; } = TrialEngine.HyperV;

    /// <summary>Compte d'administrateur de la machine, quand le preset n'en dit pas.</summary>
    public string? User { get; init; }

    public SecretValue? Password { get; init; }

    public DateTimeOffset Date { get; init; } = DateTimeOffset.Now;

    public required WorkspaceLayout Layout { get; init; }

    /// <summary>Dossier du preset, d'où partent ses chemins relatifs et <c>{preset}</c>.</summary>
    public string? PresetDirectory { get; init; }

    /// <summary>Fichier nommé par le preset ; null s'il n'en nomme pas.</summary>
    internal string? FileOf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var text = path.Trim();
        if (PresetDirectory is not { Length: > 0 } directory)
        {
            return text;
        }

        text = text.Replace("{preset}", directory, StringComparison.OrdinalIgnoreCase);
        return WinPath.IsRooted(text) ? text : WinPath.Combine(directory, text);
    }
}

/// <summary>Fichier de réponses qui accompagne l'image.</summary>
public enum TrialAnswer
{
    /// <summary>L'image a le sien, ou n'en a pas besoin.</summary>
    None,

    /// <summary>Celui du preset, que l'image n'a pas reçu.</summary>
    Preset,

    /// <summary>Le strict nécessaire pour que l'installation se passe de quelqu'un, avec un compte créé pour l'essai.</summary>
    Minimal,
}

/// <summary>Scénario prévu.</summary>
/// <param name="Scenario">Scénario.</param>
/// <param name="Machine">Sa machine.</param>
public sealed record TrialScenarioPlan(TrialScenario Scenario, TrialMachine Machine);

/// <summary>Scénario demandé que cette image ne permet pas.</summary>
/// <param name="Scenario">Scénario.</param>
/// <param name="Reason">Raison, montrée dans le rapport.</param>
public sealed record TrialRefusal(TrialScenario Scenario, string Reason);

/// <summary>Essai prévu : rien n'est encore créé.</summary>
public sealed record TrialPlan
{
    /// <summary>Compte créé par le fichier de réponses minimal.</summary>
    public const string Account = "NTLikeEssai";

    public required string Id { get; init; }

    public required TrialRequest Request { get; init; }

    public TrialImage Image { get; init; } = new();

    public TrialHardware Hardware { get; init; } = new();

    public IReadOnlyList<TrialScenarioPlan> Scenarios { get; init; } = [];

    /// <summary>Numéro de l'édition que l'essai applique, ou que son fichier de réponses minimal installe.</summary>
    public int Index { get; init; } = 1;

    /// <summary>Édition que la machine doit avoir ; null si l'image ou le preset ne la disent pas.</summary>
    public WimImageInfo? Edition { get; init; }

    /// <summary>Éditions entre lesquelles l'essai choisit ; vide quand l'image choisit elle-même, ou ne se lit pas.</summary>
    public IReadOnlyList<WimImageInfo> Editions { get; init; } = [];

    /// <summary>Langue de Windows dans l'image ; à défaut, celle du fichier de réponses.</summary>
    internal string? Language { get; init; }

    /// <summary>Scénarios demandés et laissés de côté.</summary>
    public IReadOnlyList<TrialRefusal> Refused { get; init; } = [];

    public TrialAnswer Answer { get; init; }

    /// <summary>Ce que l'essai ajoute à côté de l'image, qui n'est pas modifiée.</summary>
    public IReadOnlyList<string> Additions { get; init; } = [];

    public IReadOnlyList<ValidationIssue> Issues { get; init; } = [];

    public TimeSpan Timeout { get; init; }

    public bool Keep { get; init; }

    /// <summary>Hyper-V n'ouvrira pas de session dans la machine, quels que soient les comptes : elle est contrôlée éteinte.</summary>
    internal bool OpensNoSession { get; init; }

    public bool HasErrors => Issues.Any(i => i.Severity == IssueSeverity.Error);

    /// <summary>Dossier des machines de cet essai.</summary>
    public string Folder => TrialPlanner.FolderOf(Request.Layout, Id);

    /// <summary>Compte du fichier de réponses minimal : celui de la demande, sinon <see cref="Account"/>.</summary>
    internal string AccountName => string.IsNullOrWhiteSpace(Request.User) ? Account : Request.User.Trim();

    /// <summary>La machine n'a aucun réseau.</summary>
    public bool Isolated => Hardware.Switch.Length == 0;

    /// <summary>Lit les secrets, au moment de lancer l'essai ; ceux qui se saisissent sont demandés sur le fil appelant.</summary>
    public TrialSecrets Resolve(ISecretResolver secrets)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        var preset = Request.Preset;
        var accounts = new List<TrialAccount>();
        void Add(string? user, string? password)
        {
            if (!string.IsNullOrWhiteSpace(user) && !string.IsNullOrEmpty(password) && !accounts.Exists(a => a.User.Equals(user.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                accounts.Add(new TrialAccount(user.Trim(), password));
            }
        }

        var given = secrets.Resolve(Request.Password, "Mot de passe du compte de l'essai");
        Add(Request.User, given);
        string? answer = null;
        if (Answer == TrialAnswer.Minimal)
        {
            // Au hasard s'il n'est pas donné ; jamais écrit ailleurs que dans le fichier de réponses de cette machine.
            var password = string.IsNullOrEmpty(given) ? "Ntl-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(9)) + "!a" : given;
            Add(AccountName, password);
            answer = TrialPlanner.MinimalAnswer(this, password);
        }
        else if (Answer == TrialAnswer.Preset)
        {
            answer = TrialPlanner.PresetAnswer(this, secrets);
        }

        if (preset.System == PresetSystem.Windows && Answer != TrialAnswer.Minimal)
        {
            var unattend = preset.Unattend;
            foreach (var (account, index) in (unattend.LocalAccounts ?? []).Select((a, i) => (a, i)).Where(a => a.a.IsAdministrator))
            {
                Add(account.Name, secrets.Resolve(account.Password, PresetSecrets.Describe(preset, $"unattend.localAccounts[{index}].password"), $"unattend.localAccounts[{index}].password"));
            }

            if (unattend.AdministratorPassword is not null)
            {
                // Le compte porte le nom de la langue de l'image, quelle que soit celle du fichier de réponses.
                var password = secrets.Resolve(unattend.AdministratorPassword, PresetSecrets.Describe(preset, "unattend.administratorPassword"), "unattend.administratorPassword");
                Add(UnattendAccounts.BuiltInAdministrator, password);
                Add(UnattendAccounts.BuiltInAdministratorIn(Language), password);
            }
        }

        // Cherchés dans le système installé, où aucun ne doit rester. Sous Windows, Find-Secrets.ps1 refuse toute la recherche pour un secret plus court.
        var least = preset.System == PresetSystem.Windows ? 8 : 6;
        var searched = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, purpose, secret) in PresetSecrets.Find(preset).Where(s => TrialPlanner.IsInImage(s.Path)))
        {
            if (secrets.Resolve(secret, purpose, path) is { } value && value.Length >= least)
            {
                searched[purpose] = value;
            }
        }

        return new TrialSecrets(accounts, answer, searched);
    }
}

/// <summary>Secrets d'un essai, gardés en mémoire le temps de l'essai.</summary>
public sealed class TrialSecrets
{
    internal TrialSecrets(IReadOnlyList<TrialAccount> accounts, string? answer, IReadOnlyDictionary<string, string> searched) =>
        (Accounts, Answer, Searched) = (accounts, answer, searched);

    internal IReadOnlyList<TrialAccount> Accounts { get; }

    /// <summary>Fichier de réponses à donner à la machine.</summary>
    internal string? Answer { get; }

    /// <summary>Secrets du preset que l'image a reçus, par libellé.</summary>
    internal IReadOnlyDictionary<string, string> Searched { get; }

    public override string ToString() => "(secrets)";
}

/// <summary>Prévoit un essai. Ne lit que l'image et le preset ; ne crée rien.</summary>
public static class TrialPlanner
{
    /// <summary>Dossier des essais dans l'espace de travail.</summary>
    public const string FolderName = "Essais";

    /// <summary>Mémoire en dessous de laquelle Windows ne s'installe plus.</summary>
    internal const int MinimumMemoryMb = 2048;

    /// <summary>Disque en dessous duquel Windows ne s'installe plus.</summary>
    internal const int MinimumDiskGb = 32;

    /// <summary>Mémoire que l'installation de Windows 11 exige.</summary>
    internal const int RequiredMemoryMb = 4096;

    private const int FirstWindows11Build = 22000;

    /// <summary>Premier Windows où Hyper-V ouvre une session (PowerShell Direct) : Windows 10, puis Windows Server 2016.</summary>
    private const int FirstSessionBuild = 10240;

    /// <summary>Place qu'un Windows installé prend au moins, quand l'image ne dit pas la sienne.</summary>
    private const long InstalledWindows = 12L << 30;

    /// <summary>Service de PowerShell Direct, dans la machine.</summary>
    private const string SessionService = "vmicvmsession";

    public static string FolderOf(WorkspaceLayout layout, string id)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return WinPath.Combine(layout.Root, FolderName, id);
    }

    public static TrialPlan Create(TrialRequest request, IPlanInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(inputs);
        var preset = request.Preset;
        var options = preset.Trial;
        var issues = new List<ValidationIssue>();
        void Warn(string code, string message, string? path = null, string? detail = null) => Report(IssueSeverity.Warning, code, message, path, detail);
        void Report(IssueSeverity severity, string code, string message, string? path = null, string? detail = null)
        {
            (message, detail) = ShortText.Fit(message, detail);
            issues.Add(new ValidationIssue(severity, code, message) { Path = path, Detail = detail });
        }

        var id = BuildIdentity.For(preset.Name, request.Date, request.Layout.Root + "|essai").Id;
        var kind = KindOf(request.Image, request.Engine);
        var windows = preset.System == PresetSystem.Windows;
        var size = kind is null or TrialMediaKind.Network ? null : inputs.GetFileSize(request.Image);
        if (kind is null || (kind == TrialMediaKind.Wim && !windows))
        {
            Report(IssueSeverity.Error, TrialIssues.Image, $"{ShortText.Path(request.Image)} ne se démarre pas dans une machine virtuelle.", detail: request.Engine == TrialEngine.HyperV ? "Images acceptées par Hyper-V : ISO, WIM, ESD, VHD, VHDX." : "Images acceptées : ISO, disque virtuel.");
        }
        else if (kind != TrialMediaKind.Network && inputs.IsAvailable && size is null)
        {
            Report(IssueSeverity.Error, TrialIssues.Image, $"Image introuvable : {ShortText.Path(request.Image)}");
        }

        var media = kind ?? TrialMediaKind.Iso;
        if (request.Engine == TrialEngine.Qemu && windows)
        {
            Report(IssueSeverity.Error, TrialIssues.Engine, "QEMU n'essaie que les images Linux : une image Windows exige Hyper-V.");
        }

        var hardware = Hardware(request, media);
        if (media == TrialMediaKind.Network && hardware.Switch.Length == 0)
        {
            Report(IssueSeverity.Error, TrialIssues.Network, "Démarrage par le réseau : choisissez un commutateur.", "trial.switch");
        }

        var editions = windows && media is TrialMediaKind.Iso or TrialMediaKind.Wim ? inputs.ReadEditions(request.Image) ?? [] : [];
        var isServer = editions.Count > 0 && editions.All(e => e.IsServer);
        var needsHardware = media == TrialMediaKind.Iso && windows && !preset.Unattend.BypassHardwareRequirements && IsWindows11(editions);
        CheckHardware(request, hardware, media, needsHardware, Warn);
        var (answer, isEmbedded) = AnswerOf(request, media, inputs);
        var chooses = windows && (media == TrialMediaKind.Wim || (media == TrialMediaKind.Iso && answer == TrialAnswer.Minimal));
        var (index, edition) = EditionOf(request, chooses, editions, Report);
        CheckSpace(request, media, size ?? 0, edition, inputs, Warn);
        var isTooOld = windows && request.Engine == TrialEngine.HyperV && (edition ?? editions.FirstOrDefault())?.Build is < FirstSessionBuild;
        if (windows)
        {
            CheckAnswer(request, media, answer, isEmbedded, hardware, isServer, isTooOld, Warn);
        }
        else if (media == TrialMediaKind.Iso && preset.Linux?.Install is not { Enabled: true })
        {
            Warn(TrialIssues.Unanswered, "L'ISO n'a pas de réponses d'installation : elle attendra quelqu'un devant l'écran.", "linux.install.enabled");
        }

        var scenarios = new List<TrialScenarioPlan>();
        var refused = new List<TrialRefusal>();
        var chosen = (options.Scenarios ?? []).Distinct().DefaultIfEmpty(TrialScenario.Normal);
        foreach (var scenario in chosen)
        {
            if (Refusal(scenario, request, media, hardware, inputs) is { } refusal)
            {
                Warn(refusal.Code, refusal.Message, refusal.Path, refusal.Detail);
                refused.Add(new TrialRefusal(scenario, refusal.Message));
                continue;
            }

            var number = scenarios.Count + 1;
            scenarios.Add(new TrialScenarioPlan(scenario, new TrialMachine
            {
                Name = $"{TrialMachine.Prefix}{id}-{number}",
                Folder = WinPath.Combine(FolderOf(request.Layout, id), number.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                Engine = request.Engine,
                System = preset.System,
                Media = media,
                MediaPath = request.Image,
                MediaIndex = index,
                AsksForKey = media == TrialMediaKind.Iso && windows && inputs.WaitsForKey(request.Image) != false,
                Hardware = hardware,
                LeastMemoryMb = needsHardware && answer != TrialAnswer.Minimal ? RequiredMemoryMb : TrialMachine.LowestMemoryMb,
                LogDirectory = TrialRunner.LogDirectory(preset),
                DataDisk = scenario == TrialScenario.TwoDisks ? DataDisk(answer == TrialAnswer.Minimal ? new UnattendOptions() : preset.Unattend, hardware.DiskSizeGb) : null,
                ExtraIso = scenario == TrialScenario.Maintenance ? request.FileOf(options.CapabilitySource) : null,
            }));
        }

        if (scenarios.Count == 0 && !issues.Exists(i => i.Severity == IssueSeverity.Error))
        {
            Report(IssueSeverity.Error, TrialIssues.Scenario, "Aucun scénario ne convient à cette image.", "trial.scenarios");
        }

        return new TrialPlan
        {
            Id = id,
            Request = request,
            Image = new TrialImage { Kind = media, Path = request.Image, System = preset.System, BuildId = media == TrialMediaKind.Network ? string.Empty : request.Build?.Id ?? string.Empty, Preset = preset.Name, Bytes = size ?? 0 },
            Hardware = hardware,
            Index = index,
            Edition = edition,
            Editions = chooses ? editions : [],
            Language = (edition ?? editions.FirstOrDefault()) is { } known ? known.DefaultLanguage ?? known.Languages.FirstOrDefault() : preset.Unattend?.UILanguage,
            Scenarios = scenarios,
            Refused = refused,
            Answer = answer,
            Additions = [.. Additions(request, media, answer, scenarios)],
            Issues = issues,
            Timeout = TimeSpan.FromMinutes(Math.Clamp(options.TimeoutMinutes, 5, 24 * 60)),
            Keep = options.KeepMachine,
            OpensNoSession = isTooOld || IsClosed(preset),
        };
    }

    /// <summary>Nature de l'image pour ce programme : Hyper-V ne sait relier que ses propres disques.</summary>
    public static TrialMediaKind? KindOf(string? image, TrialEngine engine) =>
        KindOf(image) is var kind && kind == TrialMediaKind.Disk && engine == TrialEngine.HyperV && !IsHyperVDisk(image!) ? null : kind;

    internal static bool IsHyperVDisk(string image) => WinPath.GetExtension(image.Trim()).ToUpperInvariant() is ".VHD" or ".VHDX";

    /// <summary>Nature de l'image d'après son extension ; null si elle ne se démarre pas.</summary>
    public static TrialMediaKind? KindOf(string? image)
    {
        if (string.IsNullOrWhiteSpace(image))
        {
            return TrialMediaKind.Network;
        }

        return WinPath.GetExtension(image.Trim()).ToUpperInvariant() switch
        {
            ".ISO" => TrialMediaKind.Iso,
            ".WIM" or ".ESD" => TrialMediaKind.Wim,
            ".VHD" or ".VHDX" or ".QCOW2" or ".IMG" or ".RAW" or ".VMDK" or ".VDI" => TrialMediaKind.Disk,
            _ => null,
        };
    }

    /// <summary>L'image reçoit ce secret : il ne doit plus y être une fois l'installation finie.</summary>
    internal static bool IsInImage(string path) => path.StartsWith("unattend.", StringComparison.OrdinalIgnoreCase) || path.StartsWith("domain.", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("postSetup.", StringComparison.OrdinalIgnoreCase) || path.StartsWith("additions.", StringComparison.OrdinalIgnoreCase) || path.StartsWith("linux.", StringComparison.OrdinalIgnoreCase);

    private static TrialHardware Hardware(TrialRequest request, TrialMediaKind media)
    {
        var options = request.Preset.Trial;
        var secureBoot = options.SecureBoot != TrialSecureBoot.Auto ? options.SecureBoot
            : request.Preset.System == PresetSystem.Linux || media == TrialMediaKind.Network ? TrialSecureBoot.MicrosoftUefiCa
            : TrialSecureBoot.Windows;
        return new TrialHardware
        {
            MemoryMb = Math.Clamp(options.MemoryMb, 512, 1024 * 1024) / 2 * 2,
            Processors = Math.Clamp(options.Processors, 1, 240),
            DiskSizeGb = Math.Clamp(options.DiskSizeGb, 8, 64 * 1024),
            SecureBoot = secureBoot,
            Tpm = options.Tpm && request.Engine != TrialEngine.Qemu,
            Switch = options.Switch?.Trim() ?? string.Empty,
        };
    }

    /// <summary>L'installation vérifie la puce TPM, Secure Boot et la mémoire : ni Windows 10 ni Windows Server ne le font. Sans éditions lues, oui.</summary>
    private static bool IsWindows11(IReadOnlyList<WimImageInfo> editions) =>
        editions.Count == 0 || editions.Any(e => !e.IsServer && (e.Build is null or >= FirstWindows11Build));

    private static void CheckHardware(TrialRequest request, TrialHardware hardware, TrialMediaKind media, bool needsHardware, Action<string, string, string?, string?> warn)
    {
        var preset = request.Preset;
        if (preset is { System: PresetSystem.Linux, Linux: { } linux })
        {
            if (hardware.Switch.Length == 0 && media == TrialMediaKind.Iso && linux.Install is { Enabled: true, Offline: false })
            {
                warn(TrialIssues.Isolated, "Réseau isolé : l'installeur ne trouvera pas le miroir où il prend ses paquets.", "trial.switch", null);
            }

            if (hardware.Switch.Length == 0 && linux.Domain is { Enabled: true })
            {
                warn(TrialIssues.Isolated, "Réseau isolé : la jonction au domaine ne sera pas contrôlée.", "trial.switch", null);
            }
        }

        if (preset.System != PresetSystem.Windows || request.Engine == TrialEngine.Qemu)
        {
            return;
        }

        if (hardware.MemoryMb < MinimumMemoryMb)
        {
            warn(TrialIssues.Hardware, $"{hardware.MemoryMb} Mo de mémoire : l'installation de Windows peut s'arrêter.", "trial.memoryMb", null);
        }

        if (hardware.DiskSizeGb < MinimumDiskGb && media != TrialMediaKind.Disk)
        {
            warn(TrialIssues.Hardware, $"Disque de {hardware.DiskSizeGb} Go : Windows n'y tient pas.", "trial.diskSizeGb", null);
        }

        if (needsHardware && (!hardware.Tpm || hardware.SecureBoot == TrialSecureBoot.Off))
        {
            warn(TrialIssues.Requirements, $"Sans {(hardware.Tpm ? "Secure Boot" : "puce TPM")}, l'installation de Windows 11 refuse cette machine.", hardware.Tpm ? "trial.secureBoot" : "trial.tpm", null);
        }

        if (needsHardware && hardware.MemoryMb is >= MinimumMemoryMb and < RequiredMemoryMb)
        {
            warn(TrialIssues.Requirements, $"Avec {hardware.MemoryMb} Mo de mémoire, l'installation de Windows 11 refuse cette machine.", "trial.memoryMb", $"Elle exige {RequiredMemoryMb} Mo.");
        }

        if (hardware.Switch.Length > 0)
        {
            return;
        }

        var needs = new List<string>();
        if (Domain.DomainPlanner.EffectiveJoin(preset.Unattend, preset.Domain).Mode is DomainJoinMode.Unattend or DomainJoinMode.PostSetup or DomainJoinMode.FogClient)
        {
            needs.Add("la jonction au domaine");
        }

        if (preset.PostSetup.Software.Any(s => s is { Enabled: true, Kind: SoftwareKind.Winget or SoftwareKind.Chocolatey }))
        {
            needs.Add("des logiciels à télécharger");
        }

        if (needs.Count > 0)
        {
            warn(TrialIssues.Isolated, $"Réseau isolé : {string.Join(" et ", needs)} ne seront pas contrôlés.", "trial.switch", null);
        }
    }

    /// <summary>Édition que la machine aura, et son numéro quand c'est l'essai qui la choisit.</summary>
    /// <param name="request">Demande.</param>
    /// <param name="chooses">L'essai choisit l'édition ; sinon, le fichier de réponses du preset le fait.</param>
    /// <param name="editions">Éditions de l'image ; vide si elles ne se lisent pas.</param>
    /// <param name="report">Reçoit ce qu'il faut dire.</param>
    private static (int Index, WimImageInfo? Edition) EditionOf(TrialRequest request, bool chooses, IReadOnlyList<WimImageInfo> editions, Action<IssueSeverity, string, string, string?, string?> report)
    {
        var unattend = request.Preset.Unattend;
        if (!chooses)
        {
            return (1, unattend is { Enabled: true } && string.IsNullOrWhiteSpace(unattend.CustomAnswerFile) ? WantedEdition(request, editions) : null);
        }

        if (request.Index is { } index)
        {
            var chosen = editions.FirstOrDefault(e => e.Index == index);
            if (chosen is null && editions.Count > 0)
            {
                report(IssueSeverity.Error, TrialIssues.Edition, $"L'image n'a pas d'édition n° {index}.", null, Names(editions));
            }

            return (index, chosen);
        }

        if ((WantedEdition(request, editions) ?? (editions.Count == 1 ? editions[0] : null)) is { } wanted)
        {
            return (wanted.Index, wanted);
        }

        var first = editions.Count > 0 ? editions[0] : null;
        if (editions.Count > 1)
        {
            report(IssueSeverity.Warning, TrialIssues.Edition, $"Édition n° {first!.Index} ({ShortText.Cut(first.Name)}) essayée : le preset n'en désigne aucune de cette image.", "unattend.editionName", Names(editions));
        }
        else if (unattend is { EditionIndex: not null and not 1 } || !string.IsNullOrWhiteSpace(unattend?.EditionName))
        {
            report(IssueSeverity.Warning, TrialIssues.Edition, "Édition n° 1 essayée : celles de l'image n'ont pas pu être lues.", "unattend.editionName", null);
        }

        return (first?.Index ?? 1, first);

        static string Names(IReadOnlyList<WimImageInfo> editions) => "Éditions : " + string.Join(", ", editions.Select(e => $"{e.Index} {e.Name}"));
    }

    /// <summary>
    /// Édition que le preset installe, cherchée dans l'image. Son numéro est celui de l'image d'origine : la construction renumérote les
    /// éditions quand elle supprime les autres.
    /// </summary>
    private static WimImageInfo? WantedEdition(TrialRequest request, IReadOnlyList<WimImageInfo> editions)
    {
        var (unattend, build) = (request.Preset.Unattend, request.Build);
        var source = unattend?.EditionIndex;
        if (source is null && unattend?.EditionName?.Trim() is { Length: > 0 } name)
        {
            if (editions.FirstOrDefault(e => e.IsNamed(name)) is { } named)
            {
                return named;
            }

            // La construction a pu renommer l'édition : son journal garde le nom montré et celui de l'image d'origine.
            var place = new[] { build?.Editions, build?.ImageNames }
                .Select(names => names?.FindIndex(e => string.Equals(e, name, StringComparison.OrdinalIgnoreCase)) ?? -1).FirstOrDefault(i => i >= 0, -1);
            if (place < 0 || place >= build!.Indexes.Count)
            {
                return null;
            }

            source = build.Indexes[place];
        }

        source ??= build?.Indexes is [var only] ? only : null;
        return source is not { } index ? null
            : !request.Preset.Output.RemoveOtherEditions ? editions.FirstOrDefault(e => e.Index == index)
            : build?.Indexes.Order().ToList().IndexOf(index) is { } rank and >= 0 ? editions.FirstOrDefault(e => e.Index == rank + 1)
            : null;
    }

    /// <summary>Place que l'essai prend à coup sûr. La taille maximale d'un disque dynamique n'en fait pas partie.</summary>
    private static void CheckSpace(TrialRequest request, TrialMediaKind media, long size, WimImageInfo? edition, IPlanInputs inputs, Action<string, string, string?, string?> warn)
    {
        var isLinux = request.Preset.System == PresetSystem.Linux;
        var bytes = media switch
        {
            // Copie entière du disque ; un .vhdx de Windows ne reçoit que ce qui change.
            TrialMediaKind.Disk => isLinux || !WinPath.GetExtension(request.Image.Trim()).Equals(".vhdx", StringComparison.OrdinalIgnoreCase) ? size : 0,
            TrialMediaKind.Network => isLinux ? 0 : InstalledWindows,
            _ => isLinux ? size : edition is { SizeBytes: > 0 } ? edition.SizeBytes : InstalledWindows,
        };
        bytes *= request.Preset.Trial.KeepMachine ? Math.Max(1, (request.Preset.Trial.Scenarios ?? []).Distinct().Count()) : 1;
        if (bytes > 0 && inputs.GetVolumeSpace(request.Layout.Root) is { } volume && volume.FreeBytes < bytes)
        {
            warn(TrialIssues.Space, $"Espace libre sur {volume.Name} : {FrenchFormat.Gigabytes(volume.FreeBytes)}, environ {FrenchFormat.Gigabytes(bytes)} nécessaires.", null, null);
        }
    }

    /// <summary>Réponses à fournir, et présence de celles de l'image.</summary>
    private static (TrialAnswer Answer, bool IsEmbedded) AnswerOf(TrialRequest request, TrialMediaKind media, IPlanInputs inputs)
    {
        var unattend = request.Preset.Unattend;
        if (request.Preset.System != PresetSystem.Windows || media == TrialMediaKind.Network)
        {
            return (TrialAnswer.None, true);
        }

        var exists = unattend.Enabled || !string.IsNullOrWhiteSpace(unattend.CustomAnswerFile);
        var isEmbedded = media switch
        {
            TrialMediaKind.Iso => Root(request, inputs, "autounattend.xml") ?? (exists && unattend.WriteToMedia),
            TrialMediaKind.Disk => exists && (unattend.EmbedInImage || request.Build is not null),
            _ => exists && unattend.EmbedInImage,
        };
        return isEmbedded ? (TrialAnswer.None, true) : (exists && string.IsNullOrWhiteSpace(unattend.CustomAnswerFile) ? TrialAnswer.Preset : TrialAnswer.Minimal, false);
    }

    private static void CheckAnswer(TrialRequest request, TrialMediaKind media, TrialAnswer answer, bool isEmbedded, TrialHardware hardware, bool isServer, bool isTooOld, Action<string, string, string?, string?> warn)
    {
        var unattend = request.Preset.Unattend;
        var own = answer != TrialAnswer.Minimal && unattend.Enabled && string.IsNullOrWhiteSpace(unattend.CustomAnswerFile);
        if (own && media == TrialMediaKind.Iso)
        {
            if (unattend.DiskLayout == DiskLayoutKind.None && unattend.TargetDisk.IsNumberOnly)
            {
                warn(TrialIssues.Unanswered, "Le fichier de réponses ne choisit pas le disque : l'installation attendra quelqu'un.", "unattend.diskLayout", null);
            }
            else if (DiskProblem(unattend, hardware.DiskSizeGb) is { } problem)
            {
                warn(TrialIssues.Disk, problem, "unattend.targetDisk", null);
            }
        }

        if (own && !UnattendAccounts.AreProvided(unattend, request.Preset.Domain, isServer))
        {
            warn(TrialIssues.Unanswered, "Aucun compte dans le fichier de réponses : le premier démarrage attendra quelqu'un.", "unattend.localAccounts", null);
        }

        // La question vient de l'image, et non de Windows : elle se pose aussi sur un serveur.
        if (own && unattend.ComputerNameMode == ComputerNameMode.Prompt)
        {
            warn(TrialIssues.Unanswered, "Nom d'ordinateur demandé pendant l'installation : le premier démarrage attendra quelqu'un.", "unattend.computerNameMode", null);
        }

        if (answer == TrialAnswer.Minimal && request.Preset.Trial.KeepMachine && request.Password is not { IsEmpty: false })
        {
            warn(TrialIssues.NoAccount, "Machine gardée : donnez un compte et son mot de passe, sinon personne ne pourra l'ouvrir.", "trial.keepMachine", null);
        }

        var enters = answer == TrialAnswer.Minimal || !string.IsNullOrWhiteSpace(request.User)
            || (unattend.LocalAccounts ?? []).Any(a => a is { IsAdministrator: true, Password.IsEmpty: false }) || unattend.AdministratorPassword is { IsEmpty: false };
        if (IsClosed(request.Preset))
        {
            warn(TrialIssues.NoAccount, $"Service {SessionService} désactivé ou retiré : la machine sera contrôlée éteinte, sur son disque.", "services.changes", null);
        }
        else if (isTooOld)
        {
            warn(TrialIssues.NoAccount, "Avant Windows 10 et Server 2016, pas de session par Hyper-V : machine contrôlée éteinte, sur son disque.", null, null);
        }
        else if (!enters && (isEmbedded || answer == TrialAnswer.Preset))
        {
            warn(TrialIssues.NoAccount, "Aucun administrateur avec mot de passe : la machine sera contrôlée éteinte, sur son disque.", "unattend.localAccounts", null);
        }
    }

    /// <summary>L'image n'a plus le service par lequel Hyper-V ouvre une session dans la machine.</summary>
    internal static bool IsClosed(Preset preset)
    {
        if (preset.System != PresetSystem.Windows)
        {
            return false;
        }

        var removed = (preset.Services.Remove ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
        return (preset.Services.Changes ?? []).LastOrDefault(c => SessionService.Equals(c?.Name?.Trim(), StringComparison.OrdinalIgnoreCase))?.StartMode == ServiceStartMode.Disabled
            || (Wildcard.IsMatchAny(SessionService, removed.Where(p => !p.StartsWith('!'))) && !Wildcard.IsMatchAny(SessionService, removed.Where(p => p.StartsWith('!')).Select(p => p[1..])));
    }

    /// <summary>Raison pour laquelle la règle du disque n'accepterait pas celui de la machine, seul ; null si elle l'accepte.</summary>
    private static string? DiskProblem(UnattendOptions unattend, int sizeGb)
    {
        var rule = unattend.TargetDisk;
        var decimalGb = sizeGb * 1.073741824;
        return Deployment.Disks.TargetDiskRule.Patterns(rule.Models).Count > 0 || Deployment.Disks.TargetDiskRule.Patterns(rule.SerialNumbers).Count > 0
                ? "La règle du disque nomme un modèle ou un numéro de série : la machine virtuelle n'en a pas de tel."
            : rule.MinSizeGb > decimalGb || rule.MaxSizeGb < decimalGb ? $"La règle du disque écarte celui de {sizeGb} Go de la machine."
            : rule.Choice == Deployment.Disks.TargetDiskChoice.NvmeThenSsd ? "La règle du disque cherche un NVMe ou un SSD : la machine virtuelle n'en a pas."
            : rule.Choice == Deployment.Disks.TargetDiskChoice.Number && unattend.DiskId > 0 ? $"La règle du disque vise le numéro {unattend.DiskId} : la machine n'a que le 0."
            : null;
    }

    private static ValidationIssue? Refusal(TrialScenario scenario, TrialRequest request, TrialMediaKind media, TrialHardware hardware, IPlanInputs inputs)
    {
        var options = request.Preset.Trial;
        ValidationIssue Issue(string code, string message, string? path = "trial.scenarios", string? detail = null) => new(IssueSeverity.Warning, code, message) { Path = path, Detail = detail };
        bool IsMissing(string? path) => request.FileOf(path) is { } file && inputs.IsAvailable && inputs.GetFileSize(file) is null;
        var name = TrialText.Name(scenario);
        if (request.Preset.System != PresetSystem.Windows && scenario != TrialScenario.Normal)
        {
            return Issue(TrialIssues.Scenario, $"« {name} » n'existe que pour une image Windows.");
        }

        switch (scenario)
        {
            case TrialScenario.TwoDisks or TrialScenario.Reinstall when media != TrialMediaKind.Iso:
                return Issue(TrialIssues.Scenario, $"« {name} » exige une ISO : ici, aucune installation ne choisit de disque.");
            case TrialScenario.TwoDisks when request.Preset.Unattend is { Enabled: true } unattend && TwoDiskProblem(unattend) is { } problem:
                return Issue(TrialIssues.Disk, problem, "unattend.targetDisk");
            case TrialScenario.Maintenance when string.IsNullOrWhiteSpace(options.Update) && string.IsNullOrWhiteSpace(options.Capability):
                return Issue(TrialIssues.Maintenance, "« Maintenance » : indiquez une mise à jour ou une capacité.", "trial.update");
            case TrialScenario.Maintenance when !string.IsNullOrWhiteSpace(options.Capability) && string.IsNullOrWhiteSpace(options.CapabilitySource) && hardware.Switch.Length == 0 && string.IsNullOrWhiteSpace(options.Update):
                return Issue(TrialIssues.Maintenance, "« Maintenance » : la capacité exige une ISO de fonctionnalités ou un réseau.", "trial.capabilitySource");
            case TrialScenario.Maintenance when IsMissing(options.Update):
                return Issue(TrialIssues.Maintenance, $"« Maintenance » : fichier introuvable, {ShortText.Path(options.Update!)}", "trial.update");
            case TrialScenario.Maintenance when IsMissing(options.CapabilitySource):
                return Issue(TrialIssues.Maintenance, $"« Maintenance » : fichier introuvable, {ShortText.Path(options.CapabilitySource!)}", "trial.capabilitySource");
            default:
                return null;
        }
    }

    /// <summary>Raison pour laquelle la règle du preset ne choisirait rien parmi deux disques ; null si elle choisit.</summary>
    private static string? TwoDiskProblem(UnattendOptions unattend) => unattend.TargetDisk.Choice switch
    {
        Deployment.Disks.TargetDiskChoice.Only => "Règle « seul disque » : avec deux disques, l'installation demande lequel effacer.",
        Deployment.Disks.TargetDiskChoice.Number when unattend.DiskId > 1 => $"La règle du disque vise le numéro {unattend.DiskId}, que cette machine n'a pas.",
        _ => null,
    };

    /// <summary>Le disque de données est placé, et taillé, pour que la règle du preset doive choisir l'autre.</summary>
    private static TrialDataDisk DataDisk(UnattendOptions unattend, int sizeGb) => unattend.TargetDisk.Choice switch
    {
        Deployment.Disks.TargetDiskChoice.Smallest => new TrialDataDisk(sizeGb + 40, First: true),
        Deployment.Disks.TargetDiskChoice.Largest => new TrialDataDisk(Math.Max(8, sizeGb / 2), First: true),
        _ => new TrialDataDisk(sizeGb + 40, First: unattend.DiskId == 1),
    };

    private static bool? Root(TrialRequest request, IPlanInputs inputs, string name) =>
        inputs.ListImage(request.Image)?.Any(f => f.Path.TrimStart('\\', '/').Equals(name, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> Additions(TrialRequest request, TrialMediaKind media, TrialAnswer answer, IReadOnlyList<TrialScenarioPlan> scenarios)
    {
        if (answer != TrialAnswer.None)
        {
            var place = media == TrialMediaKind.Iso ? "sur un second lecteur" : "dans la copie du disque";
            yield return answer == TrialAnswer.Preset ? $"Fichier de réponses du preset, {place}" : $"Fichier de réponses minimal, {place}, avec le compte {(string.IsNullOrWhiteSpace(request.User) ? TrialPlan.Account : request.User.Trim())}";
        }

        if (scenarios.Any(s => s.Scenario == TrialScenario.TwoDisks))
        {
            yield return "Second disque avec un fichier témoin";
        }

        if (request.Preset.System == PresetSystem.Windows)
        {
            yield return "Scripts de contrôle dans C:\\Windows\\Temp, effacés après usage";
        }
    }

    /// <summary>Réponses minimales : français, disque entier, un compte ouvert une fois.</summary>
    internal static string MinimalAnswer(TrialPlan plan, string password)
    {
        var secret = SecretValue.FromPlain(password);
        var source = plan.Request.Preset.Unattend;
        var options = new UnattendOptions
        {
            Enabled = true,
            Architecture = source.Architecture,
            UILanguage = source.UILanguage,
            InputLocale = source.InputLocale,
            SystemLocale = source.SystemLocale,
            UserLocale = source.UserLocale,
            TimeZone = source.TimeZone,
            EditionIndex = plan.Index,
            DiskLayout = DiskLayoutKind.UefiGptWithRecovery,
            BypassHardwareRequirements = plan.Hardware.MemoryMb < RequiredMemoryMb || !plan.Hardware.Tpm || plan.Hardware.SecureBoot == TrialSecureBoot.Off,
            DisableDynamicUpdate = plan.Isolated,
            LocalAccounts = [new LocalAccount { Name = plan.AccountName, Password = secret }],
            AutoLogon = new AutoLogonOptions { Enabled = true, Username = plan.AccountName, Password = secret, LogonCount = 1 },
            HideWirelessSetup = true,
        };
        return Generate(plan, options, new DomainJoinOptions(), SecretResolver.Basic);
    }

    internal static string PresetAnswer(TrialPlan plan, ISecretResolver secrets) => Generate(plan, plan.Request.Preset.Unattend, plan.Request.Preset.Domain, secrets);

    private static string Generate(TrialPlan plan, UnattendOptions options, DomainJoinOptions domain, ISecretResolver secrets) =>
        new UnattendGenerator().Generate(new UnattendRequest
        {
            Scenario = plan.Image.Kind == TrialMediaKind.Iso ? UnattendScenario.MediaInstall : UnattendScenario.ImageEmbedded,
            Options = options,
            Domain = domain,
            Secrets = secrets,
            HasNameScript = true,
            NetworkAdapters = plan.Request.Preset.Additions.NetworkAdapters,
        });
}
