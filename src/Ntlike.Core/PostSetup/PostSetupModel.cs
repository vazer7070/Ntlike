using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup.Embedding;
using Ntlike.Core.Presets;

namespace Ntlike.Core.PostSetup;

/// <summary>Logiciel retenu (activé et valide), dans l'ordre d'exécution.</summary>
internal sealed class PlannedSoftware
{
    public required SoftwareItem Item { get; init; }

    /// <summary>Position dans <see cref="PostSetupOptions.Software"/>.</summary>
    public required int Index { get; init; }

    /// <summary>Clé stable <c>NN-nom</c> (dossier <c>Software\NN-nom</c>).</summary>
    public required string Key { get; init; }

    public required string DisplayName { get; init; }

    public required IReadOnlyList<int> SuccessExitCodes { get; init; }

    /// <summary>Source locale développée (fichier), copiée dans l'image ; null pour une URL ou un paquet.</summary>
    public string? LocalSource { get; init; }

    /// <summary>Copie du dossier entier de <see cref="LocalSource"/>.</summary>
    public bool CopyFolder { get; init; }

    /// <summary>URL https téléchargée sur le poste.</summary>
    public string? Url { get; init; }

    /// <summary>URL affichable dans les journaux (sans requête ni fragment).</summary>
    public string? DisplayUrl { get; init; }

    /// <summary>Nom du fichier dans <see cref="Folder"/> (copié ou téléchargé) ; null pour un paquet ou une commande.</summary>
    public string? FileName { get; init; }

    public string? Sha256 { get; init; }

    /// <summary>Extras communs aux logiciels et aux scripts.</summary>
    public PlannedExecution Execution { get; init; } = new();

    /// <summary>Détection retenue ; null = aucune.</summary>
    public SoftwareDetection? Detection { get; init; }

    /// <summary>Récupération pendant la construction ; null = installateur local ou téléchargé par le poste.</summary>
    public SoftwareDownload? Download { get; init; }

    /// <summary>Installé seul, par un paquet qui contient ses fichiers (snapin FOG).</summary>
    public bool Standalone { get; set; }

    public string Folder => Standalone ? PostSetupPaths.StandaloneFilesFolder : PayloadConventions.SoftwareFolder + @"\" + Key;

    public PostSetupPhase Phase => Item.Phase;

    public bool NeedsNetwork => Download is null && (Item.Kind is SoftwareKind.Winget or SoftwareKind.Chocolatey || Url is not null);

    /// <summary>Un dossier <c>Software\NN-nom</c> peut exister sur le poste.</summary>
    public bool HasFolder => FileName is not null || Download is not null;

    /// <summary>Peut être confié à la tâche planifiée de report (phase SetupComplete, dépendant du réseau).</summary>
    public bool Deferrable => !Standalone && Phase == PostSetupPhase.SetupComplete && NeedsNetwork;
}

/// <summary>Exécution d'un logiciel ou d'un script : dossier de travail, arguments secrets, conditions et redémarrage.</summary>
internal sealed class PlannedExecution
{
    /// <summary>Dossier de travail sur le poste ; null = dossier du fichier.</summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>Fichier des arguments secrets, relatif à la racine de la charge utile ; null = aucun.</summary>
    public string? SecretFile { get; init; }

    /// <summary>Arguments secrets en clair (écrits seulement dans <see cref="SecretFile"/>).</summary>
    public string? SecretText { get; init; }

    /// <summary>Conditions retenues ; null = toujours exécuté.</summary>
    public DeploymentConditions? Conditions { get; init; }

    public RestartBehavior RestartAfter { get; init; }
}

/// <summary>Script personnalisé retenu.</summary>
internal sealed class PlannedScript
{
    public required ScriptItem Item { get; init; }

    public required int Index { get; init; }

    public required string Key { get; init; }

    public required string DisplayName { get; init; }

