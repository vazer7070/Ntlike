using System.ComponentModel;
using System.Formats.Asn1;
using System.IO.Compression;
using System.Security.Cryptography;
using Ntlike.Core.Downloads;
using Ntlike.Core.Drivers.Signing;
using Ntlike.Core.Execution;
using Ntlike.Core.Languages.Sources;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Languages.Files;

/// <summary>
/// Contrôle d'un ISO de langues : chaque .cab signé l'est par Microsoft et n'a pas été modifié. Quand les .cab n'ont pas de signature propre,
/// le catalogue <c>update.cat</c> qu'ils contiennent répond, comme pour DISM ; un module en application porte la sienne.
/// </summary>
internal sealed class LanguageFileCheck(IProcessRunner runner, IToolLocator tools)
{
    /// <summary>Paquets sans signature propre dont le catalogue est lu.</summary>
    private const int Samples = 5;

    private const int MaxSignature = 16 * 1024 * 1024;

    /// <summary>Contrôle aussi l'autorité du certificat ; faux pour les essais.</summary>
    internal bool ChecksAuthority { get; init; } = true;

    /// <exception cref="DownloadException">L'ISO est illisible, ou un fichier n'est pas de Microsoft.</exception>
    public async Task RunAsync(string path, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        try
        {
            using var disc = DiscImage.Open(path);
            await RunAsync(disc, progress, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException ex)
        {
            throw new DownloadException(DownloadErrorKind.NotAnImage, "Le fichier reçu n'est pas un ISO lisible.", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DownloadException(DownloadErrorKind.Disk, "ISO impossible à relire.", ex);
        }
    }

    private async Task RunAsync(DiscImage disc, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var cabinets = disc.Files.Where(f => Has(f, ".cab")).ToList();
        var total = Math.Max(1, cabinets.Sum(f => f.Size));
        var done = 0L;
        var signed = 0;
        var unsigned = new List<DiscFile>();
        foreach (var file in cabinets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var content = disc.OpenRead(file.Path)!;
            var signature = CabinetSignature.Check(content, ChecksAuthority);
            switch (signature.State)
            {
                case CabinetSignatureState.Valid:
                    signed++;
                    break;
                case CabinetSignatureState.Unsigned:
                    unsigned.Add(file);
                    break;
                default:
                    throw Refuse(file, signature.State == CabinetSignatureState.OtherPublisher ? $"signé par « {signature.Signer ?? "inconnu"} »" : signature.Reason ?? "fichier abîmé");
            }

            progress?.Report(100d * (done += file.Size) / total);
        }

        foreach (var app in disc.Files.Where(f => Has(f, ".appx") || Has(f, ".msix")))
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var content = disc.OpenRead(app.Path)!;
            if (SignerOf(content) is var signer && signer != CabinetSignature.Publisher)
            {
                throw Refuse(app, $"signé par « {signer ?? "inconnu"} »");
            }

            signed++;
        }

        // Le plus petit d'abord : un seul fichier des grands modules demande autant de lecture que le contrôle entier.
        foreach (var file in signed > 0 ? [] : unsigned.Where(f => f.Path.Contains("-Package~", StringComparison.OrdinalIgnoreCase) || f.Path.Contains("Language-Pack", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f.Size).Take(Samples))
        {
            using var content = disc.OpenRead(file.Path)!;
            await CheckCatalogAsync(file, content, cancellationToken).ConfigureAwait(false);
            signed++;
        }

        if (signed == 0)
        {
            throw new DownloadException(DownloadErrorKind.NotAnImage, "Aucun fichier signé par Microsoft dans cet ISO : il n'est pas gardé.");
        }
    }

    /// <summary>Extrait et contrôle le catalogue d'un paquet, qui doit couvrir son manifeste.</summary>
    private async Task CheckCatalogAsync(DiscFile file, Stream content, CancellationToken cancellationToken)
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-langues-").FullName;
        try
        {
            var cabinet = Path.Combine(folder, "paquet.cab");
            var output = Directory.CreateDirectory(Path.Combine(folder, "contenu")).FullName;
            await using (var target = File.Create(cabinet))
            {
                await content.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
            }

            foreach (var name in new[] { "update.cat", "update.mum" })
            {
                var request = OperatingSystem.IsWindows()
                    ? new ProcessRequest(tools.ExpandPath, $"{CommandLine.QuoteAlways(cabinet)} -F:{name} {CommandLine.QuoteAlways(output)}")
                    : new ProcessRequest("cabextract", $"-q -F {name} -d {CommandLine.QuoteAlways(output)} {CommandLine.QuoteAlways(cabinet)}");
                await runner.RunAsync(request with { Timeout = TimeSpan.FromMinutes(10) }, null, cancellationToken).ConfigureAwait(false);
            }

            var (catalogFile, manifest) = (Path.Combine(output, "update.cat"), Path.Combine(output, "update.mum"));
            if (!File.Exists(catalogFile) || !File.Exists(manifest)
                || DriverCatalog.Read(await File.ReadAllBytesAsync(catalogFile, cancellationToken).ConfigureAwait(false)) is not { } catalog)
            {
                throw Refuse(file, "sans signature");
            }

            if (catalog.Problem is { } problem || catalog.Signer is null)
            {
                throw Refuse(file, "catalogue de signature refusé");
            }

            if (CabinetSignature.OrganizationOf(catalog.Signer) is var signer && signer != CabinetSignature.Publisher)
            {
                throw Refuse(file, $"signé par « {signer ?? "inconnu"} »");
            }

            if (ChecksAuthority && CabinetSignature.IsTrusted(catalog.Signer, catalog.Certificates) == false)
            {
                throw Refuse(file, "autorité inconnue de Windows");
            }

            if (!catalog.Contains(await File.ReadAllBytesAsync(manifest, cancellationToken).ConfigureAwait(false)))
            {
                throw Refuse(file, "manifeste absent de son catalogue");
            }
        }
        catch (Win32Exception ex)
        {
            throw new DownloadException(DownloadErrorKind.Preparation, "Signature des fichiers non vérifiée : ISO non gardé.", ex);
        }
        finally
        {
            try
            {
                FileTree.Delete(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Dossier temporaire encore ouvert (antivirus) : Windows le nettoiera.
            }
        }
    }

    /// <summary>Organisation qui a signé une application ; null si la signature est absente ou fausse. DISM contrôle le contenu à l'installation.</summary>
    private static string? SignerOf(Stream app)
    {
        try
        {
            using var archive = new ZipArchive(app, ZipArchiveMode.Read, leaveOpen: true);
            if (archive.GetEntry("AppxSignature.p7x") is not { Length: > 4 and < MaxSignature } entry)
            {
                return null;
            }

            using var content = entry.Open();
            var signature = new byte[entry.Length];
            content.ReadExactly(signature);
            return signature.AsSpan().StartsWith("PKCX"u8) && DriverCatalog.ReadMessage(signature.AsMemory(4), CabinetSignature.IndirectData) is { Problem: null, Signer: { } signer }
                ? CabinetSignature.OrganizationOf(signer) : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or AsnContentException or CryptographicException or ArgumentException or OverflowException)
        {
            return null;
        }
    }

    private static bool Has(DiscFile file, string extension) => file.Path.EndsWith(extension, StringComparison.OrdinalIgnoreCase);

    private static DownloadException Refuse(DiscFile file, string reason) =>
        new(DownloadErrorKind.NotAnImage, $"{WinPath.GetFileName(file.Path)} : {reason}. L'ISO n'est pas gardé.");
}
