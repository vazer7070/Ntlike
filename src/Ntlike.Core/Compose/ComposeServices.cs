using Ntlike.Core.Dism;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Downloads.Linux;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Inventory;
using Ntlike.Core.Imaging;
using Ntlike.Core.Languages.Files;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Trials;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Compose;

/// <summary>Services d'un <see cref="Composer"/>, donnés par l'application ou la ligne de commande.</summary>
public sealed record ComposeServices
{
    public required DownloadCatalogService Catalogs { get; init; }

    public required LinuxDownloadService LinuxCatalogs { get; init; }

    public required ImageDownloader Downloader { get; init; }

    /// <summary>Catalogue Microsoft Update.</summary>
    public required IUpdateCatalog Updates { get; init; }

    public required IOnlineUpdateResolver OnlineUpdates { get; init; }

    public required IDriverPackResolver DriverPacks { get; init; }

    public required ILanguageFileResolver LanguageFiles { get; init; }

    /// <summary>Taille d'un fichier en ligne ; null si elle n'est pas dite.</summary>
    public Func<Uri, CancellationToken, Task<long?>> RemoteSize { get; init; } = (_, _) => Task.FromResult<long?>(null);

    /// <summary>Taille qu'annonce un serveur : seul l'en-tête du fichier est demandé.</summary>
    public static Func<Uri, CancellationToken, Task<long?>> SizesFrom(HttpClient client) => async (address, cancellationToken) =>
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, address);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode && response.Content.Headers.ContentLength is > 0 and var size ? size : null;
        }
        catch (Exception ex) when (DownloadHttp.IsNetworkError(ex) || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // Le téléchargement dira lui-même ce qui ne va pas.
            return null;
        }
    };

    public required LinuxPackageIndexStore Packages { get; init; }

    /// <summary>Lit les dépôts d'une image Linux.</summary>
    public LinuxPackageIndexReader? PackageReader { get; init; }

    public required ILinuxRootReader LinuxRoots { get; init; }

    public required IFileSystem Files { get; init; }

    public required IProcessRunner Processes { get; init; }

    public required IToolLocator Tools { get; init; }

    /// <summary>DISM, avec son journal et ses fichiers temporaires dans un espace de travail.</summary>
    public required Func<WorkspaceLayout, IDismService> Dism { get; init; }

    public required IImageInventory Inventory { get; init; }

    public IRegistryEditor? Registry { get; init; }

    /// <summary>Services des actions du plan.</summary>
    public IServiceProvider? Provider { get; init; }

    /// <summary>Fichiers de l'ordinateur vus par la planification.</summary>
    public Func<BuildRequest, IPlanInputs> Inputs { get; init; } = _ => PhysicalPlanInputs.Instance;

    public ITrialHost? TrialHost { get; init; }

    public TrialRunner? Trials { get; init; }

    /// <summary>Raison qui empêche de construire une image de ce système sur cet ordinateur ; null si c'est possible.</summary>
    public required Func<PresetSystem, string?> Blocker { get; init; }

    /// <summary>Prépare l'accès au système Linux qui construit (clé SSH à accepter).</summary>
    public Func<CancellationToken, Task>? PrepareLinux { get; init; }

    public Func<string, string?> Environment { get; init; } = System.Environment.GetEnvironmentVariable;

    /// <summary>Octets d'un fichier preset.</summary>
    public Func<string, byte[]> ReadPreset { get; init; } = File.ReadAllBytes;

    /// <summary>Dossier des images téléchargées d'un espace de travail.</summary>
    public Func<string, string> ImagesFolder { get; init; } = workspace => Path.Combine(LocalPathFileSystem.PathForThisComputer(workspace), "Images");

    /// <summary>Place libre du disque d'un chemin ; null si elle est inconnue.</summary>
    public Func<string, long?> FreeSpace { get; init; } = DiskSpace.Free;

    /// <summary>Verrou des exécutions sur cet ordinateur.</summary>
    public string? LockFile { get; init; } = ExecutionOptions.MachineLockFile;

    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>Les chemins de cet ordinateur sont ceux de Windows.</summary>
    public bool BuildsOnWindows { get; init; } = OperatingSystem.IsWindows();
}

/// <summary>Ce que télécharge une composition.</summary>
public enum CompositionItemKind
{
    Image,

    Update,

    Language,

    Drivers,
}

/// <summary>Fichier utile à une composition.</summary>
/// <param name="Kind">Nature.</param>
/// <param name="Name">Nom affiché.</param>
/// <param name="Size">Taille ; null si l'éditeur ne la dit pas.</param>
/// <param name="IsPresent">Déjà sur le disque.</param>
public sealed record CompositionItem(CompositionItemKind Kind, string Name, long? Size, bool IsPresent);

