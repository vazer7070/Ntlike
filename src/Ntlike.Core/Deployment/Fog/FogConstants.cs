namespace Ntlike.Core.Deployment.Fog;

/// <summary>Identifiants des types de tâches FOG (table <c>taskTypes</c>, FOG 1.8). Les identifiants 9 et 21 à 24 n'existent plus.</summary>
public static class FogTaskTypes
{
    /// <summary>Déploiement (unicast).</summary>
    public const int Deploy = 1;

    /// <summary>Capture.</summary>
    public const int Capture = 2;

    public const int Debug = 3;

    /// <summary>Memtest86+.</summary>
    public const int Memtest = 4;

    public const int TestDisk = 5;

    public const int DiskSurfaceTest = 6;

    public const int Recover = 7;

    /// <summary>Déploiement multicast (groupe).</summary>
    public const int Multicast = 8;

    public const int HardwareInventory = 10;

    public const int PasswordReset = 11;

    public const int AllSnapins = 12;

    public const int SingleSnapin = 13;

    public const int WakeUp = 14;

    public const int DeployDebug = 15;

    public const int CaptureDebug = 16;

    /// <summary>Déploiement sans snapins.</summary>
    public const int DeployNoSnapins = 17;

    public const int FastWipe = 18;

    public const int NormalWipe = 19;

    public const int FullWipe = 20;

    public const int EnrollSecureBootKey = 25;

    /// <summary>« Enroll Secure Boot (TEST - force DB write) ».</summary>
    public const int EnrollSecureBootTest = 26;

    public const int PerformanceTest = 27;

    public const int DiskDiagnostics = 28;

    public const int FirmwareInventory = 29;

    public const int FirmwareUpdate = 30;

    public const int NetworkDiscovery = 31;

    public const int SecureBootDbxUpdate = 32;
}

/// <summary>États des tâches FOG (table <c>taskStates</c>). « No Report » n'a pas d'identifiant fixe (le chercher par nom).</summary>
public static class FogTaskStates
{
    public const int Queued = 1;

    public const int CheckedIn = 2;

    public const int InProgress = 3;

    public const int Complete = 4;

    public const int Cancelled = 5;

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
    public const int Windows2000OrXp = 1;

    public const int WindowsVista = 2;

    public const int Windows98 = 3;

    public const int WindowsOther = 4;

    public const int Windows7 = 5;

    public const int Windows8 = 6;

    public const int Windows81 = 7;

    public const int AppleMacOs = 8;

    public const int Windows10 = 9;

    public const int Windows11 = 10;

    public const int WindowsServer = 11;

    public const int Linux = 50;

    public const int ChromiumOs = 51;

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
    public const string PartcloneGzip = "0";

    public const string Partimage = "1";

    public const string PartcloneGzipSplit200MiB = "2";

    public const string PartcloneUncompressed = "3";

    public const string PartcloneUncompressedSplit200MiB = "4";

    /// <summary>Partclone Zstd (valeur par défaut de l'interface).</summary>
    public const string PartcloneZstd = "5";

    public const string PartcloneZstdSplit200MiB = "6";
}

/// <summary>Visibilité d'une entrée du menu iPXE (<c>regMenu</c> de <c>pxemenuoptions</c>).</summary>
public static class FogPxeMenuVisibility
{
    public const int NotRegistered = 0;

    public const int Registered = 1;

    /// <summary>Tous les hôtes (enregistrés ou non).</summary>
    public const int AllHosts = 2;

    public const int Debug = 3;

    public const int Advanced = 4;

    public const int AdvancedLoginRequired = 5;

    public const int PendingRegistered = 6;

    public const int DoNotList = 7;
}

/// <summary>Codes d'erreur (<c>code</c>) des réponses RFC 9457 de l'API FOG v1. Brancher sur le code, jamais sur le texte.</summary>
public static class FogProblemCodes
{
    public const string RequestInvalid = "request.invalid";

    public const string RequestBodyNotObject = "request.body_not_object";

    public const string RequestUnknownFilter = "request.unknown_filter";

    public const string RequestMethodNotAllowed = "request.method_not_allowed";

    public const string RequestRefused = "request.refused";

    public const string RequestConflict = "request.conflict";

    public const string ResourceDuplicate = "resource.duplicate";

    public const string RequestTooLarge = "request.too_large";

    public const string RequestPreconditionFailed = "request.precondition_failed";

    public const string IdempotencyKeyInvalid = "idempotency.key_invalid";

    public const string IdempotencyKeyReused = "idempotency.key_reused";

    public const string IdempotencyInProgress = "idempotency.in_progress";

    public const string RateLimitExceeded = "rate_limit.exceeded";

    public const string RateLimitAuthFailures = "rate_limit.auth_failures";

    public const string ServerBusy = "server.busy";

    public const string AuthUnauthenticated = "auth.unauthenticated";

    public const string AuthTokenInvalid = "auth.token_invalid";

    public const string AuthTokenExpired = "auth.token_expired";

    public const string AuthTokenRevoked = "auth.token_revoked";

    public const string AuthBearerRequired = "auth.bearer_required";

    public const string AuthForbidden = "auth.forbidden";

    public const string AuthCsrfInvalid = "auth.csrf_invalid";

    public const string AuthOutOfScope = "auth.out_of_scope";

    public const string AuthNetworkDenied = "auth.network_denied";

    public const string AuthTlsRequired = "auth.tls_required";

    public const string ValidationRequired = "validation.required";

    public const string ValidationInvalid = "validation.invalid";

    public const string ValidationUnknownField = "validation.unknown_field";

    public const string ValidationFailed = "validation.failed";

    public const string RouteNotFound = "route.not_found";

    public const string ServerInternal = "server.internal";

    public const string ServerDatabase = "server.database";

    public const string ServerNotImplemented = "server.not_implemented";

    public const string ServerUnavailable = "server.unavailable";

    /// <summary>Codes d'erreur OAuth 2 (<c>error</c>) du point <c>oauth/token</c>.</summary>
    public const string OAuthInvalidRequest = "invalid_request";

    public const string OAuthInvalidClient = "invalid_client";

    public const string OAuthUnsupportedGrantType = "unsupported_grant_type";

    public const string OAuthInvalidScope = "invalid_scope";
}
