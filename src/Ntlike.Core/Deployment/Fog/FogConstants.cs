namespace Ntlike.Core.Deployment.Fog;

/// <summary>Identifiants des types de tâches FOG (table <c>taskTypes</c>, FOG 1.8). Les identifiants 9 et 21 à 24 n'existent plus.</summary>
public static class FogTaskTypes
{
    /// <summary>Déploiement (unicast).</summary>
    public const int Deploy = 1;

    /// <summary>Capture.</summary>
    public const int Capture = 2;

    /// <summary>Démarrage de FOS en mode débogage (console, sans tâche d'image).</summary>
    public const int Debug = 3;

    /// <summary>Memtest86+.</summary>
    public const int Memtest = 4;

    /// <summary>Test du disque (TestDisk).</summary>
    public const int TestDisk = 5;

    /// <summary>Test de surface du disque (recherche de secteurs défectueux).</summary>
    public const int DiskSurfaceTest = 6;

    /// <summary>Récupération de fichiers (PhotoRec).</summary>
    public const int Recover = 7;

    /// <summary>Déploiement multicast (groupe).</summary>
    public const int Multicast = 8;

    /// <summary>Inventaire matériel.</summary>
    public const int HardwareInventory = 10;

    /// <summary>Réinitialisation de mot de passe Windows.</summary>
    public const int PasswordReset = 11;

    /// <summary>Déploiement de tous les snapins associés à l'hôte.</summary>
    public const int AllSnapins = 12;

    /// <summary>Déploiement d'un seul snapin.</summary>
    public const int SingleSnapin = 13;

    /// <summary>Réveil réseau (Wake-on-LAN).</summary>
    public const int WakeUp = 14;

    /// <summary>Déploiement en mode débogage.</summary>
    public const int DeployDebug = 15;

    /// <summary>Capture en mode débogage.</summary>
    public const int CaptureDebug = 16;

    /// <summary>Déploiement sans snapins.</summary>
    public const int DeployNoSnapins = 17;

    /// <summary>Effacement rapide du disque.</summary>
    public const int FastWipe = 18;

    /// <summary>Effacement normal du disque.</summary>
    public const int NormalWipe = 19;

    /// <summary>Effacement complet du disque.</summary>
    public const int FullWipe = 20;

    /// <summary>Inscription d'une clé Secure Boot.</summary>
    public const int EnrollSecureBootKey = 25;

    /// <summary>« Enroll Secure Boot (TEST - force DB write) ».</summary>
    public const int EnrollSecureBootTest = 26;

    /// <summary>Test de performances.</summary>
    public const int PerformanceTest = 27;

    /// <summary>Diagnostics du disque.</summary>
    public const int DiskDiagnostics = 28;

    /// <summary>Inventaire du micrologiciel.</summary>
    public const int FirmwareInventory = 29;

    /// <summary>Mise à jour du micrologiciel.</summary>
    public const int FirmwareUpdate = 30;

    /// <summary>Découverte réseau.</summary>
    public const int NetworkDiscovery = 31;

    /// <summary>Mise à jour de la liste de révocation Secure Boot (DBX).</summary>
    public const int SecureBootDbxUpdate = 32;

