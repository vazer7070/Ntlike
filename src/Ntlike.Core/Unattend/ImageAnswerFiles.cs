using Ntlike.Core.Planning;

namespace Ntlike.Core.Unattend;

/// <summary>
/// Fichiers de réponses déjà dans une image. Une image capturée garde celui de son installation : il peut renommer le poste,
/// rouvrir une session ou porter un mot de passe.
/// </summary>
public static class ImageAnswerFiles
{
    /// <summary>Dossier que le programme d'installation lit avant <see cref="ImagePaths.PantherUnattend"/>.</summary>
    public const string FirstFolder = ImagePaths.Panther + @"\Unattend";

    /// <summary>Emplacements que Windows lit de lui-même, dans son ordre.</summary>
    public static IReadOnlyList<string> Locations { get; } =
    [
        FirstFolder + @"\unattend.xml",
        FirstFolder + @"\autounattend.xml",
        ImagePaths.PantherUnattend,
        ImagePaths.SysprepDirectory + @"\unattend.xml",
    ];

    /// <summary>Fichiers présents dans une image, relatifs à sa racine ; leur contenu n'est pas lu.</summary>
    /// <param name="exists">Dit si un chemin relatif à la racine de l'image est un fichier.</param>
    public static IReadOnlyList<string> Find(Func<string, bool> exists)
    {
        ArgumentNullException.ThrowIfNull(exists);
        return [.. Locations.Where(exists)];
    }
}
