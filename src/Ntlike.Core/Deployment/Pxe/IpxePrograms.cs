using System.Formats.Tar;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Ntlike.Core.Downloads;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Deployment.Pxe;

/// <summary>Fichier d'un programme de démarrage.</summary>
/// <param name="Path">Chemin sous la racine TFTP, avec des <c>/</c>.</param>
/// <param name="IsOptional">Le programme démarre sans lui.</param>
public sealed record IpxeFile(string Path, bool IsOptional = false)
{
    /// <summary>Adresse chez son éditeur, employée si l'origine n'a pas ce fichier ; null = aucune.</summary>
    public string? Address { get; init; }

    /// <summary>Empreinte SHA-256 du fichier publié à <see cref="Address"/>.</summary>
    public string? Sha256 { get; init; }
}

/// <summary>Programmes iPXE à copier d'un serveur, d'un dossier ou d'une archive.</summary>
public static partial class IpxePrograms
{
    /// <summary>Version publiée par FOG, employée quand le preset ne donne pas d'origine.</summary>
    public const string Version = "v2.0.0-fog.11";

    private const string Releases = "https://github.com/FOGProject/fog-ipxe/releases/download/";

    /// <summary>Archives publiées par FOG : programmes, puis chaîne signée pour Secure Boot. Chacune a son empreinte <c>.sha256</c>.</summary>
    public static IReadOnlyList<string> Archives { get; } = [$"{Releases}{Version}/fog-ipxe-{Version}.tar.gz", $"{Releases}{Version}/fog-ipxe-secureboot-{Version}.tar.gz"];

    /// <summary>Version de wimboot, qui démarre une image Windows depuis iPXE.</summary>
    public const string WimbootVersion = "v2.9.0";

    /// <summary>wimboot de chaque type de poste UEFI ; en BIOS, WDS démarre lui-même ses images.</summary>
    private static readonly IReadOnlyDictionary<PxeClientKind, IpxeFile> Wimboot = new Dictionary<PxeClientKind, IpxeFile>
    {
        [PxeClientKind.UefiX86] = Published("wimboot.i386", "b770ad4fa6111d688c062478de3849806b9c3e94a6b770453ef56c94fec254d9"),
        [PxeClientKind.UefiX64] = Published("wimboot", "5f067ccdc4d084d5bf77b6c853bd0f8402dfc2b4cd1b103d358993ae97fae8e3"),
        [PxeClientKind.UefiArm64] = Published("wimboot.arm64", "b1440c6386981fb447b2f341294ec7a59546d496dff0f075b0f698c853f1c949"),
    };