    /// <summary>Libellé français d'un type de tâche.</summary>
    public static string Describe(int? taskTypeId) => taskTypeId switch
    {
        Deploy => "Déploiement",
        Capture => "Capture",
        Debug => "Console de dépannage",
        Memtest => "Test de la mémoire",
        TestDisk => "Récupération de partitions (TestDisk)",
        DiskSurfaceTest => "Test de la surface du disque",
        Recover => "Récupération de fichiers",
        Multicast => "Déploiement multicast",
        HardwareInventory => "Inventaire matériel",
        PasswordReset => "Réinitialisation d'un mot de passe",
        AllSnapins => "Tous les snapins",
        SingleSnapin => "Un snapin",
        WakeUp => "Réveil par le réseau",
        DeployDebug => "Déploiement avec console",
        CaptureDebug => "Capture avec console",
        DeployNoSnapins => "Déploiement sans snapins",
        FastWipe => "Effacement rapide du disque",
        NormalWipe => "Effacement du disque",
        FullWipe => "Effacement complet du disque",
        EnrollSecureBootKey => "Inscription de la clé Secure Boot",
        EnrollSecureBootTest => "Essai d'inscription de la clé Secure Boot",
        PerformanceTest => "Test de performance",
        DiskDiagnostics => "Diagnostic du disque",
        FirmwareInventory => "Inventaire des firmwares",
        FirmwareUpdate => "Mise à jour des firmwares",
        NetworkDiscovery => "Découverte du réseau",
        SecureBootDbxUpdate => "Mise à jour de la liste de révocation Secure Boot",
        null => "Tâche inconnue",
        _ => "Tâche de type " + taskTypeId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary>La tâche efface ou remplace le contenu du disque du poste.</summary>
    public static bool ErasesDisk(int taskTypeId) =>
        taskTypeId is Deploy or Multicast or DeployDebug or DeployNoSnapins or FastWipe or NormalWipe or FullWipe;
}

/// <summary>États des tâches FOG (table <c>taskStates</c>). « No Report » n'a pas d'identifiant fixe (le chercher par nom).</summary>
public static class FogTaskStates
{
    /// <summary>En file d'attente.</summary>
    public const int Queued = 1;

    /// <summary>Machine enregistrée auprès du serveur (check-in).</summary>
    public const int CheckedIn = 2;

    /// <summary>En cours.</summary>
    public const int InProgress = 3;

    /// <summary>Terminée avec succès.</summary>
    public const int Complete = 4;

    /// <summary>Annulée.</summary>
    public const int Cancelled = 5;

    /// <summary>En échec.</summary>
    public const int Failed = 6;

    /// <summary>Tâche active (en file, enregistrée ou en cours), comme <c>GET /task/current</c>.</summary>
    public static bool IsActive(int? stateId) => stateId is Queued or CheckedIn or InProgress;

    /// <summary>Tâche terminée (réussie, annulée ou en échec).</summary>
    public static bool IsFinished(int? stateId) => stateId is Complete or Cancelled or Failed;

    /// <summary>Libellé français d'un état connu.</summary>
    public static string Describe(int? stateId) => stateId switch
    {
        Queued => "en file d'attente",
        CheckedIn => "machine enregistrée",
        InProgress => "en cours",
        Complete => "terminée",
        Cancelled => "annulée",
        Failed => "en échec",
        null => "inconnu",
        _ => $"état {stateId}",
    };
}

/// <summary>Systèmes d'exploitation FOG (<c>osID</c>). FOS traite 9, 10 et 11 comme la classe « winmodern ».</summary>
public static class FogOperatingSystems
{
    /// <summary>Windows 2000 ou XP.</summary>
    public const int Windows2000OrXp = 1;

    /// <summary>Windows Vista.</summary>
    public const int WindowsVista = 2;

    /// <summary>Windows 98.</summary>
    public const int Windows98 = 3;

    /// <summary>Autre version de Windows.</summary>
    public const int WindowsOther = 4;

    /// <summary>Windows 7.</summary>
    public const int Windows7 = 5;

    /// <summary>Windows 8.</summary>
    public const int Windows8 = 6;

    /// <summary>Windows 8.1.</summary>
    public const int Windows81 = 7;

    /// <summary>Apple macOS.</summary>
    public const int AppleMacOs = 8;

    /// <summary>Windows 10.</summary>
    public const int Windows10 = 9;

    /// <summary>Windows 11.</summary>
    public const int Windows11 = 10;

    /// <summary>Windows Server.</summary>
    public const int WindowsServer = 11;

    /// <summary>Linux.</summary>
    public const int Linux = 50;

    /// <summary>ChromiumOS.</summary>
    public const int ChromiumOs = 51;

    /// <summary>Autre système.</summary>
    public const int Other = 99;
}

/// <summary>Types d'image FOG (<c>imageTypeID</c>).</summary>
public static class FogImageTypes
{
    /// <summary>Disque unique, redimensionnable (<c>n</c>).</summary>
    public const int SingleDiskResizable = 1;

