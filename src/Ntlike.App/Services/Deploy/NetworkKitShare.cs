using System.Globalization;
using System.Text;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Deploy;

/// <summary>Dossier de pilotes du partage, appliqué au modèle de même nom.</summary>
/// <param name="Name">Modèle (<c>SystemProductName</c>), ou <see cref="NetworkKitShare.CommonDrivers"/>.</param>
/// <param name="InfCount">Nombre de fichiers .inf, sous-dossiers compris.</param>
public sealed record NetworkKitDriverFolder(string Name, int InfCount);

/// <summary>Image ajoutée par l'administrateur au menu du kit (<c>Scripts\menu-local.txt</c>).</summary>
/// <param name="File">Image, relative au partage.</param>
/// <param name="AnswerFile">Fichier de réponses relatif au partage, ou vide.</param>
public sealed record NetworkKitMenuEntry(string Title, string File, int Index, string AnswerFile);

/// <summary>Contenu d'un partage du kit réseau que NTLike n'écrit pas lui-même : pilotes par modèle et images ajoutées au menu.</summary>
/// <remarks>Mêmes règles que <c>Scripts\deploy.cmd</c> : le menu est lu par <c>for /f</c>, un champ vide y décalerait les suivants.</remarks>
public sealed class NetworkKitShare(IFileSystem files, string root)
{
    /// <summary>Dossier ajouté à tous les postes.</summary>
    public const string CommonDrivers = "Common";

    private const string MenuHeader = "; titre|fichier du partage|index|fichier de reponses (facultatif)\r\n";

    public string Root { get; } = WinPath.TrimTrailingSeparator(root);

    public string DriversDirectory => WinPath.Combine(Root, "Drivers");

    public string MenuFile => WinPath.Combine(Root, "Scripts", "menu-local.txt");

    public IReadOnlyList<NetworkKitDriverFolder> ReadDrivers()
    {
        if (!files.DirectoryExists(DriversDirectory))
        {
            return [];
        }

        var prefix = DriversDirectory.Length + 1;
        return files.EnumerateFiles(DriversDirectory, "*.inf", recurse: true)
            .Select(f => WinPath.Normalize(f))
            .Where(f => f.Length > prefix && f.IndexOf(WinPath.Separator, prefix) > 0)
            .GroupBy(f => f[prefix..f.IndexOf(WinPath.Separator, prefix)], StringComparer.OrdinalIgnoreCase)
            .Select(g => new NetworkKitDriverFolder(g.Key, g.Count()))
            .OrderBy(d => d.Name.Equals(CommonDrivers, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Copie un dossier de pilotes extraits dans celui d'un modèle.</summary>
    public void AddDrivers(string model, string source)
    {
        var target = WinPath.Combine(DriversDirectory, model, WinPath.GetFileName(WinPath.TrimTrailingSeparator(source)));
        files.CreateDirectory(target);
        files.Copy(source, target, recurse: true, overwrite: true);
    }

    public void RemoveDrivers(string model) => files.Delete(WinPath.Combine(DriversDirectory, model), recurse: true);

    /// <summary>Nom utilisable comme dossier, sinon null.</summary>
    public static string? CleanModel(string? name)
    {
        var text = (name ?? string.Empty).Trim().TrimEnd('.');
        return text.Length == 0 || text.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0 || text.Any(char.IsControl) ? null : text;
    }

    public IReadOnlyList<NetworkKitMenuEntry> ReadMenu() => files.FileExists(MenuFile) ? ParseMenu(files.ReadAllText(MenuFile)) : [];

    /// <summary>Remplace les images du menu ; les lignes de commentaire de l'administrateur sont gardées.</summary>
    public void WriteMenu(IEnumerable<NetworkKitMenuEntry> entries)
    {
        var comments = files.FileExists(MenuFile) ? Lines(files.ReadAllText(MenuFile)).Where(l => l.StartsWith(';')).ToList() : [];
        var text = new StringBuilder(comments.Count == 0 ? MenuHeader : string.Concat(comments.Select(c => c + "\r\n")));
        foreach (var entry in entries)
        {
            text.Append(CleanTitle(entry.Title)).Append('|').Append(Clean(entry.File)).Append('|').Append(entry.Index.ToString(CultureInfo.InvariantCulture));
            if (Clean(entry.AnswerFile) is { Length: > 0 } answer)
            {
                text.Append('|').Append(answer);
            }

            text.Append("\r\n");
        }

        files.CreateDirectory(WinPath.GetDirectoryName(MenuFile)!);
        files.WriteAllText(MenuFile, text.ToString(), TextFileEncoding.Utf8);
    }

    internal static IReadOnlyList<NetworkKitMenuEntry> ParseMenu(string text) => Lines(text)
        .Where(l => !l.StartsWith(';'))
        .Select(l => l.Split('|', StringSplitOptions.RemoveEmptyEntries))
        .Where(p => p.Length > 0)
        .Select(p => new NetworkKitMenuEntry(
            p[0].Trim(),
            p.ElementAtOrDefault(1)?.Trim() ?? string.Empty,
            int.TryParse(p.ElementAtOrDefault(2), NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : 1,
            p.ElementAtOrDefault(3)?.Trim() ?? string.Empty))
        .ToList();

    private static string[] Lines(string text) => text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Titre affichable par la console de WinPE : sans accent ni caractère spécial de cmd.exe.</summary>
    internal static string CleanTitle(string title)
    {
        var plain = title.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            .Select(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '.' or '-' or '_' or '(' or ')' or '\'' ? c : ' ')
            .ToArray();
        var text = string.Join(' ', new string(plain).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return text.Length == 0 ? "Windows" : text;
    }

    private static string Clean(string path) => new string(path.Where(c => c is not ('|' or '"') && !char.IsControl(c)).ToArray()).Trim().TrimStart('\\');
}