    /// <summary>Fichiers des programmes choisis, avec ce que chacun lit ensuite.</summary>
    /// <param name="bootFiles">Programme de chaque type de poste.</param>
    /// <param name="windows">Ajoute de quoi démarrer les images de WDS.</param>
    public static IReadOnlyList<IpxeFile> Files(PxeBootFiles bootFiles, bool windows = false)
    {
        ArgumentNullException.ThrowIfNull(bootFiles);
        var chosen = PxeClientType.All.Where(t => Clean(bootFiles.For(t.Kind)) is not null).ToList();
        return chosen.SelectMany(t => Next(Clean(bootFiles.For(t.Kind))!).Prepend(new IpxeFile(Clean(bootFiles.For(t.Kind))!)))
            .Concat(windows ? chosen.Where(t => Wimboot.ContainsKey(t.Kind)).Select(t => Wimboot[t.Kind]) : [])
            .GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(f => f.IsOptional).First())
            .ToList();
    }

    private static IpxeFile Published(string name, string sha256) =>
        new(name, IsOptional: true) { Address = $"https://github.com/ipxe/wimboot/releases/download/{WimbootVersion}/{name}", Sha256 = sha256 };

    /// <summary>
    /// Fichiers qu'un chargeur signé (shim) cherche à côté de lui : l'iPXE du même nom, ou <c>grubx64.efi</c>, et le gestionnaire de clés.
    /// </summary>
    internal static IReadOnlyList<IpxeFile> Next(string file)
    {
        var at = file.LastIndexOf('/') + 1;
        var match = ShimName().Match(file[at..]);
        if (!match.Success)
        {
            return [];
        }

        var architecture = match.Groups["arch"].Value.ToLowerInvariant();
        var name = match.Groups["name"].Value.TrimEnd('-') is { Length: > 0 } prefix ? prefix + ".efi" : $"grub{architecture}.efi";
        return [new IpxeFile(file[..at] + name), new IpxeFile($"{file[..at]}mm{architecture}.efi", IsOptional: true)];
    }

    /// <summary>Chemin relatif d'un fichier de démarrage ; null s'il est vide ou n'est pas un fichier TFTP.</summary>
    internal static string? Clean(string? file)
    {
        var path = file?.Trim().Replace('\\', '/').TrimStart('/');
        return string.IsNullOrEmpty(path) || path.Contains("://", StringComparison.Ordinal) || path.Split('/').Any(p => p is ".." or "." or "" || p.IndexOfAny([':', '*', '?', '"', '<', '>', '|']) >= 0) ? null : path;
    }

    /// <summary>Origine représentable : dossier, archive, ou adresse http, https ou tftp.</summary>
    public static bool IsSource(string value)
    {
        var text = value.Trim();
        return !text.Contains("://", StringComparison.Ordinal)
            || PxeSettings.IsHttpUrl(text)
            || (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == "tftp" && uri.Host.Length > 0);
    }

    [GeneratedRegex("^(?<name>.*?-|)shim(?<arch>x64|aa64|ia32)\\.efi$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ShimName();
}

/// <summary>Réunit les programmes iPXE dans un dossier (<c>ntlike pxe files</c>).</summary>
/// <param name="Files">Fichiers voulus.</param>
/// <param name="Source">Dossier, archive ou adresse ; null = archives publiées par FOG.</param>
/// <param name="Folder">Dossier à remplir.</param>
public sealed record CollectIpxeProgramsAction(IReadOnlyList<IpxeFile> Files, string? Source, string Folder) : HostedAction
{
    /// <summary>Dossier de travail.</summary>
    public required string Work { get; init; }

    public override string Command => "pxe files";

    public override string CommandOptions => (Source is null ? string.Empty : "--from " + CommandLine.QuoteAlways(Source) + " ") + "--output " + CommandLine.QuoteAlways(Folder);

    public override string Summary => "Programmes iPXE";

    public override IReadOnlyList<string> Details => [Source ?? "FOG " + IpxePrograms.Version, .. Files.Where(f => !f.IsOptional || f.Address is not null).Select(f => f.Path)];

    public override IEnumerable<string?> Definition => [.. base.Definition, .. Files.Where(f => f.IsOptional).SelectMany(f => new[] { f.Path, f.Sha256 })];

    public override IEnumerable<string> Reads => Source is null ? [] : [Source.Trim()];

    public override bool HasChecks => false;

    public override async Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var root = LocalPathFileSystem.PathForThisComputer(Folder);
        Directory.CreateDirectory(root);
        var work = LocalPathFileSystem.PathForThisComputer(Work);
        Directory.CreateDirectory(work);
        using var client = context.GetService<FileDownloader>() is null ? DownloadHttp.CreateClient() : null;
        var downloader = context.GetService<FileDownloader>() ?? new FileDownloader(client!);
        var source = Source?.Trim().TrimEnd('/');
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (source is null)
        {
            foreach (var address in IpxePrograms.Archives)
            {
                var sums = await DownloadAsync(downloader, address + ".sha256", work, null, cancellationToken).ConfigureAwait(false);
                var sum = (await File.ReadAllTextAsync(sums, cancellationToken).ConfigureAwait(false)).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                if (sum is not { Length: 64 } || !sum.All(char.IsAsciiHexDigit))
                {
                    throw new InvalidDataException($"Empreinte illisible : {address}.sha256");
                }

                await ExtractAsync(await DownloadAsync(downloader, address, work, sum, cancellationToken).ConfigureAwait(false), root, found, cancellationToken).ConfigureAwait(false);
            }
        }
        else if (IsArchive(source))
        {
            var archive = source.Contains("://", StringComparison.Ordinal) ? await DownloadAsync(downloader, source, work, null, cancellationToken).ConfigureAwait(false) : LocalPathFileSystem.PathForThisComputer(source);
            await ExtractAsync(archive, root, found, cancellationToken).ConfigureAwait(false);
        }
        else if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme == "tftp")
        {
            await ReadTftpAsync(context.GetService<PxeProbeNetwork>() ?? new PxeProbeNetwork(), uri, root, found, cancellationToken).ConfigureAwait(false);
        }
        else if (source.Contains("://", StringComparison.Ordinal))
        {
            foreach (var file in Files)
            {
                try
                {
                    var received = await DownloadAsync(downloader, $"{source}/{string.Join('/', file.Path.Split('/').Select(Uri.EscapeDataString))}", work, null, cancellationToken).ConfigureAwait(false);
                    Place(received, Target(root, file.Path));
                    found.Add(file.Path);
                }
                catch (DownloadException) when (file.IsOptional)
                {
                    // Facultatif, et absent du serveur.
                }
            }
        }
        else
        {
            var folder = LocalPathFileSystem.PathForThisComputer(source);
            foreach (var file in Files)
            {
                // L'arborescence de FOG, sinon tous les fichiers côte à côte.
                var path = new[] { Target(folder, file.Path), Path.Combine(folder, file.Path.Split('/')[^1]) }.FirstOrDefault(File.Exists);
                if (path is not null)
                {
                    var target = Target(root, file.Path);
                    if (!string.Equals(Path.GetFullPath(path), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        File.Copy(path, target, overwrite: true);
                    }

                    found.Add(file.Path);
                }
            }
        }

        if (Files.Where(f => !f.IsOptional && !found.Contains(f.Path)).Select(f => f.Path).ToList() is { Count: > 0 } missing)
        {
            throw new FileNotFoundException($"Absent de {source ?? "FOG " + IpxePrograms.Version} : {string.Join(", ", missing)}.");
        }

        foreach (var file in Files.Where(f => f.Address is not null && !found.Contains(f.Path)))
        {
            try
            {
                Place(await DownloadAsync(downloader, file.Address!, work, file.Sha256, cancellationToken).ConfigureAwait(false), Target(root, file.Path));
                found.Add(file.Path);
            }
            catch (DownloadException ex)
            {
                context.Warn($"{file.Path} non téléchargé : {ex.Message}");
            }
        }

        context.Report($"{found.Count} fichiers dans {root}");
    }

    private static bool IsArchive(string source) =>
        source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || source.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) || source.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase);

    private static string Target(string root, string path) => Path.Combine([root, .. path.Split('/')]);

    private static async Task<string> DownloadAsync(FileDownloader downloader, string address, string work, string? sha256, CancellationToken cancellationToken)
    {
        var destination = Path.Combine(work, address[(address.LastIndexOf('/') + 1)..]);
        File.Delete(destination);
        await downloader.DownloadAsync(new DownloadRequest { Address = address, Destination = destination, Sha256 = sha256, AllowInsecure = true }, null, cancellationToken).ConfigureAwait(false);
        return destination;
    }

    private static void Place(string received, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(received, target, overwrite: true);
    }

    /// <summary>Extrait les seuls fichiers voulus, au même chemin, ou sous le dossier unique de l'archive.</summary>
    private async Task ExtractAsync(string archive, string root, HashSet<string> found, CancellationToken cancellationToken)
    {
        async Task AddAsync(string name, Func<Stream?> open)
        {
            var path = name.Replace('\\', '/').TrimStart('.', '/');
            if ((Files.FirstOrDefault(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase))
                    ?? Files.FirstOrDefault(f => string.Equals(f.Path, path[(path.IndexOf('/', StringComparison.Ordinal) + 1)..], StringComparison.OrdinalIgnoreCase))) is not { } file
                || (found.Contains(file.Path) && !string.Equals(file.Path, path, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            var target = Target(root, file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var content = open();
            if (content is null)
            {
                return;
            }

            await using var output = File.Create(target);
            await content.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            found.Add(file.Path);
        }

        if (archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(archive);
            foreach (var entry in zip.Entries.Where(e => e.Name.Length > 0))
            {
                await AddAsync(entry.FullName, entry.Open).ConfigureAwait(false);
            }

            return;
        }

        await using var file = File.OpenRead(archive);
        await using var gzip = new GZipStream(file, CompressionMode.Decompress);
        await using var reader = new TarReader(gzip);
        while (await reader.GetNextEntryAsync(cancellationToken: cancellationToken).ConfigureAwait(false) is { } entry)
        {
            if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
            {
                await AddAsync(entry.Name, () => entry.DataStream).ConfigureAwait(false);
            }
        }
    }

    private async Task ReadTftpAsync(PxeProbeNetwork network, Uri source, string root, HashSet<string> found, CancellationToken cancellationToken)
    {
        var prefix = source.AbsolutePath.Trim('/') is { Length: > 0 } path ? Uri.UnescapeDataString(path) + "/" : string.Empty;
        foreach (var file in Files)
        {
            var target = Target(root, file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            PxeFileResult result;
            await using (var content = File.Create(target + ".new"))
            {
                result = await network.ReadTftpAsync(source.Host, prefix + file.Path, content, TimeSpan.FromMinutes(2), cancellationToken).ConfigureAwait(false);
            }

            if (result is { TimedOut: false, Error: null, Size: > 0 })
            {
                File.Move(target + ".new", target, overwrite: true);
                found.Add(file.Path);
                continue;
            }

            File.Delete(target + ".new");
            if (!file.IsOptional)
            {
                throw new IOException($"{result.Source} : {(result.TimedOut ? "aucune réponse." : result.Error ?? "fichier vide.")}");
            }
        }
    }
}