    /// <summary>Plusieurs partitions, disque unique, non redimensionnable (<c>mps</c>).</summary>
    public const int MultiplePartitionsSingleDisk = 2;

    /// <summary>Plusieurs partitions, tous les disques, non redimensionnable (<c>mpa</c>).</summary>
    public const int MultiplePartitionsAllDisks = 3;

    /// <summary>Image brute secteur par secteur (<c>dd</c>, lent).</summary>
    public const int Raw = 4;
}

/// <summary>Types de partition FOG (<c>imagePartitionTypeID</c>).</summary>
public static class FogImagePartitionTypes
{
    /// <summary>Tout le disque (<c>all</c>).</summary>
    public const int Everything = 1;

    /// <summary>Table des partitions et MBR uniquement (<c>mbr</c>).</summary>
    public const int PartitionTableAndMbrOnly = 2;

    /// <summary>Identifiant « Partition N only » (N de 1 à 10 → identifiants 3 à 12).</summary>
    public static int PartitionOnly(int partitionNumber)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(partitionNumber, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(partitionNumber, 10);
        return partitionNumber + 2;
    }
}

/// <summary>Formats d'image FOG (champ <c>format</c>, chaîne d'un caractère).</summary>
public static class FogImageFormats
{
    /// <summary>Partclone compressé en gzip.</summary>
    public const string PartcloneGzip = "0";

    /// <summary>Partimage (ancien format).</summary>
    public const string Partimage = "1";

    /// <summary>Partclone compressé en gzip, découpé en fichiers de 200 Mio.</summary>
    public const string PartcloneGzipSplit200MiB = "2";

    /// <summary>Partclone non compressé.</summary>
    public const string PartcloneUncompressed = "3";

    /// <summary>Partclone non compressé, découpé en fichiers de 200 Mio.</summary>
    public const string PartcloneUncompressedSplit200MiB = "4";

    /// <summary>Partclone Zstd (valeur par défaut de l'interface).</summary>
    public const string PartcloneZstd = "5";

    /// <summary>Partclone Zstd, découpé en fichiers de 200 Mio.</summary>
    public const string PartcloneZstdSplit200MiB = "6";
}

/// <summary>Visibilité d'une entrée du menu iPXE (<c>regMenu</c> de <c>pxemenuoptions</c>).</summary>
public static class FogPxeMenuVisibility
{
    /// <summary>Hôtes non enregistrés uniquement.</summary>
    public const int NotRegistered = 0;

    /// <summary>Hôtes enregistrés uniquement.</summary>
    public const int Registered = 1;

    /// <summary>Tous les hôtes (enregistrés ou non).</summary>
    public const int AllHosts = 2;

    /// <summary>Menu de débogage.</summary>
    public const int Debug = 3;

    /// <summary>Menu avancé.</summary>
    public const int Advanced = 4;

    /// <summary>Menu avancé, accessible après authentification.</summary>
    public const int AdvancedLoginRequired = 5;

    /// <summary>Hôtes en attente d'approbation de leur enregistrement.</summary>
    public const int PendingRegistered = 6;

    /// <summary>Entrée non affichée dans le menu.</summary>
    public const int DoNotList = 7;
}

/// <summary>Codes d'erreur (<c>code</c>) des réponses RFC 9457 de l'API FOG v1. Brancher sur le code, jamais sur le texte.</summary>
public static class FogProblemCodes
{
    /// <summary>Requête invalide.</summary>
    public const string RequestInvalid = "request.invalid";

    /// <summary>Le corps de la requête n'est pas un objet JSON.</summary>
    public const string RequestBodyNotObject = "request.body_not_object";

    /// <summary>Filtre de liste inconnu.</summary>
    public const string RequestUnknownFilter = "request.unknown_filter";

    /// <summary>Méthode HTTP non autorisée sur cette ressource.</summary>
    public const string RequestMethodNotAllowed = "request.method_not_allowed";

    /// <summary>Requête refusée par le serveur.</summary>
    public const string RequestRefused = "request.refused";

    /// <summary>Conflit avec l'état actuel de la ressource.</summary>
    public const string RequestConflict = "request.conflict";