/// <summary>Ce qui changerait, et ce que cela demande. Rien n'est téléchargé ni construit pour le savoir.</summary>
public sealed record CompositionLook
{
    /// <summary>L'image gardée n'est plus à jour, ou n'existe pas.</summary>
    public bool IsNeeded { get; init; }

    /// <summary>Raisons, une phrase chacune.</summary>
    public IReadOnlyList<string> Reasons { get; init; } = [];

    public CompositionBase? Base { get; init; }

    public IReadOnlyList<CompositionItem> Items { get; init; } = [];

    /// <summary>Octets à recevoir, sans ce qui est déjà sur le disque ni les tailles inconnues.</summary>
    public long DownloadBytes { get; init; }

    /// <summary>Place nécessaire pendant la construction.</summary>
    public long DiskBytes { get; init; }

    /// <summary>Place libre sur le disque de l'espace de travail ; null si elle est inconnue.</summary>
    public long? FreeBytes { get; init; }

    /// <summary>Durée de la construction, téléchargements exclus.</summary>
    public TimeSpan Duration { get; init; }

    /// <summary>La durée est celle d'une construction déjà faite dans l'espace de travail ; sinon une estimation.</summary>
    public bool IsMeasured { get; init; }

    /// <summary>Fichier ou dossier produit.</summary>
    public string? Output { get; init; }

    /// <summary>Une construction arrêtée sera reprise.</summary>
    public bool Resumes { get; init; }

    public IReadOnlyList<ValidationIssue> Issues { get; init; } = [];

    public bool HasErrors => Issues.Any(i => i.Severity == IssueSeverity.Error);
}

/// <summary>Fin d'une demande de construction.</summary>
public enum CompositionOutcomeState
{
    /// <summary>L'image gardée est à jour.</summary>
    NothingToDo,

    Built,

    /// <summary>Simulation : rien n'a été construit.</summary>
    Planned,

    /// <summary>Demande refusée avant toute modification.</summary>
    Refused,

    /// <summary>Une source ou un téléchargement a échoué.</summary>
    Unreachable,

    Failed,

    Cancelled,

    /// <summary>Un autre programme construit cette composition, ou une autre image.</summary>
    Busy,
}

/// <summary>Résultat d'une demande de construction.</summary>
public sealed record CompositionOutcome(CompositionOutcomeState State)
{
    public CompositionLook? Look { get; init; }

    /// <summary>Raison, en une phrase ; null si tout s'est bien passé.</summary>
    public string? Error { get; init; }

    public string? Detail { get; init; }

    /// <summary>Plan, quand la demande est allée jusque-là.</summary>
    public BuildPlan? Plan { get; init; }

    public ExecutionResult? Result { get; init; }

    /// <summary>Image gardée : la nouvelle, ou la précédente si la demande n'a pas abouti.</summary>
    public CompositionState Kept { get; init; } = new();

    /// <summary>Problèmes de la demande et du plan.</summary>
    public IReadOnlyList<ValidationIssue> Issues { get; init; } = [];

    /// <summary>Valeurs à masquer dans ce qui est affiché du plan.</summary>
    public SecretMasker Masker { get; init; } = SecretMasker.Default;
}

/// <summary>Avancement d'une composition, du téléchargement à la publication.</summary>
/// <param name="Title">Étape en cours.</param>
/// <param name="Percent">Avancement de l'ensemble (0 à 100), qui ne recule pas.</param>
/// <param name="Detail">Débit, taille ; null s'il n'y a rien à dire.</param>
public sealed record CompositionProgress(string Title, double Percent, string? Detail = null);

/// <summary>Réglages d'une construction.</summary>
public sealed record ComposeOptions
{
    /// <summary>Ne construit que si l'image gardée n'est plus à jour.</summary>
    public bool IfNewer { get; init; }

    /// <summary>Prépare le plan sans rien télécharger ni construire.</summary>
    public bool WhatIf { get; init; }

    /// <summary>Recommence une construction arrêtée au lieu de la reprendre.</summary>
    public bool Restart { get; init; }

    /// <summary>Publie sans l'essai demandé.</summary>
    public bool WithoutTrial { get; init; }

    /// <summary>Relit les catalogues même s'ils viennent d'être lus.</summary>
    public bool Refresh { get; init; } = true;

    /// <summary>Journal texte ; null = <c>Logs</c> de l'espace de travail.</summary>
    public string? LogFile { get; init; }

    /// <summary>Appelé avec ce qui sera fait, avant tout téléchargement ; faux arrête la demande.</summary>
    public Func<CompositionLook, CancellationToken, Task<bool>>? Confirm { get; init; }

    public IProgress<CompositionProgress>? Progress { get; init; }

    /// <summary>Suit les étapes de la construction.</summary>
    public IExecutionObserver? Observer { get; init; }
}
