using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Images.FileSystems;
using Ntlike.Core.Planning;
using Ntlike.Core.SecureBoot.Sources;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Updates;

/// <summary>Paquet extrait : un dossier qui contient <c>update.mum</c>, que DISM ajoute comme le fichier d'origine.</summary>
/// <param name="Path">Dossier.</param>
/// <param name="Identity">Identité annoncée.</param>
/// <param name="Kb">Article, s'il est connu.</param>
public sealed record ExpandedPackage(string Path, string Identity, int? Kb);

/// <summary>
/// Fichiers extraits des <c>.msu</c> et <c>.cab</c>, gardés d'une construction à l'autre et communs à tous les presets : DISM les extrait
/// sinon de nouveau pour chaque édition, WinRE et boot.wim. Un dossier par contenu (empreinte SHA-256).
/// </summary>
/// <remarks>
/// Les <c>.msu</c> différentiels (Windows 11 24H2 et ultérieurs, au format WIM ; d'autres sont des cabinets) ne s'ajoutent que tels quels : rien n'en
/// est gardé, seule l'identité de leur pile de maintenance est lue (<see cref="ServicingStacksAsync"/>).
/// </remarks>
public sealed class PackageCache
{
    /// <summary>Taille gardée au plus.</summary>
    public const long DefaultLimit = 20L << 30;

    /// <summary>Un paquet qui n'a pas servi depuis ce temps est effacé.</summary>
    public static readonly TimeSpan DefaultAge = TimeSpan.FromDays(60);

    /// <summary>Un paquet qui vient de servir peut être en cours d'ajout, par cette construction ou par une autre : la limite de taille l'épargne.</summary>
    private static readonly TimeSpan InUse = TimeSpan.FromDays(1);

    private const string EntryName = "ntlike-paquet.json";
    private const string TemporaryMark = ".partiel-";
    private const int ParallelExtractions = 4;

    /// <summary>Fichiers d'un .msu qui ne sont pas des paquets.</summary>
    private static readonly string[] NotPackages = ["wsusscan", "desktopdeployment", "onepackage", "aggregatedmetadata"];

