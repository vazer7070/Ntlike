using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Downloads.Updates;

/// <summary>Fichier gardé dans un dossier de mises à jour.</summary>
public sealed record StoredUpdateFile
{
    public required string Name { get; init; }

    public long Size { get; init; }

    /// <summary>Date d'écriture (UTC) au moment du contrôle : un aperçu s'y fie, comme une construction faute d'empreinte publiée.</summary>
    public DateTime Written { get; init; }

    /// <summary>Empreinte SHA-256 ou SHA-1 vérifiée, en hexadécimal ; null si Microsoft n'en publie pas.</summary>
    public string? Hash { get; init; }
}

/// <summary>Mise à jour téléchargée.</summary>
public sealed record StoredUpdate
{
    /// <summary>Identifiant dans le catalogue.</summary>
    public required string Id { get; init; }

    public UpdateKind Kind { get; init; }

    public int? Kb { get; init; }

    public string Title { get; init; } = string.Empty;

    public DateOnly? Date { get; init; }

    /// <summary>Sous-dossier des fichiers (<c>KB5072033</c>).</summary>
    public required string Folder { get; init; }

    public IReadOnlyList<StoredUpdateFile> Files { get; init; } = [];
}

/// <summary>Fichier contrôlé, tel qu'il était : une autre taille ou une autre date demande un nouveau contrôle.</summary>
internal sealed record UpdateFileCheck(string Path, long Size, DateTime Written, string? Hash);

/// <summary>Dernière réponse du catalogue pour un type : elle dit, sans réseau, ce qu'il faut à une image.</summary>
internal sealed record StoredAnswer
{
    public UpdateKind Kind { get; init; }

    /// <summary>Les préversions étaient acceptées.</summary>
    public bool Previews { get; init; }

    /// <summary>Build ou article choisi (<see cref="UpdateTarget.Chosen"/>) ; null = la plus récente.</summary>
    public string? Chosen { get; init; }

    public DateTimeOffset ReadAt { get; init; }

    /// <summary>Mise à jour trouvée ; null si le catalogue n'en a pas.</summary>
    public CatalogUpdate? Update { get; init; }

    /// <summary>La mise à jour était déjà dans une image de cette révision ou de cette date.</summary>
    public bool WasIncluded { get; init; }

    public int? ImageRevision { get; init; }

    public DateOnly? ImageDate { get; init; }

    /// <inheritdoc cref="UpdateAdvice.CoveredFrom"/>
    public int? CoveredFrom { get; init; }
}

/// <summary>
/// Dossier des mises à jour d'une version de Windows : un sous-dossier par mise à jour (la cumulative à côté de ses points de
/// contrôle, comme DISM le demande) et la liste <c>ntlike-updates.json</c>, qui permet de s'en resservir sans réseau.
/// </summary>
public sealed class UpdateStore
{
    /// <summary>Nom de la liste des mises à jour téléchargées.</summary>
    public const string ManifestName = "ntlike-updates.json";

    /// <summary>Nom de la liste des dernières réponses du catalogue.</summary>
    internal const string AnswersName = "ntlike-catalogue.json";

    private readonly string _folder;

    public UpdateStore(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        _folder = folder;
    }

    /// <summary>Dossier des mises à jour de cette version.</summary>
    public string Folder => _folder;

    /// <summary>Dossier d'une version : <c>{racine}\Windows11-25H2-x64</c>.</summary>
    public static UpdateStore For(string root, UpdateTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var folder = Join(root, target.FolderName);

        // Fichiers déjà téléchargés sous le nom d'une version : ils servent encore.
        return new UpdateStore(target.FormerFolderName is { } former && !Directory.Exists(folder) && Join(root, former) is var kept && Directory.Exists(kept) ? kept : folder);
    }

    /// <summary>Racine par défaut dans un espace de travail.</summary>
    public static string DefaultRoot(string workspaceRoot) => Join(workspaceRoot, "Updates");

    /// <summary>Fichiers utiles à une image parmi ceux d'une mise à jour : .msu et .cab de la bonne architecture.</summary>
    public static IReadOnlyList<CatalogFile> Select(IEnumerable<CatalogFile> files, ImageArchitecture architecture)
    {
        ArgumentNullException.ThrowIfNull(files);
        return files
            .Where(f => UpdateClassifier.PackageExtensions.Contains(Path.GetExtension(f.Name), StringComparer.OrdinalIgnoreCase))
            .Where(f => architecture == ImageArchitecture.Unknown
                || UpdateClassifier.Classify(f.Name).Architecture is var own && (own == ImageArchitecture.Unknown || own == architecture))
            .ToList();
    }

