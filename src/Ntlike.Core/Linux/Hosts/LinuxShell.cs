using System.Text;
using Ntlike.Core.Catalog;

namespace Ntlike.Core.Linux.Hosts;

/// <summary>Texte bash : littéraux, chemins de l'ordinateur et modèles de <c>Templates/Linux</c>.</summary>
public static class LinuxShell
{
    /// <summary>Littéral entre apostrophes ; aucune interprétation par bash.</summary>
    public static string Quote(string? value) => "'" + (value ?? string.Empty).Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    /// <summary>Nom de fichier ou de dossier sans effet dans un script : lettres et chiffres ASCII, « - », « . » et « _ », sans point au début.</summary>
    /// <param name="text">Texte quelconque ; ses autres caractères deviennent « - ».</param>
    /// <param name="length">Longueur maximale.</param>
    public static string Slug(string? text, int length = 60)
    {
        var slug = string.Concat((text ?? string.Empty).Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' ? c : '-')).Trim('-', '.');
        slug = slug.Length > length ? slug[..length].TrimEnd('-', '.') : slug;
        return slug.Length > 0 ? slug : "x";
    }

    /// <summary>
    /// Chemin de l'ordinateur (<c>D:\ISO\x.iso</c>, <c>\home\x</c>), traduit au moment de l'exécution : le même script sert dans une
    /// distribution WSL, sur une machine Linux et par SSH.
    /// </summary>
    public static string HostPath(string path) => $"\"$(ntl_path {Quote(path)})\"";

    /// <summary>Modèle de <c>Templates/Linux</c>, toujours en fins de ligne LF. <c>@@LOOPS@@</c> y tient la place de <c>loops.sh</c>.</summary>
    internal static string Template(string name) => Read(name).Replace("@@LOOPS@@", Read("loops.sh").TrimEnd(), StringComparison.Ordinal);

    private static string Read(string name) => EmbeddedTemplates.ReadText("Linux/" + name).ReplaceLineEndings("\n");

    /// <summary>Fonctions des étapes, le fichier <c>common.sh</c> : <c>common/00-base.sh</c>, puis un fichier par module, dans l'ordre des noms.</summary>
    internal static string Common() => Folder("common/");

    /// <summary>Fonctions de la machine qui construit, le fichier <c>host.sh</c> : les fichiers de <c>host/</c>, dans l'ordre des noms.</summary>
    internal static string Host() => Folder("host/");

    private static string Folder(string folder) => string.Join('\n', EmbeddedTemplates.ListFiles()
        .Where(name => name.StartsWith("Linux/" + folder, StringComparison.Ordinal))
        .Order(StringComparer.Ordinal)
        .Select(name => Template(name["Linux/".Length..])));

    /// <summary>Lignes « NOM=base64 » que lit <c>ntl_secrets</c>.</summary>
    internal static string Secrets(IReadOnlyDictionary<string, string> secrets) =>
        string.Concat(secrets.Select(s => $"{s.Key}={Convert.ToBase64String(Encoding.UTF8.GetBytes(s.Value))}\n"));
}
