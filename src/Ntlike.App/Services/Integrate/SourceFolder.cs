using Ntlike.Core.Planning;

namespace Ntlike.App.Services.Integrate;

/// <summary>Ce que l'on sait d'un dossier source (fichiers des fonctionnalités ou des capacités).</summary>
public enum SourceFolderState
{
    /// <summary>Aucun dossier indiqué.</summary>
    Empty,

    /// <summary>Le chemin commence par <c>{media}</c> et aucun support n'est ouvert : vérification impossible pour l'instant.</summary>
    MediaNotOpen,

    /// <summary>Le chemin commence par <c>{media}</c>, mais la source choisie est un fichier image sans support.</summary>
    NoMedia,

    Missing,

    /// <summary>Le dossier existe, sans les paquets attendus.</summary>
    WithoutPackages,

    Ready,
}

/// <summary>Vérification d'un dossier source.</summary>
internal static class SourceFolder
{
    /// <param name="hasSource">Une source est choisie sur la page « Source ».</param>
    /// <param name="packages">Fichiers attendus à la racine du dossier (joker), ou null pour ne vérifier que son existence.</param>
    public static SourceFolderState Inspect(string? text, IntegrationPaths paths, bool hasSource, IPlanInputs inputs, string? packages)
    {
        var path = IntegrationPaths.Clean(text);
        if (path.Length == 0)
        {
            return SourceFolderState.Empty;
        }

        if (paths.Resolve(path) is not { } folder)
        {
            return hasSource ? SourceFolderState.NoMedia : SourceFolderState.MediaNotOpen;
        }

        return !inputs.DirectoryExists(folder) ? SourceFolderState.Missing
            : packages is not null && inputs.EnumerateFiles(folder, packages, recurse: false).Count == 0 ? SourceFolderState.WithoutPackages
            : SourceFolderState.Ready;
    }
}