    /// <summary>Le chemin est celui d'un fichier de cette mise à jour : son dossier ou son nom porte le numéro KB.</summary>
    /// <remarks>Les fichiers d'une mise à jour .NET groupée ont leurs propres numéros ; leur dossier a celui de la mise à jour.</remarks>
    public static bool IsFileOf(string? path, int kb) => !string.IsNullOrWhiteSpace(path)
        && (Regex.IsMatch(path, $@"KB{kb.ToString(CultureInfo.InvariantCulture)}(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) || UpdateClassifier.Classify(path).KbNumber == kb);

    /// <summary>Révision de Windows qu'apporte un fichier téléchargé, d'après le titre de sa mise à jour ; null s'il n'est pas dans la liste.</summary>
    internal static int? RevisionOf(string path)
    {
        if (!File.Exists(path) || Path.GetDirectoryName(path) is not { Length: > 0 } folder || Path.GetDirectoryName(folder) is not { Length: > 0 } root)
        {
            return null;
        }

        var name = Path.GetFileName(folder);
        return new UpdateStore(root).ReadManifest().Find(u => u.Folder.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } update ? UpdateTitle.Parse(update.Title).Revision : null;
    }

    /// <summary>Paquets à intégrer pour les fichiers d'une mise à jour, avec leur type explicite.</summary>
    /// <param name="kind">Type de la mise à jour.</param>
    /// <param name="kb">Numéro KB : le fichier qui le porte est la cumulative cible, les autres ses points de contrôle.</param>
    /// <param name="paths">Fichiers.</param>
    /// <param name="build">Build de l'image.</param>
    /// <param name="targets">Images visées.</param>
    /// <param name="editions">Éditions qui les reçoivent ; null = toutes.</param>
    public static IReadOnlyList<UpdatePackage> CreatePackages(
        UpdateKind kind, int? kb, IReadOnlyList<string> paths, int build, ImageTargets targets, IReadOnlyList<string>? editions = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var main = kind == UpdateKind.Cumulative && build >= UpdateClassifier.CheckpointFirstBuild && paths.Count > 1
            ? paths.FirstOrDefault(p => kb is not null && UpdateClassifier.Classify(p).KbNumber == kb) ?? paths.MaxBy(p => UpdateClassifier.Classify(p).KbNumber ?? 0)
            : null;
        return paths
            .Select(p => new UpdatePackage { Path = p, Kind = main is null || p == main ? kind : UpdateKind.Checkpoint, Targets = targets, Editions = [.. editions ?? []] })
            .Select(p =>
            {
                p.Targets = p.Kind == UpdateKind.Checkpoint ? targets & UpdateClassifier.ApplicableTargets(p.Kind) : targets;
                return p;
            })
            .ToList();
    }

    /// <summary>Dossiers de mises à jour d'un espace de travail : un par version de Windows.</summary>
    public static IReadOnlyList<UpdateStore> All(string workspaceRoot)
    {
        var root = DefaultRoot(workspaceRoot);
        return Directory.Exists(root)
            ? [.. Directory.EnumerateDirectories(root).Prepend(root).Where(d => File.Exists(Path.Combine(d, ManifestName))).Order(StringComparer.Ordinal).Select(d => new UpdateStore(d))]
            : [];
    }

    /// <summary>
    /// Supprime les mises à jour téléchargées avant une date, toutes par défaut. Seuls les fichiers de la liste sont effacés : ce que
    /// l'utilisateur a ajouté à côté reste.
    /// </summary>
    /// <returns>Place libérée.</returns>
    public long Remove(DateTimeOffset? before = null)
    {
        var freed = 0L;
        var kept = new List<StoredUpdate>();
        foreach (var update in ReadManifest())
        {
            var files = update.Files.Select(f => new FileInfo(PathOf(update, f))).Where(f => f.Exists).ToList();
            if (before is { } limit && files.Exists(f => f.LastWriteTimeUtc >= limit.UtcDateTime))
            {
                kept.Add(update);
                continue;
            }

            foreach (var file in files)
            {
                freed += file.Length;
                file.Delete();
            }

            if (Join(_folder, update.Folder) is var folder && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
            }
        }

        AtomicFile.Write(ManifestPath, JsonSerializer.SerializeToUtf8Bytes(kept, ManifestJson));
        return freed;
    }

    /// <summary>Mises à jour dont tous les fichiers sont présents, de la plus récente à la plus ancienne.</summary>
    public IReadOnlyList<StoredUpdate> Read() => ReadManifest()
        .Where(u => u.Files.Count > 0 && u.Files.All(f => new FileInfo(PathOf(u, f)) is { Exists: true } info && info.Length == f.Size))
        .OrderByDescending(u => u.Date)
        .ThenByDescending(u => u.Kb)
        .ToList();

    /// <summary>La mise à jour a été téléchargée ici, même si un de ses fichiers a disparu depuis.</summary>
    internal bool WasDownloaded(string id) => ReadManifest().Exists(u => u.Id == id);

    /// <summary>Vérifie tous les fichiers de la mise à jour retenue, points de contrôle compris.</summary>
    /// <param name="update">Mise à jour téléchargée.</param>
    /// <param name="checks">Contrôles déjà faits par ce processus, complétés ici.</param>
    /// <param name="rereads">Relit le contenu, avant de s'en servir ; sinon un contrôle précédent suffit si la taille et la date n'ont pas changé.</param>
    /// <param name="progress">Avancement d'une lecture.</param>
    /// <param name="cancellationToken">Annulation.</param>
    internal async Task<bool> IsIntactAsync(
        StoredUpdate update, ConcurrentDictionary<UpdateFileCheck, bool> checks, bool rereads, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var file in update.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = PathOf(update, file);
                var info = new FileInfo(path);
                var check = new UpdateFileCheck(path, info.Exists ? info.Length : -1, info.LastWriteTimeUtc, file.Hash);
                if (rereads || !checks.TryGetValue(check, out var isReady))
                {
                    isReady = (!rereads && check.Size == file.Size && check.Written == file.Written)
                        || await IsReadyAsync(path, file.Hash, [update], progress, cancellationToken).ConfigureAwait(false);
                    if (check.Hash is not null)
                    {
                        checks[check] = isReady;
                    }
                }

                if (!isReady)
                {
                    return false;
                }
            }

            return update.Files.Count > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Un fichier peut devenir illisible après la lecture du manifeste.
            return false;
        }
    }