    /// <summary>
    /// Chemin relatif à la racine de la charge utile (<c>Scripts\Custom\NN-nom.ps1</c>, ou <c>Scripts\Secrets\NN-nom.ps1</c>
    /// pour un script sensible de la phase SetupComplete).
    /// </summary>
    public required string RelativePath { get; init; }

    /// <summary>Écrit dans le dossier des secrets (ACL restreinte à SYSTEM et aux Administrateurs, supprimé par PostSetup.ps1).</summary>
    public bool InSecretsFolder { get; init; }

    /// <summary>Contenu à écrire (script en ligne), fins de ligne normalisées ; null si copié depuis <see cref="LocalSource"/>.</summary>
    public string? Content { get; init; }

    public TextFileEncoding Encoding { get; init; } = TextFileEncoding.Utf8Bom;

    /// <summary>Extras communs aux logiciels et aux scripts.</summary>
    public PlannedExecution Execution { get; init; } = new();

    /// <summary>Fichier source développé (copié dans l'image).</summary>
    public string? LocalSource { get; init; }

    public PostSetupPhase Phase => Item.Phase;

    public bool Sensitive => Item.ContainsSecret;

    /// <summary>Supprimé juste après son exécution (secret, hors phase de chaque utilisateur).</summary>
    public bool RemoveAfterRun => Item.ContainsSecret && Item.Phase != PostSetupPhase.EveryUserFirstLogon;
}

/// <summary>Commande de première session du preset, lancée par FirstLogon.ps1.</summary>
/// <param name="Number">Ligne de la commande dans <see cref="PostSetupPaths.FirstLogonCommandsFileName"/>, à partir de 1.</param>
/// <param name="CommandLine">Ligne de commande.</param>
/// <param name="DisplayName">Nom dans les journaux, sans la ligne de commande, qui peut contenir un mot de passe.</param>
internal sealed record PlannedCommand(int Number, string CommandLine, string DisplayName);

/// <summary>Extrait contribué retenu.</summary>
internal sealed class PlannedHook
{
    public required PostSetupHook Hook { get; init; }

    public required string Key { get; init; }

    public required string DisplayName { get; init; }

    /// <summary>Code PowerShell, fins de ligne CRLF.</summary>
    public required string Code { get; init; }

    /// <summary>Fichier séparé (extrait sensible), relatif à la racine de la charge utile ; null = code incorporé.</summary>
    public string? RelativeFile { get; init; }

    /// <summary>Secrets sortis de <see cref="Code"/>, écrits à côté de <see cref="RelativeFile"/> (<see cref="HookSecrets"/>).</summary>
    public IReadOnlyList<string> Secrets { get; init; } = [];

    public bool Sensitive => Hook.ContainsSecret;
}

/// <summary>Résultat de l'analyse du preset et des contributions pour l'édition courante.</summary>
internal sealed class PostSetupModel
{
    public required string PresetName { get; init; }

    public required DateTimeOffset Timestamp { get; init; }

    /// <summary>Dossier des journaux sur le poste, forme <c>.cmd</c> (<c>%SystemRoot%\Logs\NTLike</c>).</summary>
    public required string LogDirectory { get; init; }

    public List<PlannedSoftware> Software { get; } = new();

    public List<PlannedScript> Scripts { get; } = new();

    /// <summary>Commandes de première session que FirstLogon.ps1 lance ; vide quand le fichier de réponses les garde.</summary>
    public List<PlannedCommand> Commands { get; } = new();

    public List<PlannedHook> SystemHooks { get; } = new();

    public List<PlannedHook> UserHooks { get; } = new();

    /// <summary>Déclencheur choisi pour la phase système.</summary>
    public PostSetupLaunch Launch { get; init; }

    /// <summary>Un fichier de réponses de NTLike lance aussi la phase, dans la passe specialize.</summary>
    public bool LaunchedBySpecialize { get; set; }

    public bool WaitForNetwork { get; init; }

