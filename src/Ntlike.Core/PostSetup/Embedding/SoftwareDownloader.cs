using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Ntlike.Core.Downloads;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Serialization;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.PostSetup.Embedding;

/// <summary>Récupération impossible ; le message est une phrase montrée telle quelle.</summary>
public sealed class SoftwareDownloadException : Exception
{
    public SoftwareDownloadException(string message)
        : base(message)
    {
    }

    public SoftwareDownloadException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>Récupère un logiciel dans son dossier de l'espace de travail : adresse https, ou paquet winget et ses dépendances.</summary>
public sealed class SoftwareDownloader(FileDownloader files, IProcessRunner processes)
{
    /// <summary>Code de <c>winget</c> : aucun installateur ne correspond à l'architecture ou à la portée.</summary>
    private const int NoApplicableInstaller = -1978335216;

    private const int NoApplicationsFound = -1978335212;

    private static readonly string[] InstallerExtensions = [".exe", ".msi", ".msix", ".appx", ".msixbundle", ".appxbundle", ".zip"];

    /// <summary>Témoin écrit à côté du dossier quand il est complet.</summary>
    internal static string MarkerPath(string directory) => directory + ".pret";

    /// <param name="download">Logiciel à récupérer.</param>
    /// <param name="stamp">Construction en cours : un contenu qui peut changer n'est récupéré qu'une fois par construction.</param>
    /// <param name="report">Lignes du journal.</param>
    /// <param name="progress">Avancement, de 0 à 100.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="SoftwareDownloadException">Récupération impossible.</exception>
    public async Task DownloadAsync(SoftwareDownload download, string stamp, Action<string>? report = null, Action<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(download);
        ArgumentException.ThrowIfNullOrEmpty(stamp);
        report ??= static _ => { };
        if (await IsReadyAsync(download, stamp, cancellationToken).ConfigureAwait(false))
        {
            report($"Déjà récupéré : {download.Directory}");
            return;
        }

        try
        {
            WorkspaceFolders.Create(download.Directory);
            File.Delete(MarkerPath(download.Directory));
            if (download.Url is null)
            {
                Directory.Delete(download.Directory, recursive: true);
                WorkspaceFolders.Create(download.Directory);
            }

            if (download.Url is not null)
            {
                await DownloadFileAsync(download, report, progress, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await DownloadPackageAsync(download, report, cancellationToken).ConfigureAwait(false);
            }

            await File.WriteAllTextAsync(MarkerPath(download.Directory), stamp, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SoftwareDownloadException($"« {download.Name} » : écriture impossible dans {download.Directory}.", ex);
        }
    }

    /// <summary>Le dossier contient tout ce qui devait être récupéré ; le contenu n'est pas lu.</summary>
    /// <param name="download">Logiciel récupéré.</param>
    /// <param name="directory">Son dossier, vu de cet ordinateur.</param>
    internal static bool IsComplete(SoftwareDownload download, string directory)
    {
        if (!File.Exists(MarkerPath(directory)))
        {
            return false;
        }

        try
        {
            if (download.Url is not null)
            {
                return HasInstaller(download.FileName);
            }

            var package = ReadPackage(directory);
            return package?.Installers is { } installers
                && string.Equals(package.Id, download.PackageId, StringComparison.OrdinalIgnoreCase)
                && installers.All(i => i is not null && HasInstaller(i.File))
                && installers.Any(i => i.Main);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }

        // Le descriptif utilise des chemins Windows, y compris lors de la publication depuis Linux.
        bool HasInstaller(string? file) =>
            !string.IsNullOrWhiteSpace(file) && !WinPath.IsRooted(file) && file.IndexOfAny(['\0', ':']) < 0
            && !file.Split('\\', '/').Any(part => part is "" or "." or "..")
            && new FileInfo(LocalPath(directory, file)) is { Exists: true, Length: > 0 };
    }

    /// <summary>Le dossier est complet et chaque installateur a son empreinte connue. Lit tout le contenu.</summary>
    /// <param name="download">Logiciel récupéré.</param>
    /// <param name="directory">Son dossier, vu de cet ordinateur.</param>
    /// <param name="cancellationToken">Annulation, entre deux fichiers.</param>
    internal static bool IsIntact(SoftwareDownload download, string directory, CancellationToken cancellationToken)
    {
        if (!IsComplete(download, directory))
        {
            return false;
        }

        try
        {
            (string? File, string? Sha256)[] files = download.Url is not null
                ? [(download.FileName, download.Sha256)]
                : [.. ReadPackage(directory)!.Installers.Select(i => (i.File, i.Sha256))];
            foreach (var (file, expected) in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (expected is null)
                {
                    continue;
                }

                using var stream = File.OpenRead(LocalPath(directory, file!));
                if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(expected.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    internal static EmbeddedPackage? ReadPackage(string directory) =>
        NtlikeJson.Deserialize<EmbeddedPackage>(File.ReadAllText(Path.Combine(directory, PostSetupPaths.EmbeddedPackageFileName)));

    internal static string LocalPath(string directory, string file) => Path.Combine(directory, file.Replace('\\', Path.DirectorySeparatorChar));

    private static async Task<bool> IsReadyAsync(SoftwareDownload download, string stamp, CancellationToken cancellationToken)
    {
        if (!IsComplete(download, download.Directory))
        {
            return false;
        }

        if (!download.IsPinned && (await File.ReadAllTextAsync(MarkerPath(download.Directory), cancellationToken).ConfigureAwait(false)).Trim() != stamp)
        {
            return false;
        }

        return await Task.Run(() => IsIntact(download, download.Directory, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private async Task DownloadFileAsync(SoftwareDownload download, Action<string> report, Action<double>? progress, CancellationToken cancellationToken)
    {
        report($"Téléchargement : {download.Origin}");
        var destination = Path.Combine(download.Directory, download.FileName!);
        try
        {
            var result = await files.DownloadAsync(
                new DownloadRequest
                {
                    Address = download.Url!,
                    Destination = destination,
                    Sha256 = download.Sha256,
                    AllowInsecure = true,
                    Place = (_, received) => received.Size > 0
                        ? destination
                        : throw new DownloadException(DownloadErrorKind.SizeMismatch, "L'installateur reçu est vide."),
                },
                progress is null ? null : new DirectProgress(progress),
                cancellationToken).ConfigureAwait(false);
            report($"SHA-256 : {result.Sha256}" + (result.IsVerified ? " (vérifiée)" : string.Empty));
        }
        catch (DownloadException ex)
        {
            throw new SoftwareDownloadException($"« {download.Name} » : {Lower(ex.Message)}", ex);
        }
    }

    private async Task DownloadPackageAsync(SoftwareDownload download, Action<string> report, CancellationToken cancellationToken)
    {
        ProcessResult? result = null;
        foreach (var filter in Filters(download))
        {
            var arguments = $"download --id {CommandLine.Quote(download.PackageId!)} --exact --source winget --download-directory {CommandLine.QuoteAlways(download.Directory)}"
                + (download.Version is null ? string.Empty : " --version " + CommandLine.QuoteAlways(download.Version))
                + filter + " --accept-package-agreements --accept-source-agreements --disable-interactivity";
            report("> winget " + arguments);
            try
            {
                result = await processes.RunAsync(new ProcessRequest("winget.exe", arguments) { Timeout = TimeSpan.FromHours(2) }, line => Relay(line, report), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new SoftwareDownloadException($"« {download.Name} » : winget est absent de cet ordinateur.", ex);
            }

            if (result.ExitCode != NoApplicableInstaller)
            {
                break;
            }
        }

        if (result!.TimedOut)
        {
            throw new SoftwareDownloadException($"« {download.Name} » : winget n'a pas terminé en 2 heures.");
        }

        if (result.ExitCode != 0)
        {
            var reason = result.ExitCode switch
            {
                NoApplicableInstaller => "aucun installateur pour cette architecture",
                NoApplicationsFound => $"paquet {download.PackageId} introuvable",
                _ => $"winget a échoué (0x{result.ExitCode:X8})",
            };
            throw new SoftwareDownloadException($"« {download.Name} » : {reason}.");
        }

        var package = await DescribeAsync(download, cancellationToken).ConfigureAwait(false);
        foreach (var installer in package.Installers)
        {
            report($"{(installer.Main ? "Installateur" : "Dépendance")} : {installer.File} {installer.Arguments}".TrimEnd());
        }

        await File.WriteAllTextAsync(Path.Combine(download.Directory, PostSetupPaths.EmbeddedPackageFileName), NtlikeJson.Serialize(package), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Filtres essayés tour à tour : l'architecture de l'image puis celles qu'elle sait exécuter, avec la portée demandée puis sans elle
    /// (beaucoup de manifestes ne la précisent pas).
    /// </summary>
    internal static IEnumerable<string> Filters(SoftwareDownload download)
    {
        string[] architectures = download.Architecture switch
        {
            ImageArchitecture.X86 => ["x86"],
            ImageArchitecture.Arm64 => ["arm64", "x64", "x86"],
            _ => ["x64", "x86"],
        };
        var scope = " --scope " + (download.MachineScope ? "machine" : "user");
        return architectures.Select(a => " --architecture " + a + scope).Concat(architectures.Select(a => " --architecture " + a));
    }

    /// <summary>Lit les manifestes écrits par winget : dépendances (sous-dossiers) d'abord, installateur demandé ensuite.</summary>
    internal static async Task<EmbeddedPackage> DescribeAsync(SoftwareDownload download, CancellationToken cancellationToken)
    {
        var root = download.Directory;
        var manifests = Directory.EnumerateFiles(root, "*.yaml", SearchOption.AllDirectories)
            .OrderBy(f => string.Equals(Path.GetDirectoryName(f), root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var installers = new List<(EmbeddedInstaller Installer, WingetManifest Manifest)>();
        foreach (var path in manifests)
        {
            var manifest = WingetManifest.Parse(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
            var file = Directory.EnumerateFiles(Path.GetDirectoryName(path)!)
                .FirstOrDefault(f => Path.GetFileNameWithoutExtension(f) == Path.GetFileNameWithoutExtension(path) && InstallerExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()));
            if (file is null)
            {
                continue;
            }

            var main = string.Equals(manifest.PackageId, download.PackageId, StringComparison.OrdinalIgnoreCase);
            installers.Add((await DescribeInstallerAsync(download, manifest, file, main, cancellationToken).ConfigureAwait(false), manifest));
        }

        if (!installers.Any(i => i.Installer.Main))
        {
            throw new SoftwareDownloadException($"« {download.Name} » : aucun installateur reconnu dans les fichiers de winget.");
        }

        var ordered = installers.OrderBy(i => i.Installer.Main).Select(i => i.Installer).ToList();
        return new EmbeddedPackage(download.PackageId!, installers.First(i => i.Installer.Main).Manifest.Version, ordered);
    }

    private static async Task<EmbeddedInstaller> DescribeInstallerAsync(SoftwareDownload download, WingetManifest manifest, string file, bool main, CancellationToken cancellationToken)
    {
        var label = main ? $"« {download.Name} »" : $"« {download.Name} », dépendance {manifest.PackageId}";
        var type = manifest.InstallerType;
        string? sha256 = null;
        if (type == "zip")
        {
            if (manifest.NestedInstallerFile is null || manifest.NestedInstallerType is null or "portable")
            {
                throw new SoftwareDownloadException($"{label} : programme portable, winget doit l'installer sur le poste.");
            }

            type = manifest.NestedInstallerType;
            file = await ExtractAsync(file, manifest.NestedInstallerFile, label, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            sha256 = await HashAsync(file, cancellationToken).ConfigureAwait(false);
        }

        if (new FileInfo(file).Length == 0)
        {
            throw new SoftwareDownloadException($"{label} : installateur vide.");
        }

        var kind = type switch
        {
            "msi" or "wix" => "Msi",
            "msix" or "appx" => "Msix",
            "exe" or "burn" or "inno" or "nullsoft" => "Exe",
            _ => throw new SoftwareDownloadException($"{label} : type d'installateur « {type} » non pris en charge sans winget."),
        };

        // « /quiet » et « /norestart » d'un MSI sont déjà ajoutés sur le poste.
        var arguments = kind switch
        {
            "Msi" => string.Join(' ', CommandLine.Split(manifest.Silent ?? string.Empty)
                .Where(a => a.Contains('=', StringComparison.Ordinal)).Select(QuoteProperty).Append(manifest.Custom ?? string.Empty)).Trim(),
            "Msix" => string.Empty,
            _ => manifest.SilentArguments(type),
        };
        if (main)
        {
            arguments = (download.OverrideArguments ?? arguments + " " + download.CustomArguments).Trim();
        }

        return new EmbeddedInstaller(
            Path.GetRelativePath(download.Directory, file).Replace('/', '\\'),
            kind,
            arguments,
            manifest.SuccessExitCodes,
            manifest.RebootExitCodes,
            sha256,
            manifest.ProductCode,
            main);
    }

    /// <summary>Propriété MSI : la valeur qui contient une espace est mise entre guillemets, pas le nom.</summary>
    private static string QuoteProperty(string property)
    {
        var equal = property.IndexOf('=', StringComparison.Ordinal);
        var value = property[(equal + 1)..];
        return value.Any(char.IsWhiteSpace) && !value.StartsWith('"') ? property[..(equal + 1)] + "\"" + value + "\"" : property;
    }

    /// <summary>Extrait l'archive à côté d'elle, puis la supprime.</summary>
    private static async Task<string> ExtractAsync(string archive, string nested, string label, CancellationToken cancellationToken)
    {
        var folder = Path.Combine(Path.GetDirectoryName(archive)!, Path.GetFileNameWithoutExtension(archive));
        try
        {
            await ZipFile.ExtractToDirectoryAsync(archive, folder, overwriteFiles: true, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException ex)
        {
            throw new SoftwareDownloadException($"{label} : archive illisible.", ex);
        }

        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        var file = Path.GetFullPath(Path.Combine(folder, nested.Replace('\\', Path.DirectorySeparatorChar)));
        if (!file.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
        {
            throw new SoftwareDownloadException($"{label} : installateur absent de l'archive.");
        }

        File.Delete(archive);
        return file;
    }

    private static async Task<string> HashAsync(string file, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(file);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Garde les phrases de winget, sans ses barres d'avancement.</summary>
    private static void Relay(string line, Action<string> report)
    {
        var text = line.Trim();
        if (text.Length > 3 && text.Any(char.IsLetter) && !text.Contains('█', StringComparison.Ordinal) && !text.Contains('▒', StringComparison.Ordinal))
        {
            report("    " + text);
        }
    }

    private static string Lower(string message) => message.Length > 1 && char.IsLower(message[1]) ? char.ToLowerInvariant(message[0]) + message[1..] : message;

    /// <summary>Avancement transmis sans changer de fil.</summary>
    private sealed class DirectProgress(Action<double> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value)
        {
            if (value.Percent is { } percent)
            {
                report(percent);
            }
        }
    }
}
