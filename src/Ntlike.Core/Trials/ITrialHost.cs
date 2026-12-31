using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Trials;

/// <summary>Une machine d'essai n'a pas pu être créée, démarrée ou lue ; le message est destiné à l'utilisateur.</summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Toujours créée avec un message.")]
public sealed class TrialHostException(string message, string? detail = null, Exception? inner = null) : Exception(message, inner)
{
    public string? Detail { get; } = detail;
}

/// <summary>Ce qu'Hyper-V permet sur cet ordinateur.</summary>
public enum TrialHostState
{
    Ready,

    /// <summary>NTLike n'est pas lancé en administrateur.</summary>
    NotElevated,

    /// <summary>Cette édition de Windows a Hyper-V, qui n'est pas activé.</summary>
    NotEnabled,

    /// <summary>Activé, un redémarrage de l'ordinateur est attendu.</summary>
    RestartRequired,

    /// <summary>Cette édition de Windows n'a pas Hyper-V (Famille), ou l'ordinateur n'est pas sous Windows.</summary>
    NotSupported,

    /// <summary>La virtualisation du processeur est absente ou désactivée dans l'UEFI.</summary>
    NoVirtualization,

    /// <summary>Hyper-V est là, mais ne répond pas.</summary>
    Unavailable,
}

/// <summary>Commutateur virtuel de cet ordinateur.</summary>
/// <param name="Name">Nom dans Hyper-V.</param>
/// <param name="Type"><c>External</c>, <c>Internal</c> ou <c>Private</c>.</param>
public sealed record TrialSwitch(string Name, string Type);

/// <summary>État d'Hyper-V sur cet ordinateur.</summary>
public sealed record TrialHostStatus
{
    public TrialHostState State { get; init; }

    /// <summary>Édition de Windows.</summary>
    public string Edition { get; init; } = string.Empty;

    /// <summary>Mémoire libre, en Mo.</summary>
    public int FreeMemoryMb { get; init; }

    public int Processors { get; init; }

    public IReadOnlyList<TrialSwitch> Switches { get; init; } = [];

    /// <summary>Message d'Hyper-V.</summary>
    public string? Detail { get; init; }

    public TrialEngine Engine { get; init; }

    /// <summary>Ce qui manque, en une phrase ; null si tout est prêt.</summary>
    [JsonIgnore]
    public string? Problem => State switch
    {
        TrialHostState.Ready => null,
        _ when Engine == TrialEngine.Qemu => "QEMU et OVMF manquent sur cet ordinateur : paquets qemu-system-x86 et ovmf.",
        TrialHostState.NotElevated => "Hyper-V exige que NTLike soit lancé en administrateur.",
        TrialHostState.NotEnabled => "Hyper-V n'est pas activé sur cet ordinateur.",
        TrialHostState.RestartRequired => "Hyper-V sera prêt après un redémarrage de l'ordinateur.",
        TrialHostState.NotSupported when Edition.Length > 0 => $"{Edition} n'a pas Hyper-V : il faut une édition Pro, Entreprise, Éducation ou Server.",
        TrialHostState.NotSupported => "Hyper-V n'existe que sous Windows.",
        TrialHostState.NoVirtualization => "La virtualisation du processeur est désactivée dans l'UEFI de cet ordinateur.",
        _ => "Hyper-V ne répond pas.",
    };
}

/// <summary>Machine à créer. Tout ce qu'elle a est dans <see cref="Folder"/>.</summary>
public sealed record TrialMachine
{
    /// <summary>Début du nom de toutes les machines d'essai.</summary>
    public const string Prefix = "NTLike-Essai-";

    public required string Name { get; init; }

    /// <summary>Identifiant de l'essai d'une machine, d'après son nom ; null si ce n'est pas celui d'une machine d'essai.</summary>
    internal static string? TrialOf(string name) =>
        name.StartsWith(Prefix, StringComparison.Ordinal) && name.LastIndexOf('-') is var end && end > Prefix.Length ? name[Prefix.Length..end] : null;

    /// <summary>Dossier de ses disques, effacé avec elle.</summary>
    public required string Folder { get; init; }

    public TrialEngine Engine { get; init; }

    public PresetSystem System { get; init; }

    public TrialMediaKind Media { get; init; }

    public string MediaPath { get; init; } = string.Empty;

    /// <summary>Édition appliquée (<see cref="TrialMediaKind.Wim"/>).</summary>
    public int MediaIndex { get; init; } = 1;

    /// <summary>L'ISO attend une touche au démarrage, ou rien ne dit le contraire.</summary>
    public bool AsksForKey { get; init; }

    public TrialHardware Hardware { get; init; } = new();

    /// <summary>Mémoire en dessous de laquelle Windows ne démarre plus bien.</summary>
    internal const int LowestMemoryMb = 1536;