    public int NetworkTimeoutSeconds { get; init; }

    public bool CleanupAnswerFiles { get; init; }

    public bool DeletePayload { get; init; }

    public bool RebootWhenDone { get; init; }

    /// <summary>Redémarrages intermédiaires permis dans une phase.</summary>
    public int MaximumRestarts { get; init; }

    /// <summary>
    /// Ouvertures de session automatiques choisies dans le preset, pour un administrateur : les scripts les rendent à la fin de
    /// la première session. Null sinon.
    /// </summary>
    public (string User, int Count)? AutoLogon { get; init; }

    /// <summary>
    /// Windows peut garder le mot de passe d'une ouverture automatique au nombre limité : fichier de réponses de NTLike qui en demande
    /// une (vrai), ou fichier de l'administrateur, lu sur le poste (null).
    /// </summary>
    public bool? CountedLogon { get; init; } = false;

    /// <summary>La tâche de report supprime ce mot de passe : personne d'autre ne le fait quand les fichiers de réponses restent.</summary>
    public bool WatchesLogonPassword => !CleanupAnswerFiles && CountedLogon != false;

    public bool WingetUseClientModule { get; init; }

    public string ChocolateyBootstrapUrl { get; init; } = string.Empty;

    /// <summary>Script du rapport de l'ordinateur ; null = aucun rapport.</summary>
    public string? Report { get; init; }

    /// <summary>Script qui compare Windows au preset et refait ses retraits ; null si rien ne l'utilise.</summary>
    public string? Installed { get; init; }

    /// <summary>Script des étapes Secure Boot ; null si le preset n'en demande pas.</summary>
    public string? SecureBoot { get; init; }

    /// <summary>La phase système enregistre la tâche qui refait les retraits après une mise à jour de Windows.</summary>
    public bool RemovesAgain { get; init; }

    /// <summary>
    /// Le fichier de réponses lance aussi FirstLogon.ps1 (commande FirstLogonCommands). La valeur RunOnce de la machine le lance
    /// toujours : Windows peut perdre les commandes du fichier de réponses.
    /// </summary>
    public bool LaunchedByAnswerFile { get; set; }

    /// <summary>Le preset contient au moins un élément activé (même invalide) : les problèmes sont pertinents.</summary>
    public bool HasCandidates { get; init; }

    /// <summary>Repère de la génération : son heure, ou une empreinte pour un paquet qui ne doit changer qu'avec son contenu.</summary>
    public string BuildStamp
    {
        get => field ?? Stamp(Timestamp);
        set;
    }

    /// <summary>Repère d'une construction.</summary>
    public static string Stamp(DateTimeOffset timestamp) => timestamp.ToUniversalTime().ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);

    public IEnumerable<PlannedSoftware> SoftwareFor(PostSetupPhase phase) => Software.Where(s => s.Phase == phase);

    public IEnumerable<PlannedScript> ScriptsFor(PostSetupPhase phase) => Scripts.Where(s => s.Phase == phase);

    public bool HasPhase(PostSetupPhase phase) => SoftwareFor(phase).Any() || ScriptsFor(phase).Any();

    public bool NeedsFirstLogon => HasPhase(PostSetupPhase.FirstLogon) || Commands.Count > 0;

    public bool NeedsUserFirstLogon => HasPhase(PostSetupPhase.EveryUserFirstLogon) || UserHooks.Count > 0;

    public bool NeedsPostSetup =>
        HasPhase(PostSetupPhase.SetupComplete) || SystemHooks.Count > 0 || RebootWhenDone || CleanupAnswerFiles || Report is not null || RemovesAgain;

    public bool NeedsDeferred => NeedsPostSetup && (CleanupAnswerFiles || WatchesLogonPassword || Software.Any(s => s.Deferrable));

    public bool HasWork => NeedsPostSetup || NeedsFirstLogon || NeedsUserFirstLogon;
}
