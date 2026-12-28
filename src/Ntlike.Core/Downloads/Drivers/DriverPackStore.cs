using System.ComponentModel;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Serialization;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Downloads.Drivers;

/// <summary>Pack extrait, prêt à servir.</summary>
/// <param name="Pack">Pack.</param>
/// <param name="Folder">Dossier de ses pilotes.</param>
public sealed record StoredDriverPack(DriverPack Pack, string Folder);

/// <summary>
/// Télécharge et extrait les packs dans <c>Drivers\&lt;constructeur&gt;\&lt;modèle&gt;\&lt;système&gt;</c>. Une note à côté du dossier
/// (<c>&lt;système&gt;.json</c>) dit ce qu'il contient : il ressert sans réseau. Un second pack de même nom a son propre dossier
/// (<c>&lt;système&gt; (3f2a)</c>).
/// </summary>
/// <remarks>
/// Seuls programmes lancés : <c>expand.exe</c>, et l'auto-extracteur d'un constructeur connu dont l'empreinte est celle du catalogue
/// et dont la signature Authenticode est valide et à son nom.
/// </remarks>
public sealed class DriverPackStore
{
    private const int MaxNameLength = 48;

    /// <summary>Deux téléchargements ne choisissent pas leur dossier en même temps.</summary>
    private static readonly Lock Placing = new();

    private static readonly string[] ArchiveExtensions = [".cab", ".zip", ".exe"];

    private readonly FileDownloader _downloader;
    private readonly IProcessRunner _runner;
    private readonly IToolLocator _tools;
    private readonly DriverPackSources _sources;

    public DriverPackStore(FileDownloader downloader, IProcessRunner runner, IToolLocator? tools = null, DriverPackSources? sources = null)
    {
        ArgumentNullException.ThrowIfNull(downloader);
        ArgumentNullException.ThrowIfNull(runner);
        _downloader = downloader;
        _runner = runner;
        _tools = tools ?? DefaultToolLocator.Instance;
        _sources = sources ?? DriverPackSources.Default;
    }

    /// <summary>Les programmes des constructeurs peuvent être lancés ici (remplacé par les tests).</summary>
    internal bool RunsPrograms { get; init; } = OperatingSystem.IsWindows();

    /// <summary>Racine des packs d'un espace de travail.</summary>
    public static string DefaultRoot(string workspaceRoot) => UpdateStore.Join(workspaceRoot, "Drivers");