    /// <summary>Mémoire en dessous de laquelle l'installation refuse la machine : quand l'ordinateur en manque, elle n'est pas baissée plus.</summary>
    public int LeastMemoryMb { get; init; } = LowestMemoryMb;

    /// <summary>Fichier de réponses donné à côté de l'image ; effacé dès que la machine est créée.</summary>
    public string? AnswerFile { get; init; }

    /// <summary>Second disque, qui porte des données ; null sans lui.</summary>
    public TrialDataDisk? DataDisk { get; init; }

    /// <summary>ISO reliée en plus, que le système lit pendant la maintenance.</summary>
    public string? ExtraIso { get; init; }

    /// <summary>Dossier des journaux de NTLike dans la machine.</summary>
    public string LogDirectory { get; init; } = PostSetup.PostSetupPaths.DefaultLogDirectory;

    public string SystemDisk => WinPath.Combine(Folder, Engine == TrialEngine.Qemu ? "systeme.qcow2" : "systeme.vhdx");

    public string DataDiskPath => WinPath.Combine(Folder, "donnees.vhdx");

    public string AnswerDisc => WinPath.Combine(Folder, "reponses.iso");
}

/// <summary>Disque de données d'une machine à deux disques.</summary>
/// <param name="SizeGb">Taille.</param>
/// <param name="First">Il porte le numéro 0 ; sinon le numéro 1.</param>
public sealed record TrialDataDisk(int SizeGb, bool First);

/// <summary>Compte de la machine qui sert à la contrôler. Le mot de passe n'est ni montré ni écrit.</summary>
public sealed class TrialAccount(string user, string password)
{
    public string User { get; } = user;

    internal string Password { get; } = password;

    public override string ToString() => User;
}

/// <summary>Pourquoi le système de la machine n'a pas répondu.</summary>
public enum TrialGuestAnswer
{
    /// <summary>Il a répondu.</summary>
    Ok,

    /// <summary>Aucun compte à essayer.</summary>
    NoAccount,

    /// <summary>Pas encore de session possible.</summary>
    Unreachable,

    /// <summary>Tous les comptes sont refusés.</summary>
    Refused,
}

/// <summary>Installation vue de l'intérieur de la machine.</summary>
public sealed record TrialGuestState
{
    public string Name { get; init; } = string.Empty;

    /// <summary>Utilisateur dont la session est ouverte à l'écran.</summary>
    public string User { get; init; } = string.Empty;

    /// <summary>Temps depuis le démarrage du système, en secondes.</summary>
    public int Uptime { get; init; }

    /// <summary>L'installation de Windows n'est pas finie.</summary>
    public bool Setup { get; init; }

    /// <summary>L'image porte une post-installation de NTLike.</summary>
    public bool PostSetup { get; init; }

    public bool PostSetupDone { get; init; }

    /// <summary>La post-installation a commencé, et n'est pas finie.</summary>
    public bool PostSetupRunning { get; init; }

    /// <summary>L'image a quelque chose à faire à la première ouverture de session.</summary>
    public bool FirstLogon { get; init; }

    public bool FirstLogonDone { get; init; }

    /// <summary>Windows ouvrira la session de lui-même.</summary>
    public bool AutoLogon { get; init; }

    /// <summary>Un redémarrage est demandé pour finir.</summary>
    public bool RestartPending { get; init; }

    /// <summary>L'installation est finie : plus rien ne viendra de lui-même.</summary>
    [JsonIgnore]
    public bool IsOver => !Setup && !RestartPending && Uptime >= 60
        && (!PostSetup || PostSetupDone)
        && (FirstLogonDone || !FirstLogon || (!AutoLogon && User.Length == 0));
}

/// <summary>État d'une machine d'essai.</summary>
public sealed record TrialMachineState
{
    public bool Exists { get; init; } = true;

    public bool Running { get; init; }

    /// <summary>Les services d'intégration du système répondent.</summary>
    public bool Heartbeat { get; init; }

    /// <summary>Temps depuis le démarrage de la machine, en secondes.</summary>
    public int Uptime { get; init; }

    /// <summary>Processeur utilisé, en pour cent.</summary>
    public int Cpu { get; init; }

    /// <summary>Adresse MAC de sa carte, sans séparateurs.</summary>
    public string Address { get; init; } = string.Empty;

    /// <summary>Système et version que la machine annonce.</summary>
    public string System { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public TrialGuestAnswer Answer { get; init; } = TrialGuestAnswer.NoAccount;

    /// <summary>Raison donnée par Windows.</summary>
    public string? AnswerDetail { get; init; }

    public TrialGuestState? Guest { get; init; }
}

/// <summary>Travail fait dans la machine : des fichiers posés dans un dossier temporaire, un script, un résultat ; le dossier est ensuite effacé.</summary>
public sealed class TrialGuestJob
{
    /// <summary>Script lancé, l'un de <see cref="Files"/>.</summary>
    public required string Main { get; init; }

