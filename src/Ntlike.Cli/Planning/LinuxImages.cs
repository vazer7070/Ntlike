using Ntlike.Core.Linux.Images;
using Ntlike.Core.Presets;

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

    /// <summary>Système d'une image donnée à une commande de preset, sans en exiger la lecture complète.</summary>
    /// <exception cref="CliException">Fichier ou dossier introuvable.</exception>
    public static PresetSystem SystemOf(IHostEnvironment host, string source, CancellationToken cancellationToken)
    {
        var path = HostPaths.ToAbsolute(source);
        return !File.Exists(path) && !Directory.Exists(path) ? throw new CliException(ExitCodes.InvalidArguments, $"Source introuvable : {path}")
            : Read(host, path, cancellationToken) is null ? PresetSystem.Windows : PresetSystem.Linux;
    }

    /// <summary>Refuse une image Linux dans une commande qui ne sert que Windows ; une source absente ou illisible est laissée à la commande.</summary>
    /// <param name="host">Ordinateur.</param>
    /// <param name="source">Fichier ou dossier donné à la commande.</param>
    /// <param name="advice">Ce qui convient à une image Linux.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <param name="message">Raison du refus.</param>
    /// <exception cref="CliException">Image Linux.</exception>
    public static void Refuse(IHostEnvironment host, string source, string advice, CancellationToken cancellationToken, string message = "Commande réservée aux images Windows.")
    {
        LinuxImageInfo? image;
        try
        {
            image = Read(host, source, cancellationToken);
        }
        catch (CliException)
        {
            return;
        }

        if (image is not null)
        {
            throw new CliException(ExitCodes.InvalidArguments, message, advice);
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
