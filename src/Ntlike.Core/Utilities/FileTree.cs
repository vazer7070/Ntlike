using System.IO.Enumeration;

namespace Ntlike.Core.Utilities;

/// <summary>Parcours des dossiers de cet ordinateur sans suivre les liens (jonctions, liens symboliques).</summary>
/// <remarks>
/// L'attribut <see cref="FileAttributes.ReparsePoint"/> ne suffit pas à reconnaître un lien. Le portent aussi, sans en être un :
/// les éléments d'une image montée par DISM que personne n'a encore ouverts (étiquette <c>IO_REPARSE_TAG_WIM</c>), les fichiers à
/// la demande de OneDrive et les fichiers d'un volume dédupliqué de Windows Server.
/// </remarks>
internal static class FileTree
{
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

        Directory.Delete(directory, recursive: true);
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