    public string Arguments { get; init; } = string.Empty;

    /// <summary>Fichiers texte, par nom.</summary>
    public IReadOnlyDictionary<string, string> Files { get; init; } = new Dictionary<string, string>();

    /// <summary>Fichiers de cet ordinateur, copiés à côté.</summary>
    public IReadOnlyList<string> Copies { get; init; } = [];

    /// <summary>Secrets cherchés dans la machine, par nom : donnés à la mémoire du script, jamais à un fichier.</summary>
    internal IReadOnlyDictionary<string, string> Secrets { get; init; } = new Dictionary<string, string>();

    /// <summary>Temps laissé au script ; au-delà, il est arrêté et ses fichiers sont effacés.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(30);
}

/// <summary>Machine d'essai trouvée dans Hyper-V, ou dossier d'essai resté sur le disque.</summary>
public sealed record TrialLeftover
{
    /// <summary>Machine ; vide si seul son dossier reste.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Identifiant dans Hyper-V.</summary>
    public string MachineId { get; init; } = string.Empty;

    public string Folder { get; init; } = string.Empty;

    /// <summary>L'utilisateur a voulu la garder.</summary>
    public bool Kept { get; init; }

    /// <summary>Son essai tourne encore.</summary>
    public bool Busy { get; init; }

    /// <summary>Place prise, en octets.</summary>
    public long Bytes { get; init; }
}

/// <summary>Machines d'essai de cet ordinateur. Seules celles que NTLike a créées et marquées sont lues, arrêtées ou effacées.</summary>
public interface ITrialHost
{
    TrialEngine Engine => TrialEngine.HyperV;

    Task<TrialHostStatus> ReadStatusAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default);

    /// <summary>Active Hyper-V. Rend vrai si l'ordinateur doit redémarrer ; il n'est jamais redémarré d'ici.</summary>
    Task<bool> EnableAsync(WorkspaceLayout layout, Action<string>? output = null, CancellationToken cancellationToken = default);

    /// <summary>Crée la machine, éteinte. Rend ce qui diffère de la demande.</summary>
    Task<IReadOnlyList<string>> CreateAsync(TrialMachine machine, WorkspaceLayout layout, Action<string>? output = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Démarre la machine ; <paramref name="fromMedia"/> : sur le support, comme la première fois. Rend ce qui diffère de la demande, ou null.
    /// </summary>
    Task<string?> StartAsync(TrialMachine machine, bool fromMedia, WorkspaceLayout layout, CancellationToken cancellationToken = default);

    /// <summary>Éteint la machine ; <paramref name="cut"/> : comme une coupure de courant.</summary>
    Task StopAsync(TrialMachine machine, bool cut, WorkspaceLayout layout, CancellationToken cancellationToken = default);

    Task<TrialMachineState> ReadAsync(TrialMachine machine, IReadOnlyList<TrialAccount> accounts, WorkspaceLayout layout, CancellationToken cancellationToken = default);

    /// <summary>Écran de la machine, en JPEG ; null s'il n'est pas lisible.</summary>
    Task<byte[]?> CaptureAsync(TrialMachine machine, WorkspaceLayout layout, CancellationToken cancellationToken = default);

    /// <summary>La machine a demandé, sur son port série, un nom pour ouvrir une session : son système a démarré. Faux si rien ne le dit.</summary>
    bool HasLogin(TrialMachine machine) => false;

    /// <summary>Exécute un travail dans la machine et rend l'objet JSON qu'il écrit.</summary>
    /// <exception cref="TrialHostException">Machine injoignable, ou script sans résultat.</exception>
    Task<string> RunAsync(TrialMachine machine, IReadOnlyList<TrialAccount> accounts, TrialGuestJob job, WorkspaceLayout layout, CancellationToken cancellationToken = default);

    /// <summary>Partitions et contenu du disque de données ; la machine est éteinte, ou pas encore démarrée.</summary>
    Task<string> FingerprintAsync(TrialMachine machine, WorkspaceLayout layout, CancellationToken cancellationToken = default);

    /// <summary>Garde la machine : elle n'est plus effacée par l'essai suivant.</summary>
    Task KeepAsync(TrialMachine machine, WorkspaceLayout layout, CancellationToken cancellationToken = default);

    Task RemoveAsync(TrialMachine machine, WorkspaceLayout layout, CancellationToken cancellationToken = default);

    /// <summary>Machines et dossiers d'essai qui existent encore.</summary>
    Task<IReadOnlyList<TrialLeftover>> FindAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default);

    Task RemoveAsync(TrialLeftover leftover, WorkspaceLayout layout, CancellationToken cancellationToken = default);
}