    /// <summary>Chemins des fichiers d'une mise à jour téléchargée.</summary>
    public IReadOnlyList<string> PathsOf(StoredUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        return update.Files.Select(f => PathOf(update, f)).ToList();
    }

    /// <summary>Emplacement qu'aura un fichier.</summary>
    public string PathOf(CatalogUpdate update, UpdateTitle title, string fileName) => Join(Join(_folder, FolderName(update, title)), fileName);

    /// <summary>
    /// Télécharge ce qui manque et le note dans la liste. Un fichier déjà là n'est repris que si son empreinte est la bonne ; un
    /// point de contrôle déjà téléchargé pour une autre cumulative est copié.
    /// </summary>
    /// <exception cref="DownloadException">Échec ; ce qui est reçu est gardé.</exception>
    public async Task<StoredUpdate> DownloadAsync(
        FileDownloader downloader,
        CatalogUpdate update,
        UpdateKind kind,
        IReadOnlyList<CatalogFile> files,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(downloader);
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count == 0)
        {
            throw new DownloadException(DownloadErrorKind.NotFound, "Le catalogue ne propose aucun fichier .msu ou .cab.");
        }

        var title = UpdateTitle.Parse(update.Title, update.Products);
        var known = ReadManifest();
        var stored = new List<StoredUpdateFile>();
        foreach (var file in files)
        {
            var path = PathOf(update, title, file.Name);
            try
            {
                if (!await IsReadyAsync(path, file.Hash, known, progress, cancellationToken).ConfigureAwait(false)
                    && !await CopyFromOtherAsync(path, file, known, progress, cancellationToken).ConfigureAwait(false))
                {
                    await downloader.DownloadAsync(
                        new DownloadRequest { Address = file.Address, Destination = path, Sha256 = file.Sha256, Sha1 = file.Sha1 },
                        progress,
                        cancellationToken).ConfigureAwait(false);
                }

                var info = new FileInfo(path);
                stored.Add(new StoredUpdateFile { Name = file.Name, Size = info.Length, Written = info.LastWriteTimeUtc, Hash = file.Hash });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new DownloadException(DownloadErrorKind.Disk, "Écriture impossible dans le dossier des mises à jour.", ex);
            }
        }

        var result = new StoredUpdate { Id = update.Id, Kind = kind, Kb = title.Kb, Title = update.Title, Date = update.Date, Folder = FolderName(update, title), Files = stored };
        try
        {
            AtomicFile.Write(ManifestPath, JsonSerializer.SerializeToUtf8Bytes<List<StoredUpdate>>(
                [.. ReadManifest().Where(u => u.Id != update.Id), result], ManifestJson));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DownloadException(DownloadErrorKind.Disk, "Écriture impossible dans le dossier des mises à jour.", ex);
        }