    /// <summary>Ressource déjà existante (doublon).</summary>
    public const string ResourceDuplicate = "resource.duplicate";

    /// <summary>Requête trop volumineuse.</summary>
    public const string RequestTooLarge = "request.too_large";

    /// <summary>Précondition (<c>If-Match</c>) non satisfaite.</summary>
    public const string RequestPreconditionFailed = "request.precondition_failed";

    /// <summary>Clé d'idempotence invalide.</summary>
    public const string IdempotencyKeyInvalid = "idempotency.key_invalid";

    /// <summary>Clé d'idempotence déjà utilisée pour une autre requête.</summary>
    public const string IdempotencyKeyReused = "idempotency.key_reused";

    /// <summary>Requête de même clé d'idempotence encore en cours.</summary>
    public const string IdempotencyInProgress = "idempotency.in_progress";

    /// <summary>Limite de débit dépassée.</summary>
    public const string RateLimitExceeded = "rate_limit.exceeded";

    /// <summary>Trop d'échecs d'authentification.</summary>
    public const string RateLimitAuthFailures = "rate_limit.auth_failures";

    /// <summary>Serveur occupé.</summary>
    public const string ServerBusy = "server.busy";

    /// <summary>Authentification requise.</summary>
    public const string AuthUnauthenticated = "auth.unauthenticated";

    /// <summary>Jeton invalide.</summary>
    public const string AuthTokenInvalid = "auth.token_invalid";

    /// <summary>Jeton expiré.</summary>
    public const string AuthTokenExpired = "auth.token_expired";

    /// <summary>Jeton révoqué.</summary>
    public const string AuthTokenRevoked = "auth.token_revoked";

    /// <summary>Authentification Bearer obligatoire.</summary>
    public const string AuthBearerRequired = "auth.bearer_required";

    /// <summary>Accès interdit.</summary>
    public const string AuthForbidden = "auth.forbidden";

    /// <summary>Jeton CSRF invalide.</summary>
    public const string AuthCsrfInvalid = "auth.csrf_invalid";

    /// <summary>Opération hors de la portée (scope) du jeton.</summary>
    public const string AuthOutOfScope = "auth.out_of_scope";

    /// <summary>Adresse réseau du client refusée.</summary>
    public const string AuthNetworkDenied = "auth.network_denied";

    /// <summary>HTTPS obligatoire.</summary>
    public const string AuthTlsRequired = "auth.tls_required";

    /// <summary>Champ obligatoire manquant.</summary>
    public const string ValidationRequired = "validation.required";

    /// <summary>Valeur de champ invalide.</summary>
    public const string ValidationInvalid = "validation.invalid";

    /// <summary>Champ inconnu.</summary>
    public const string ValidationUnknownField = "validation.unknown_field";

    /// <summary>Validation échouée.</summary>
    public const string ValidationFailed = "validation.failed";

    /// <summary>Route ou ressource introuvable.</summary>
    public const string RouteNotFound = "route.not_found";

    /// <summary>Erreur interne du serveur.</summary>
    public const string ServerInternal = "server.internal";

    /// <summary>Erreur de base de données côté serveur.</summary>
    public const string ServerDatabase = "server.database";

    /// <summary>Fonction non implémentée par le serveur.</summary>
    public const string ServerNotImplemented = "server.not_implemented";

    /// <summary>Serveur indisponible.</summary>
    public const string ServerUnavailable = "server.unavailable";

    /// <summary>Codes d'erreur OAuth 2 (<c>error</c>) du point <c>oauth/token</c> : requête invalide.</summary>
    public const string OAuthInvalidRequest = "invalid_request";

    /// <summary>OAuth 2 : client inconnu ou secret incorrect.</summary>
    public const string OAuthInvalidClient = "invalid_client";

    /// <summary>OAuth 2 : type d'octroi non pris en charge.</summary>
    public const string OAuthUnsupportedGrantType = "unsupported_grant_type";

    /// <summary>OAuth 2 : portée demandée invalide.</summary>
    public const string OAuthInvalidScope = "invalid_scope";
}
