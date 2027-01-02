using System.IO.Enumeration;

namespace Ntlike.Core.Utilities;

/// <summary>Parcours des dossiers de cet ordinateur sans suivre les liens (jonctions, liens symboliques).</summary>
/// <remarks>
/// L'attribut <see cref="FileAttributes.ReparsePoint"/> ne suffit pas à reconnaître un lien. Le portent aussi, sans en être un :
/// les éléments d'une image montée par DISM que personne n'a encore ouverts (étiquette <c>IO_REPARSE_TAG_WIM</c>), les fichiers à
/// la demande de OneDrive et les fichiers d'un volume dédupliqué de Windows Server.
/// </remarks>
public static class FileTree
{
    /// <summary>Attentes, en millisecondes, quand un autre programme (antivirus, indexation) tient un fichier un instant.</summary>
    private static readonly int[] RetryDelays = [50, 100, 200, 300, 350, 1000, 2000, 3000, 3000];

    /// <summary>Une seconde en tout : un petit fichier, ou un reste à effacer.</summary>
    private const int ShortWait = 5;

    /// <summary>
    /// Vrai pour un lien symbolique ou une jonction, même dont la cible est absente. Un point d'analyse illisible compte comme un
    /// lien : il ne doit pas être suivi. Faux pour un chemin absent.
    /// </summary>
    public static bool IsLink(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 && HasTarget(() => File.ResolveLinkTarget(path, returnFinalTarget: false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <inheritdoc cref="IsLink(string)"/>
    public static bool IsLink(FileSystemInfo entry) =>
        (entry.Attributes & FileAttributes.ReparsePoint) != 0 && HasTarget(() => entry.ResolveLinkTarget(returnFinalTarget: false));

    /// <summary>
    /// Dossiers que Windows tient à la racine de chaque volume ; le premier est réservé au système, et refusé même à un administrateur. La copie
    /// d'un disque entier les laisse.
    /// </summary>
    internal static bool IsVolumeFolder(string name) =>
        name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase) || name.Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase);

    /// <summary>Fichiers dont le nom correspond au motif, chemins complets triés ; les sous-dossiers illisibles sont ignorés.</summary>
    /// <param name="directory">Dossier existant.</param>
    /// <param name="pattern">Motif (<c>*</c>, <c>?</c>), insensible à la casse.</param>
    /// <param name="recurse">Parcourir aussi les sous-dossiers.</param>
    public static List<string> Files(string directory, string pattern, bool recurse)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = recurse,
            IgnoreInaccessible = true,
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false,
        };
        var entries = new FileSystemEnumerable<string>(directory, (ref FileSystemEntry entry) => entry.ToFullPath(), options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory && Wildcard.IsMatch(entry.FileName.ToString(), pattern),
            ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                (entry.Attributes & FileAttributes.ReparsePoint) == 0 || !IsLink(entry.ToFullPath()),
        };
        return entries.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Supprime un dossier, fichiers en lecture seule compris ; sans effet s'il est absent.</summary>
    public static void Delete(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (var file in Files(directory, "*", recurse: true).Select(f => new FileInfo(f)).Where(f => f.IsReadOnly))
        {
            file.IsReadOnly = false;
        }

        Retry(() => Directory.Delete(directory, recursive: true), () => Directory.Exists(directory), ShortWait);
    }

    /// <summary>Supprime un fichier qu'un autre programme peut lire à cet instant.</summary>
    public static void DeleteFile(string path) => Retry(() => File.Delete(path), () => File.Exists(path), ShortWait);

    /// <summary>
    /// Renomme un dossier. Windows le refuse tant qu'un fichier y est ouvert, ce que fait un antivirus juste après l'écriture : dix
    /// secondes d'attente en tout, car ce dossier peut avoir demandé une longue préparation.
    /// </summary>
    public static void Move(string source, string destination) =>
        Retry(() => Directory.Move(source, destination), () => Directory.Exists(source), RetryDelays.Length);

    /// <summary>Donne son nom à un fichier en remplaçant celui qui le porte.</summary>
    public static void Replace(string source, string destination) =>
        Retry(() => File.Move(source, destination, overwrite: true), () => File.Exists(source), ShortWait);

    private static void Retry(Action action, Func<bool> isStillThere, int attempts)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < attempts && isStillThere())
            {
                Thread.Sleep(RetryDelays[attempt]);
            }
        }
    }

    private static bool HasTarget(Func<FileSystemInfo?> resolve)
    {
        try
        {
            return resolve() is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }
}