        return result;
    }

    /// <summary>
    /// Garde les réponses du catalogue à côté des fichiers, pour qu'un dossier préparé suffise sans réseau. Sans effet si le dossier ne peut
    /// pas être écrit.
    /// </summary>
    public void Remember(UpdateTarget target, bool includePreviews, IEnumerable<UpdateAdvice> advices)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(advices);
        var answers = advices
            .Where(a => a.State != UpdateAdviceState.Failed && a.ReadAt is not null)
            .Select(a => new StoredAnswer
            {
                Kind = a.Kind,
                Previews = includePreviews,
                Chosen = target.Chosen?.ToString(),
                ReadAt = a.ReadAt!.Value,
                Update = a.Update,
                WasIncluded = a.State == UpdateAdviceState.Included,
                ImageRevision = target.Revision,
                ImageDate = target.Date,
                CoveredFrom = a.CoveredFrom,
            })
            .ToList();
        if (answers.Count == 0)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_folder);
            AtomicFile.Write(Join(_folder, AnswersName), JsonSerializer.SerializeToUtf8Bytes<List<StoredAnswer>>(
                [.. ReadAnswers().Where(o => !answers.Exists(a => a.Kind == o.Kind && a.Previews == o.Previews && a.Chosen == o.Chosen)), .. answers], ManifestJson));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Aide facultative : la construction en cours a ses réponses.
        }
    }

    /// <summary>Dernières réponses gardées.</summary>
    internal IReadOnlyList<StoredAnswer> ReadAnswers()
    {
        try
        {
            var path = Join(_folder, AnswersName);
            return File.Exists(path) && JsonSerializer.Deserialize<List<StoredAnswer>>(File.ReadAllBytes(path), ManifestJson) is { } answers
                ? answers.Where(a => a is { Update: null or { Id: not null, Title: not null } }).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    /// <summary>Supprime ce qui a été reçu des fichiers non terminés d'une mise à jour.</summary>
    public void Discard(CatalogUpdate update, IEnumerable<CatalogFile> files)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(files);
        var title = UpdateTitle.Parse(update.Title, update.Products);
        foreach (var file in files)
        {
            FileDownloader.Discard(PathOf(update, title, file.Name));
        }
    }

    /// <summary>Assemble un chemin : Windows si la racine en est un, sinon celui du système (essais hors de Windows).</summary>
    internal static string Join(string root, string name) =>
        OperatingSystem.IsWindows() || !Path.IsPathRooted(root) ? WinPath.Combine(root, name) : Path.Combine(root, name);

    internal static readonly JsonSerializerOptions ManifestJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private string ManifestPath => Join(_folder, ManifestName);

    private static string FolderName(CatalogUpdate update, UpdateTitle title) => title.Kb is { } kb ? $"KB{kb}" : update.Id;

    private string PathOf(StoredUpdate update, StoredUpdateFile file) => Join(Join(_folder, update.Folder), file.Name);

    private List<StoredUpdate> ReadManifest()
    {
        try
        {
            return File.Exists(ManifestPath) && JsonSerializer.Deserialize<List<StoredUpdate>>(File.ReadAllBytes(ManifestPath), ManifestJson) is { } updates
                ? updates.Where(u => u is { Files: not null } && IsPlainName(u.Folder) && u.Files.All(f => f is not null && IsPlainName(f.Name))).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private static bool IsPlainName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name is not ("." or "..") && name.IndexOfAny(['/', '\\', ':']) < 0;

    private async Task<bool> IsReadyAsync(string path, string? hash, List<StoredUpdate> known, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            return false;
        }

        if (hash is not null)
        {
            var actual = await HashAsync(path, hash.Length, progress, cancellationToken).ConfigureAwait(false);
            return string.Equals(actual, hash, StringComparison.OrdinalIgnoreCase);
        }

        return known.Any(u => u.Files.Any(f => PathOf(u, f) == path && f.Hash is null && f.Size == info.Length && f.Written == info.LastWriteTimeUtc));
    }

    private async Task<bool> CopyFromOtherAsync(string path, CatalogFile file, List<StoredUpdate> known, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
    {
        if (file.Hash is null)
        {
            return false;
        }

        foreach (var source in known.SelectMany(u => u.Files.Where(f => f.Name == file.Name && f.Hash == file.Hash).Select(f => PathOf(u, f))).Where(p => p != path))
        {
            if (!await IsReadyAsync(source, file.Hash, known, progress, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".copie";
            try
            {
                await using (var input = File.OpenRead(source))
                await using (var output = File.Create(temporary))
                {
                    await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                }

                FileTree.Replace(temporary, path);
                return true;
            }
            finally
            {
                File.Delete(temporary);
            }
        }

        return false;
    }

    private static async Task<string> HashAsync(string path, int length, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(length == 40 ? HashAlgorithmName.SHA1 : HashAlgorithmName.SHA256);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var buffer = new byte[1 << 20];
        long done = 0;
        var percent = -1L;
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            done += read;
            if (done * 100 / Math.Max(1, stream.Length) is var now && now != percent)
            {
                percent = now;
                progress?.Report(new DownloadProgress(DownloadStage.Verify, done, stream.Length));
            }
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
