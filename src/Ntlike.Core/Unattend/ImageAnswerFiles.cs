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

    /// <summary>Clé dont la valeur <see cref="RegistryValue"/> désigne un fichier de réponses, lu avant tous les autres.</summary>
    public const string RegistryKey = @"HKLM\SYSTEM\Setup";

    public const string RegistryValue = "UnattendFile";

    /// <summary>Emplacements que Windows lit de lui-même, dans son ordre ; les deux derniers sont à la racine du disque système.</summary>
    /// <remarks>learn.microsoft.com, « Windows Setup Automation Overview », « Implicit Answer File Search Order ».</remarks>
    public static IReadOnlyList<string> Locations { get; } =
    [
        FirstFolder + @"\unattend.xml",
        FirstFolder + @"\autounattend.xml",
        ImagePaths.PantherUnattend,
        ImagePaths.SysprepDirectory + @"\unattend.xml",
        "unattend.xml",
        "autounattend.xml",
    ];

    /// <summary>Fichiers présents dans une image, relatifs à sa racine ; leur contenu n'est pas lu.</summary>
    /// <param name="exists">Dit si un chemin relatif à la racine de l'image est un fichier.</param>
    public static IReadOnlyList<string> Find(Func<string, bool> exists)
    {
        ArgumentNullException.ThrowIfNull(exists);
        return [.. Locations.Where(exists)];
    }
}