    private readonly string _folder;
    private readonly long _limit;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<(string Path, long Size, DateTime Written), Task<string>> _hashes = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);

    public PackageCache(string folder, long limit = DefaultLimit, TimeProvider? time = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        _folder = folder;
        _limit = limit;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Dossier du cache par défaut (<c>%LOCALAPPDATA%\NTLike\Paquets</c>).</summary>
    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "NTLike", "Paquets");

    public string Folder => _folder;

    /// <summary>Espace occupé, en octets.</summary>
    public long Size => Entries().Sum(e => e.Entry?.Bytes ?? 0);

    /// <summary>
    /// Paquets contenus dans un fichier, dans l'ordre où les ajouter (pile de maintenance d'abord). Null si le fichier ne s'extrait pas : il
    /// s'ajoute tel quel.
    /// </summary>
    /// <param name="path">Fichier .msu ou .cab.</param>
    /// <param name="runner">Lance <c>expand.exe</c>.</param>
    /// <param name="tools">Emplacement de <c>expand.exe</c>.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="IOException">Lecture ou écriture impossible.</exception>
    /// <exception cref="UnauthorizedAccessException">Accès refusé.</exception>
    public async Task<IReadOnlyList<ExpandedPackage>?> ExpandAsync(string path, IProcessRunner runner, IToolLocator tools, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(tools);
        if (!File.Exists(path) || !CabinetTool.IsCabinet(path))
        {
            return null;
        }

        var hash = await FingerprintAsync(path, cancellationToken).ConfigureAwait(false);
        var gate = _gates.GetOrAdd(hash, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var folder = Path.Combine(_folder, hash[..24]);
            var isNew = false;
            if (Read(folder) is not { } entry || entry is { Packages.Count: 0, Stacks: null } || !entry.Packages.All(p => File.Exists(Path.Combine(folder, p.Folder, Manifest)) && !HasCabinets(Path.Combine(folder, p.Folder))))
            {
                if (!HasRoomFor(new FileInfo(path).Length))
                {
                    return null;
                }

                entry = await ExtractAsync(path, folder, runner, tools, cancellationToken).ConfigureAwait(false);
                isNew = true;
            }

            Write(folder, entry with { Used = _time.GetUtcNow() });
            if (isNew)
            {
                CleanQuietly();
            }

            return entry.Packages.Count == 0 ? null : [.. entry.Packages.Select(p => new ExpandedPackage(Path.Combine(folder, p.Folder), p.Identity, p.Kb))];
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Identités des paquets d'un fichier déjà extrait ; vide s'il ne l'a pas été.</summary>
    /// <exception cref="IOException">Lecture impossible.</exception>
    /// <exception cref="UnauthorizedAccessException">Accès refusé.</exception>
    internal async Task<IReadOnlyList<CbsIdentity>> IdentitiesAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path) || !CabinetTool.IsCabinet(path))
        {
            return [];
        }

        var hash = await FingerprintAsync(path, cancellationToken).ConfigureAwait(false);
        return Read(Path.Combine(_folder, hash[..24])) is { } entry ? [.. entry.Packages.Select(p => CbsIdentity.TryParse(p.Identity)).OfType<CbsIdentity>()] : [];
    }

    /// <summary>
    /// Piles de maintenance d'un <c>.msu</c>. Au format WIM, seuls leurs cabinets (<c>SSU-*.cab</c>) en sortent, le temps de lire leur manifeste ;
    /// un cabinet est extrait une fois. Vide si le fichier est d'un autre format.
    /// </summary>
    /// <exception cref="IOException">Lecture ou écriture impossible.</exception>
    /// <exception cref="UnauthorizedAccessException">Accès refusé.</exception>
    internal async Task<IReadOnlyList<CbsIdentity>> ServicingStacksAsync(string path, IProcessRunner runner, IToolLocator tools, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        if (CabinetTool.IsCabinet(path))
        {
            await ExpandAsync(path, runner, tools, cancellationToken).ConfigureAwait(false);
            var hash = await FingerprintAsync(path, cancellationToken).ConfigureAwait(false);
            return Read(Path.Combine(_folder, hash[..24])) is not { } entry ? []
                : [.. entry.Packages.Select(p => p.Identity).Concat(entry.Stacks ?? []).Select(CbsIdentity.TryParse).OfType<CbsIdentity>().Where(i => i.Kind == Presets.UpdateKind.ServicingStack)];
        }

        var temporary = Path.Combine(_folder, "ssu" + TemporaryMark + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            using var source = new FileSource(path);
            var image = new WimImage(source);
            var found = new List<CbsIdentity>();
            foreach (var file in image.Files(1, static _ => false).Where(f => IsServicingStack(f.Path)).ToList())
            {
                var cabinet = Path.Combine(temporary, found.Count + ".cab");
                Directory.CreateDirectory(temporary);
                using (var content = image.Open(file))
                {
                    await using var input = new SourceStream(content);
                    await using var output = File.Create(cabinet);
                    await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                }

                var folder = Path.Combine(temporary, "contenu");
                await ExpandPackageAsync(cabinet, folder, runner, tools, cancellationToken).ConfigureAwait(false);
                if (ReadManifest(folder)?.Identity is not { Kind: Presets.UpdateKind.ServicingStack } identity)
                {
                    return [];
                }

                found.Add(identity);
                FileTree.Delete(folder);
            }

            return found;
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or EndOfStreamException or ArgumentException or OverflowException)
        {
            // Ni cabinet ni WIM lisible : DISM jugera.
            return [];
        }
        finally
        {
            Delete(temporary);
        }
    }

    private static bool IsServicingStack(string name) =>
        name.StartsWith("SSU-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".cab", StringComparison.OrdinalIgnoreCase);

    private Task<string> FingerprintAsync(string path, CancellationToken cancellationToken)
    {
        var info = new FileInfo(path);
        return _hashes.GetOrAdd((info.FullName, info.Length, info.LastWriteTimeUtc), static key => HashAsync(key.Path)).WaitAsync(cancellationToken);
    }

    /// <summary>Efface ce qui n'a pas servi depuis longtemps, puis le plus ancien tant que la limite de taille est dépassée.</summary>
    /// <returns>Octets libérés.</returns>
    public long Clean(TimeSpan? age = null)
    {
        var now = _time.GetUtcNow();
        var freed = 0L;
        var entries = Entries().OrderByDescending(e => e.Entry?.Used).ToList();
        var total = 0L;
        foreach (var (folder, entry) in entries)
        {
            var unused = entry is null ? now - Directory.GetLastWriteTimeUtc(folder) : now - entry.Used;
            if (entry is null ? unused > InUse : unused > (age ?? DefaultAge) || (unused >= InUse && total + entry.Bytes > _limit))
            {
                freed += Delete(folder) ? entry?.Bytes ?? 0 : 0;
            }
            else
            {
                total += entry?.Bytes ?? 0;
            }
        }

        return freed;
    }

    private void CleanQuietly()
    {
        try
        {
            Clean();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Le prochain paquet extrait recommencera.
        }
    }

    /// <summary>Efface tout.</summary>
    /// <returns>Octets libérés.</returns>
    public long Clear() => Entries().ToList().Sum(e => Delete(e.Folder) ? e.Entry?.Bytes ?? 0 : 0);

    private const string Manifest = "update.mum";

    private async Task<Stored> ExtractAsync(string path, string folder, IProcessRunner runner, IToolLocator tools, CancellationToken cancellationToken)
    {
        var temporary = folder + TemporaryMark + Guid.NewGuid().ToString("N")[..8];
        try
        {
            var packages = new List<StoredPackage>();
            var stacks = new List<string>();
            var first = Path.Combine(temporary, "0");
            await ExpandPackageAsync(path, first, runner, tools, cancellationToken).ConfigureAwait(false);
            if (IsDifferential(first))
            {
                // Fichiers différentiels : DISM ne sait les assembler qu'à partir du fichier d'origine. Seule la pile de maintenance se lit.
                foreach (var cabinet in Directory.EnumerateFiles(first).Where(f => IsServicingStack(Path.GetFileName(f))).ToList())
                {
                    var content = Path.Combine(temporary, "pile" + stacks.Count);
                    await ExpandPackageAsync(cabinet, content, runner, tools, cancellationToken).ConfigureAwait(false);
                    if (ReadManifest(content)?.Identity is not { Kind: Presets.UpdateKind.ServicingStack } identity)
                    {
                        stacks.Clear();
                        break;
                    }

                    stacks.Add(identity.ToString());
                }
            }
            else if (ReadManifest(first) is { } own)
            {
                packages.Add(new StoredPackage("0", own.Identity.ToString(), own.Kb));
            }
            else
            {
                var inner = Directory.EnumerateFiles(first, "*.cab")
                    .Where(f => !NotPackages.Any(n => Path.GetFileName(f).StartsWith(n, StringComparison.OrdinalIgnoreCase)))
                    .Order(StringComparer.OrdinalIgnoreCase)
                    .Select((f, i) => (File: f, Folder: (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)))
                    .ToList();
                await Parallel.ForEachAsync(
                    inner,
                    new ParallelOptions { MaxDegreeOfParallelism = Math.Min(ParallelExtractions, Environment.ProcessorCount), CancellationToken = cancellationToken },
                    async (cabinet, token) => await ExpandPackageAsync(cabinet.File, Path.Combine(temporary, cabinet.Folder), runner, tools, token).ConfigureAwait(false)).ConfigureAwait(false);
                var found = inner.Select(c => (c.Folder, Manifest: ReadManifest(Path.Combine(temporary, c.Folder)))).ToList();
                if (!found.Exists(f => f.Manifest is null || IsDifferential(Path.Combine(temporary, f.Folder))))
                {
                    packages.AddRange(found
                        .OrderBy(f => f.Manifest!.Identity.Kind == Presets.UpdateKind.ServicingStack ? 0 : 1)
                        .Select(f => new StoredPackage(f.Folder, f.Manifest!.Identity.ToString(), f.Manifest.Kb)));
                }
                else
                {
                    stacks.AddRange(found.Select(f => f.Manifest?.Identity).OfType<CbsIdentity>().Where(i => i.Kind == Presets.UpdateKind.ServicingStack).Select(i => i.ToString()));
                }

                FileTree.Delete(first);
            }

            // Rien à garder : la réponse seule évite de recommencer.
            foreach (var directory in Directory.EnumerateDirectories(temporary).Where(d => !packages.Exists(p => p.Folder == Path.GetFileName(d))).ToList())
            {
                FileTree.Delete(directory);
            }

            var entry = new Stored(Path.GetFileName(path), Directory.EnumerateFiles(temporary, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length), _time.GetUtcNow(), packages) { Stacks = stacks };
            Write(temporary, entry);
            FileTree.Delete(folder);
            FileTree.Move(temporary, folder);
            return entry;
        }
        finally
        {
            Delete(temporary);
        }
    }

    /// <summary>
    /// Développe un paquet. Celui de certaines mises à jour cumulatives (Windows 10, Server) n'a que son manifeste et des cabinets qui réunissent ses
    /// fichiers, annoncés par un <c>cablist.ini</c> : ils sont développés à côté de lui.
    /// </summary>
    private static async Task ExpandPackageAsync(string cabinet, string output, IProcessRunner runner, IToolLocator tools, CancellationToken cancellationToken)
    {
        await ExpandFileAsync(cabinet, output, runner, tools, cancellationToken).ConfigureAwait(false);
        if (!HasCabinets(output))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(output, "*.cab").Order(StringComparer.OrdinalIgnoreCase).ToList())
        {
            await ExpandFileAsync(file, output, runner, tools, cancellationToken).ConfigureAwait(false);
            File.Delete(file);
        }

        foreach (var list in Directory.EnumerateFiles(output, CabinetList).ToList())
        {
            File.Delete(list);
        }
    }

    private const string CabinetList = "*cablist.ini";

    private static bool HasCabinets(string folder) => Directory.EnumerateFiles(folder, CabinetList).Any();

    private static async Task ExpandFileAsync(string cabinet, string output, IProcessRunner runner, IToolLocator tools, CancellationToken cancellationToken)
    {
        ProcessResult result;
        try
        {
            result = await CabinetTool.ExpandAsync(cabinet, output, tools.ExpandPath, runner, TimeSpan.FromMinutes(60), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new IOException($"Extraction de {Path.GetFileName(cabinet)} impossible : {ex.Message}", ex);
        }

        if (result.ExitCode != 0)
        {
            throw new IOException($"Extraction de {Path.GetFileName(cabinet)} impossible (code {result.ExitCode}).");
        }
    }

    private static bool IsDifferential(string folder) =>
        Directory.EnumerateFiles(folder).Any(f => Path.GetExtension(f).ToLowerInvariant() is ".psf" or ".wim" or ".xpr") || File.Exists(Path.Combine(folder, "express.psf.cix.xml"));

    private static CbsManifest? ReadManifest(string folder)
    {
        var path = Path.Combine(folder, Manifest);
        if (!File.Exists(path))
        {
            return null;
        }

        using var stream = File.OpenRead(path);
        return CbsManifest.TryRead(stream);
    }

    private static async Task<string> HashAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream).ConfigureAwait(false));
    }

    /// <summary>Un paquet extrait occupe quatre à cinq fois la taille de son fichier.</summary>
    private bool HasRoomFor(long bytes)
    {
        try
        {
            Directory.CreateDirectory(_folder);
            return new DriveInfo(Path.GetFullPath(_folder)).AvailableFreeSpace > (bytes * 6) + (2L << 30);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            return true;
        }
    }

    private IEnumerable<(string Folder, Stored? Entry)> Entries() =>
        Directory.Exists(_folder) ? Directory.EnumerateDirectories(_folder).Select(d => (d, Read(d))) : [];

    private static Stored? Read(string folder)
    {
        try
        {
            var path = Path.Combine(folder, EntryName);
            return File.Exists(path) && JsonSerializer.Deserialize<Stored>(File.ReadAllBytes(path), UpdateStore.ManifestJson) is { Packages: not null } entry
                && entry.Packages.All(p => p is { Folder: { } name } && name.All(char.IsAsciiDigit)) ? entry : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static void Write(string folder, Stored entry) =>
        AtomicFile.Write(Path.Combine(folder, EntryName), JsonSerializer.SerializeToUtf8Bytes(entry, UpdateStore.ManifestJson));

    private static bool Delete(string folder)
    {
        try
        {
            FileTree.Delete(folder);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Encore ouvert : effacé au prochain nettoyage.
            return false;
        }
    }

    private sealed record StoredPackage(string Folder, string Identity, int? Kb);

    private sealed record Stored(string File, long Bytes, DateTimeOffset Used, IReadOnlyList<StoredPackage> Packages)
    {
        /// <summary>Piles de maintenance d'un fichier dont rien n'est gardé ; null dans une entrée écrite avant qu'elles y soient lues.</summary>
        public IReadOnlyList<string>? Stacks { get; init; }
    }
}