    /// <summary>
    /// Dossier des pilotes d'un pack, suivi d'un suffixe tiré de son adresse si un autre pack occupe déjà ce nom.
    /// </summary>
    /// <param name="root">Racine des packs.</param>
    /// <param name="pack">Pack.</param>
    /// <param name="planned">Autres packs de la même construction, pas encore extraits.</param>
    public static string FolderOf(string root, DriverPack pack, IEnumerable<ResolvedDriverPack>? planned = null)
    {
        ArgumentNullException.ThrowIfNull(pack);
        var others = (planned ?? []).Where(p => !p.Pack.IsSameArchive(pack)).Select(p => p.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = NamedFolder(root, pack);
        for (var index = 0; ; index++)
        {
            var folder = index switch
            {
                0 => name,
                1 => name + Suffix(pack, 4),
                2 => name + Suffix(pack, 8),
                3 => name + Suffix(pack, 16),
                4 => name + Suffix(pack, 64),
                _ => name + Suffix(pack, 8) + "-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture),
            };
            if (others.Contains(folder))
            {
                continue;
            }

            var note = folder + ".json";
            var isFree = !Path.Exists(folder);
            if (isFree && !Path.Exists(note))
            {
                return folder;
            }

            // Un dossier manuel ou une note illisible ne donne pas le droit de remplacer les pilotes ; une note dont le dossier a été
            // supprimé ne protège plus rien.
            if (ParseNote(note) is { } owner && (IsPresent(owner) ? owner.Pack.IsSameArchive(pack) : isFree && !Path.Exists(owner.Folder)))
            {
                return folder;
            }
        }
    }

    /// <summary>Packs déjà extraits sous une racine.</summary>
    public static IReadOnlyList<StoredDriverPack> Read(string root) => [.. ReadNotes(root).Select(n => n.Stored)];

    /// <summary>Notes des packs déjà extraits.</summary>
    internal static IReadOnlyList<(string Path, StoredDriverPack Stored)> ReadNotes(string root)
    {
        try
        {
            if (!Directory.Exists(root))
            {
                return [];
            }

            return Directory.EnumerateDirectories(root)
                .SelectMany(m => Directory.EnumerateDirectories(m))
                .SelectMany(m => Directory.EnumerateFiles(m, "*.json"))
                .Select(p => (Path: p, Stored: ReadNote(p)!))
                .Where(n => n.Stored is not null)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Dossier déjà extrait d'un pack, sous ce modèle ou un autre ; null s'il faut le télécharger.</summary>
    public static string? Find(string root, DriverPack pack)
    {
        return Find(Read(root), pack)?.Folder;
    }

    /// <summary>Extraction qui répond à un pack, la plus récente d'abord ; null s'il n'y en a pas.</summary>
    public static StoredDriverPack? Find(IEnumerable<StoredDriverPack> stored, DriverPack pack)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(pack);
        return stored.Where(s => pack.Accepts(s.Pack)).OrderByDescending(s => s.Pack.Date).FirstOrDefault();
    }

    /// <summary>Raison pour laquelle ce pack ne peut pas être extrait ici ; null s'il peut l'être.</summary>
    public string? Check(DriverPack pack)
    {
        ArgumentNullException.ThrowIfNull(pack);
        if (!ArchiveExtensions.Contains(pack.Extension))
        {
            return "Archive .cab, .zip ou .exe attendue.";
        }

        if (pack.Extension != ".exe")
        {
            return null;
        }

        return _sources.Find(pack.Manufacturer) is null ? "Programme d'un constructeur inconnu : il n'est pas lancé."
            : !pack.HasHash ? "Programme sans empreinte publiée : il n'est pas lancé."
            : !RunsPrograms ? "Ce pack est un programme Windows : il ne s'extrait que sous Windows."
            : null;
    }

    /// <summary>Télécharge et extrait un pack, sauf s'il est déjà là.</summary>
    /// <returns>Dossier des pilotes.</returns>
    /// <exception cref="DownloadException">Échec ; ce qui est reçu est gardé, sauf si l'empreinte est fausse.</exception>
    /// <exception cref="OperationCanceledException">Annulation ; ce qui est reçu est gardé.</exception>
    public async Task<string> GetAsync(string root, DriverPack pack, IProgress<DownloadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(pack);
        if (Check(pack) is { } refusal)
        {
            throw new DownloadException(DownloadErrorKind.Preparation, refusal);
        }

        try
        {
            if (Find(Read(root), pack) is { } present)
            {
                lock (Placing)
                {
                    Share(root, pack, present);
                }

                DriverPackShelf.MarkUsed(root, present.Folder);

                return present.Folder;
            }

            var archive = ArchivePath(root, pack);
            await DownloadArchiveAsync(archive, pack, progress, cancellationToken).ConfigureAwait(false);
            progress?.Report(new DownloadProgress(DownloadStage.Prepare, 0, null) { Notice = "Extraction des pilotes" });

            // Dossier court et sans espace : les auto-extracteurs y créent des chemins profonds.
            var temporary = UpdateStore.Join(root, "~" + Guid.NewGuid().ToString("N")[..6]);
            string folder;
            try
            {
                await ExtractAsync(archive, temporary, pack, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                lock (Placing)
                {
                    if (Find(Read(root), pack) is { } shared)
                    {
                        Share(root, pack, shared);
                        folder = shared.Folder;
                    }
                    else
                    {
                        folder = FolderOf(root, pack);
                        FileTree.Move(temporary, folder);
                        WriteNote(root, folder, pack, folder);
                    }
                }
            }
            finally
            {
                TryDelete(temporary);
            }

            File.Delete(archive);
            return folder;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DownloadException(DownloadErrorKind.Disk, "Écriture impossible dans le dossier des pilotes.", ex);
        }
    }

    /// <summary>Télécharge l'archive d'un pack sans l'extraire ; une archive déjà complète est gardée.</summary>
    /// <exception cref="DownloadException">Échec, ou empreinte différente de celle du catalogue.</exception>
    public async Task DownloadArchiveAsync(string destination, DriverPack pack, IProgress<DownloadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pack);

        // Aucun catalogue ne garantit l'unité de sa taille : une empreinte SHA suffit, et décide seule.
        var size = pack.Sha256 is null && pack.Sha1 is null ? pack.Size : null;
        if (File.Exists(destination) && pack.HasHash && (size is null || new FileInfo(destination).Length == size)
            && await MatchesAsync(destination, pack, progress, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        var request = new DownloadRequest
        {
            Address = pack.Address,
            Destination = destination,
            Size = size,
            Sha256 = pack.Sha256,
            Sha1 = pack.Sha1,
        };
        if (pack is { Sha256: null, Sha1: null, Md5: not null })
        {
            // Conserver le refus d'une adresse HTTP sans SHA, puis vérifier le fichier provisoire avant le remplacement.
            if (FileDownloader.Check(request) is { } refusal)
            {
                throw new DownloadException(DownloadErrorKind.InvalidAddress, refusal);
            }

            request = request with { Checksum = pack.Md5 };
        }

        await _downloader.DownloadAsync(request, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Supprime ce qui a été reçu d'un pack non terminé.</summary>
    public static void Discard(string root, DriverPack pack) => FileDownloader.Discard(ArchivePath(root, pack));

    /// <summary>Octets déjà reçus d'un pack.</summary>
    public static long ReceivedBytes(string root, DriverPack pack) => FileDownloader.ReceivedBytes(ArchivePath(root, pack));

    /// <summary>Fichier reçu d'un pack : son nom ne dépend que du pack, pour qu'une reprise ne prenne jamais celui d'un autre.</summary>
    internal static string ArchivePath(string root, DriverPack pack) => NamedFolder(root, pack) + Suffix(pack, 4) + pack.Extension;

    /// <summary>Nom de dossier Windows lisible.</summary>
    internal static string SafeName(string name, string fallback)
    {
        var chars = name.Select(c => char.IsControl(c) || "\"<>|?*:/\\".Contains(c, StringComparison.Ordinal) ? '-' : c).ToArray();
        var text = new string(chars).Trim(' ', '.', '-');
        text = text.Length > MaxNameLength ? text[..MaxNameLength].TrimEnd(' ', '.', '-') : text;
        return text.Length == 0 ? fallback
            : SafeFileName.From(text, fallback).StartsWith('_') && text[0] != '_' && char.IsAsciiLetter(text[0]) ? "_" + text
            : text;
    }

    /// <summary>Dossier <c>constructeur\modèle\système</c>, que plusieurs packs peuvent demander.</summary>
    private static string NamedFolder(string root, DriverPack pack) => UpdateStore.Join(
        UpdateStore.Join(UpdateStore.Join(root, SafeName(pack.Manufacturer, "Autre")), SafeName(pack.Model, "Tous les modèles")),
        SafeName(pack.Os?.Text ?? string.Empty, "Toutes versions"));

    private static string Suffix(DriverPack pack, int length) =>
        $" ({Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(pack.Address.ToLowerInvariant())))[..length]})";

    private async Task ExtractAsync(string archive, string folder, DriverPack pack, CancellationToken cancellationToken)
    {
        switch (pack.Extension)
        {
            case ".cab":
                await DriverCabinet.ExtractAsync([archive], folder, _runner, _tools, cancellationToken).ConfigureAwait(false);
                return;
            case ".zip":
                try
                {
                    await Task.Run(() => ZipFile.ExtractToDirectory(archive, folder), cancellationToken).ConfigureAwait(false);
                }
                catch (InvalidDataException ex)
                {
                    throw new DownloadException(DownloadErrorKind.Preparation, "Archive .zip illisible.", ex);
                }

                break;
            default:
                await RunExtractorAsync(archive, folder, pack, cancellationToken).ConfigureAwait(false);
                break;
        }

        if (!DriverCabinet.IsExtracted(folder))
        {
            throw new DownloadException(DownloadErrorKind.Preparation, "Le pack ne contient aucun pilote (.inf).");
        }
    }

    private async Task RunExtractorAsync(string program, string folder, DriverPack pack, CancellationToken cancellationToken)
    {
        var source = _sources.Find(pack.Manufacturer)!;

        // Le programme reste ouvert du contrôle au lancement : personne ne peut le remplacer entre les deux.
        await using var hold = new FileStream(program, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (!await MatchesAsync(hold, pack, null, cancellationToken).ConfigureAwait(false))
        {
            throw Mismatch();
        }

        await ProgramSignature.CheckAsync(program, source, _runner, _tools, cancellationToken).ConfigureAwait(false);
        Directory.CreateDirectory(folder);
        ProcessResult result;
        try
        {
            result = await _runner.RunAsync(
                new ProcessRequest(program, source.ExtractArguments.Replace("{folder}", CommandLine.Quote(folder), StringComparison.Ordinal)) { Timeout = TimeSpan.FromMinutes(30) },
                null,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Win32Exception ex)
        {
            const int elevationRequired = 740;
            throw new DownloadException(
                DownloadErrorKind.Preparation, ex.NativeErrorCode == elevationRequired ? "Ce programme demande les droits d'administrateur : relancez NTLike." : "Extraction du pack impossible.", ex);
        }

        if (result.TimedOut)
        {
            throw new DownloadException(DownloadErrorKind.Preparation, "Extraction du pack interrompue après 30 minutes.");
        }

        if (!source.ExitCodes.Contains(result.ExitCode))
        {
            throw new DownloadException(DownloadErrorKind.Preparation, $"Extraction du pack impossible (code {result.ExitCode}).");
        }
    }

    private static async Task<bool> MatchesAsync(string path, DriverPack pack, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await MatchesAsync(stream, pack, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Compare le fichier à la meilleure empreinte publiée ; faux s'il n'y en a pas.</summary>
    private static async Task<bool> MatchesAsync(FileStream stream, DriverPack pack, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
    {
        if ((pack.Sha256 ?? pack.Sha1 ?? pack.Md5) is not { } expected)
        {
            return false;
        }

        // MD5 : seule empreinte de certains catalogues ; elle vient d'une liaison https et la signature est contrôlée en plus.
        using var hash = IncrementalHash.CreateHash(expected.Length switch { 64 => HashAlgorithmName.SHA256, 40 => HashAlgorithmName.SHA1, _ => HashAlgorithmName.MD5 });
        var buffer = new byte[1 << 20];
        long done = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            done += read;
            progress?.Report(new DownloadProgress(DownloadStage.Verify, done, stream.Length));
        }

        return Convert.ToHexString(hash.GetHashAndReset()).Equals(expected, StringComparison.OrdinalIgnoreCase);
    }

    private static DownloadException Mismatch() => new(DownloadErrorKind.ChecksumMismatch, "Empreinte différente de celle du catalogue : fichier refusé.");

    /// <summary>Note, sous le nom d'un pack, l'extraction qui lui sert ; une adresse seule n'en dit pas plus que la note présente.</summary>
    private static void Share(string root, DriverPack pack, StoredDriverPack stored)
    {
        if (stored.Pack.IsSameArchive(pack))
        {
            WriteNote(root, FolderOf(root, pack), pack, stored.Folder);
        }
    }

    private static void WriteNote(string root, string folder, DriverPack pack, string actual)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
        AtomicFile.Write(folder + ".json", JsonSerializer.SerializeToUtf8Bytes(new Note(pack, Path.GetRelativePath(root, actual).Replace('\\', '/')), UpdateStore.ManifestJson));
    }

    /// <summary>Lit une note ; null si elle est illisible, sort de la racine ou si ses pilotes ont disparu.</summary>
    private static StoredDriverPack? ReadNote(string path) => ParseNote(path) is { } stored && IsPresent(stored) ? stored : null;

    private static bool IsPresent(StoredDriverPack stored) => DriverCabinet.IsExtracted(stored.Folder);

    /// <summary>Lit une note, que ses pilotes soient là ou non ; null si elle est illisible ou sort de la racine.</summary>
    private static StoredDriverPack? ParseNote(string path)
    {
        try
        {
            if (JsonSerializer.Deserialize<Note>(File.ReadAllBytes(path), UpdateStore.ManifestJson) is not { Pack: { Address: not null, Manufacturer: not null, Model: not null } pack, Folder: { } relative })
            {
                return null;
            }

            var parts = relative.Split('/');
            if (parts.Length != 3 || parts.Any(p => string.IsNullOrWhiteSpace(p) || p is "." or ".." || p.IndexOfAny(['\\', ':']) >= 0))
            {
                return null;
            }

            var root = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(path)!)!)!;
            var folder = parts.Aggregate(root, UpdateStore.Join);
            return new StoredDriverPack(pack with { Identifiers = pack.Identifiers ?? [] }, folder);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void TryDelete(string folder)
    {
        try
        {
            FileTree.Delete(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Dossier encore ouvert (antivirus).
        }
    }

    private sealed record Note(DriverPack Pack, string Folder);
}
