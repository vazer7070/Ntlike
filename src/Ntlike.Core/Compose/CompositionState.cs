using System.Text.Json;
using Ntlike.Core.Downloads;
using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;
using Ntlike.Core.Trials;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Compose;

/// <summary>Image de départ : support de Microsoft, image d'une distribution, ou fichier du disque.</summary>
/// <param name="Id">Ce qui la distingue d'une autre publication : empreinte, sinon adresse et taille.</param>
/// <param name="Name">Nom affiché (« Windows 11 26H2 fr-FR, 26300.8246 »).</param>
public sealed record CompositionBase(string Id, string Name);

/// <summary>Mise à jour que porte l'image gardée.</summary>
/// <param name="Id">Identifiant du catalogue Microsoft Update.</param>
/// <param name="Kind">Type.</param>
/// <param name="Name">Nom affiché.</param>
public sealed record CompositionUpdate(string Id, UpdateKind Kind, string Name);

/// <summary>Construction commencée et pas finie.</summary>
/// <param name="BuildId">Construction.</param>
/// <param name="Fingerprint">Définition d'alors.</param>
/// <param name="BaseId">Image de départ d'alors.</param>
/// <param name="Updates">Mises à jour cherchées alors.</param>
public sealed record PendingComposition(string BuildId, string Fingerprint, string BaseId, IReadOnlyList<string> Updates);

/// <summary>Image gardée d'une composition, et ce qu'on en sait.</summary>
public sealed record CompositionState
{
    /// <summary>Image de départ de l'image gardée ; null si rien n'a encore été construit.</summary>
    public CompositionBase? Base { get; init; }

    /// <summary>Définition de l'image gardée (<see cref="Composition.Fingerprint"/>).</summary>
    public string? Fingerprint { get; init; }

    /// <summary>Image gardée : fichier ou dossier.</summary>
    public string? Path { get; init; }

    /// <summary>Taille et date de l'image gardée : un fichier changé depuis n'est plus celui de NTLike.</summary>
    public FileStamp? Stamp { get; init; }

    /// <summary>Build atteint (<c>26300.8246</c>), ou version de la distribution.</summary>
    public string? Version { get; init; }

    /// <summary>Mises à jour intégrées et retrouvées dans l'image, ou qu'elle avait déjà.</summary>
    public IReadOnlyList<CompositionUpdate> Updates { get; init; } = [];

    /// <summary>Paquets d'une image Linux qui avaient déjà une version plus récente à la fin de la construction, et que leur dépôt retient.</summary>
    public IReadOnlyList<string> HeldPackages { get; init; } = [];

    /// <summary>Fin de la construction de l'image gardée.</summary>
    public DateTimeOffset? Built { get; init; }

    public string? BuildId { get; init; }

    /// <summary>Durée de cette construction, téléchargements exclus.</summary>
    public double Seconds { get; init; }

    /// <summary>Verdict de l'essai de l'image gardée ; null sans essai.</summary>
    public TrialCheckState? Trial { get; init; }

    /// <summary>Dernière recherche de nouveautés.</summary>
    public DateTimeOffset? Checked { get; init; }

    /// <summary>Échecs que le plan tolérait à la construction de l'image gardée (étape facultative) ; elle a été publiée avec eux.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Raison de l'échec de la dernière mise à jour ; null si elle a réussi. L'image gardée est restée en place.</summary>
    public string? Error { get; init; }

    public PendingComposition? Pending { get; init; }
}

/// <summary>Composition gardée.</summary>
/// <param name="Composition">Définition.</param>
/// <param name="State">Image gardée.</param>
public sealed record KeptComposition(Composition Composition, CompositionState State);

/// <summary>Définition qui n'a pas pu être lue : son image n'est plus tenue à jour tant que le fichier n'est pas corrigé.</summary>
/// <param name="Name">Nom du fichier, sans son extension.</param>
/// <param name="Reason">Erreur de lecture.</param>
public sealed record UnreadComposition(string Name, string Reason);

/// <summary>Compositions d'un espace de travail : deux fichiers chacune, sa définition et l'état de son image.</summary>
/// <param name="workspace">Espace de travail.</param>
public sealed class CompositionStore(string workspace)
{
    /// <summary>Dossier des compositions dans l'espace de travail.</summary>
    public const string FolderName = "Compositions";

    private const string DefinitionExtension = ".composition.json", StateExtension = ".etat.json";

    public string Folder { get; } = Path.Combine(LocalPathFileSystem.PathForThisComputer(workspace), FolderName);

