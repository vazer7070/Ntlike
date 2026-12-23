using Ntlike.Core.Linux.Images;

namespace Ntlike.Cli.Planning;

/// <summary>Lecture des images Linux pour les commandes : sans Windows, sans montage ni droits.</summary>
internal static class LinuxImages
{
    /// <summary>Image Linux de la source ; null si ce n'en est pas une ou si le chemin n'est pas accessible ici.</summary>
    /// <exception cref="CliException">Image incomplète, abîmée ou d'un format que NTLike ne lit pas.</exception>
    public static LinuxImageInfo? Read(IHostEnvironment host, string source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (host.ToLocalPath(source) is not { Length: > 0 } path)
        {
            return null;
        }

        // Un administrateur de Windows l'apprend à l'ouverture ; sans lui, « droits d'administrateur » cacherait la vraie raison.
        if (!(host.IsWindows && host.Elevation.IsElevated) && !File.Exists(path) && !Directory.Exists(path))
        {
            throw new CliException(ExitCodes.InvalidArguments, $"Source introuvable : {source}");
        }

        try
        {
            return LinuxImageProbe.Read(path, null, cancellationToken);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (EndOfStreamException)
        {
            throw new CliException(ExitCodes.Error, $"Image incomplète : {source}", "Téléchargez-la ou copiez-la de nouveau.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            throw new CliException(ExitCodes.Error, $"Image illisible : {source}", ex.Message);
        }
    }

    /// <summary>Variantes désignées par <c>--index</c> : numéro (comme dans « ntlike info »), identifiant ou nom. Toutes si rien n'est indiqué.</summary>
    /// <exception cref="CliException">Une variante demandée n'existe pas.</exception>
    public static IReadOnlyList<LinuxVariant> Select(LinuxImageInfo image, IReadOnlyCollection<string> names, string source)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(names);
        if (names.Count == 0)
        {
            return image.Variants;
        }

        var missing = names.Where(n => Find(image, n) is null).ToList();
        if (missing.Count > 0)
        {
            throw new CliException(
                ExitCodes.InvalidArguments,
                $"Variante absente de {source} : {string.Join(", ", missing)}.",
                image.Variants.Count == 0 ? "Cette image n'a pas de variante." : $"Variantes : {string.Join(", ", image.Variants.Select((v, i) => $"{i + 1} ({v.Id})"))}.");
        }

        return image.Variants.Where(v => names.Any(n => Find(image, n) == v)).ToList();
    }

    private static LinuxVariant? Find(LinuxImageInfo image, string name) =>
        image.Variants.FirstOrDefault(v => LinuxTargets.IsNamed(v, name))
        ?? (int.TryParse(name, out var number) ? image.Variants.ElementAtOrDefault(number - 1) : null);
}