    /// <summary>Compositions, par nom ; un fichier illisible, ou qui ne porte pas un nom de NTLike, est dans <see cref="ListUnreadable"/>.</summary>
    public IReadOnlyList<KeptComposition> List()
    {
        try
        {
            return Directory.Exists(Folder)
                ? [.. Directory.EnumerateFiles(Folder, "*" + DefinitionExtension).Select(f => Read(f, out _)).OfType<KeptComposition>().OrderBy(c => c.Composition.Name, StringComparer.CurrentCultureIgnoreCase)]
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Définitions que <see cref="List"/> ne rend pas, avec la raison : elles ne disparaissent pas sans un mot.</summary>
    public IReadOnlyList<UnreadComposition> ListUnreadable()
    {
        try
        {
            return Directory.Exists(Folder)
                ? [.. Directory.EnumerateFiles(Folder, "*" + DefinitionExtension).Select(Unread).OfType<UnreadComposition>().OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase)]
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// Composition qui a commencé une construction : celle que son journal nomme, sinon celle qui l'attend encore. Le journal d'une version
    /// d'avant ne la nommait pas : reprise comme une construction ordinaire, elle publierait une image sans ses mises à jour ni son contrôle.
    /// </summary>
    /// <param name="journal">Construction arrêtée.</param>
    /// <param name="kept">Compositions gardées de son espace de travail.</param>
    /// <returns>Nom de la composition ; null pour une construction ordinaire.</returns>
    public static string? OwnerOf(BuildJournal journal, IEnumerable<KeptComposition> kept)
    {
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(kept);
        return journal.Composition ?? kept.FirstOrDefault(k => k.State.Pending?.BuildId == journal.Id)?.Composition.Name;
    }

    /// <summary>Composition de ce nom ; null si elle est absente ou illisible (<see cref="FindUnreadable"/>).</summary>
    public KeptComposition? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Read(PathOf(name, DefinitionExtension), out _);
    }

    /// <summary>Définition de ce nom, ou du fichier de ce nom, qui n'a pas pu être lue ; null si elle est absente, ou lisible.</summary>
    public UnreadComposition? FindUnreadable(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Unread(PathOf(name, DefinitionExtension)) ?? ListUnreadable().FirstOrDefault(u => u.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Garde une définition ; l'état de son image reste.</summary>
    /// <exception cref="IOException">Écriture impossible.</exception>
    /// <exception cref="UnauthorizedAccessException">Accès refusé.</exception>
    public void Save(Composition composition)
    {
        ArgumentNullException.ThrowIfNull(composition);
        Write(PathOf(composition.Name, DefinitionExtension), composition);
    }

    public void Save(string name, CompositionState state)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(state);
        Write(PathOf(name, StateExtension), state);
    }

    /// <summary>Oublie une composition ; l'image gardée reste.</summary>
    public void Delete(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        FileTree.DeleteFile(PathOf(name, DefinitionExtension));
        FileTree.DeleteFile(PathOf(name, StateExtension));
    }

    /// <summary>Oublie une définition illisible : son fichier, et l'état gardé à côté. L'image reste.</summary>
    public void Delete(UnreadComposition unread)
    {
        ArgumentNullException.ThrowIfNull(unread);
        if (ListUnreadable().FirstOrDefault(u => u.Name.Equals(unread.Name, StringComparison.OrdinalIgnoreCase)) is { } listed)
        {
            // Le nom vient de la liste du dossier : il n'en sort pas.
            FileTree.DeleteFile(Path.Combine(Folder, listed.Name + DefinitionExtension));
            FileTree.DeleteFile(Path.Combine(Folder, listed.Name + StateExtension));
        }
    }

    /// <summary>Réserve une composition à ce programme ; null si un autre la construit.</summary>
    internal IDisposable? TryLock(string name)
    {
        Directory.CreateDirectory(Folder);
        return new PhysicalFileSystem().TryLock(PathOf(name, ".verrou"));
    }

    private string PathOf(string name, string extension) => Path.Combine(Folder, Composition.FileNameOf(name) + extension);

    private static UnreadComposition? Unread(string path) =>
        File.Exists(path) && Read(path, out var problem) is null ? new UnreadComposition(Path.GetFileName(path)[..^DefinitionExtension.Length], problem ?? "Définition incomplète.") : null;

    /// <param name="path">Fichier de la définition.</param>
    /// <param name="problem">Erreur de lecture ; null si le fichier est absent, ou lu.</param>
    private static KeptComposition? Read(string path, out string? problem)
    {
        if (Load<Composition>(path, out problem) is not { Name.Length: > 0 } composition)
        {
            return null;
        }

        // Un fichier copié ou renommé à la main donne son nom à la composition : deux ne portent jamais le même.
        var file = Path.GetFileName(path)[..^DefinitionExtension.Length];
        var named = composition.FileName.Equals(file, StringComparison.OrdinalIgnoreCase) ? composition : composition with { Name = file };
        return named.FileName.Equals(file, StringComparison.OrdinalIgnoreCase)
            ? new KeptComposition(named, Load<CompositionState>(path[..^DefinitionExtension.Length] + StateExtension, out _) ?? new CompositionState())
            : null;
    }

    private static T? Load<T>(string path, out string? problem)
        where T : class
    {
        problem = null;
        try
        {
            return File.Exists(path) ? NtlikeJson.Deserialize<T>(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            problem = ex.Message;
            return null;
        }
    }

    private static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AtomicFile.Write(path, System.Text.Encoding.UTF8.GetBytes(NtlikeJson.Serialize(value)));
    }
}
