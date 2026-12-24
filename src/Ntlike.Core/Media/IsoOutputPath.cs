using System.Text;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Media;

/// <summary>Résultat de la résolution du chemin de l'ISO de sortie.</summary>
/// <param name="Path">Chemin Windows absolu de l'ISO, ou null si <paramref name="Error"/> est renseigné.</param>
/// <param name="Error">Raison (français) pour laquelle le chemin n'est pas utilisable, ou null.</param>
public sealed record IsoOutputResolution(string? Path, string? Error)
{
    public bool IsValid => Path is not null && Error is null;
}

/// <summary>
/// Chemin de l'ISO de sortie : <see cref="BuildRequest.IsoOutputPath"/>, sinon <c>Output.IsoPath</c> du preset, sinon
/// <c>{output}\&lt;nom du preset&gt;.iso</c>. Les jetons (<c>{output}</c>, <c>{workspace}</c>, <c>{preset}</c>…) sont
/// développés ; un chemin relatif est rapporté au dossier Output de l'espace de travail, un chemin terminé par « \ » désigne
/// un dossier (le nom par défaut y est ajouté) et l'extension <c>.iso</c> est ajoutée au nom qui ne l'a pas.
/// </summary>
public static class IsoOutputPath
{
    private static readonly char[] InvalidNameCharacters = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>Nom de fichier par défaut (<c>&lt;nom du preset nettoyé&gt;.iso</c>).</summary>
    public static string DefaultFileName(string? presetName) => SanitizeFileName(presetName) + ".iso";

    /// <summary>
    /// Nom de fichier Windows sûr : caractères interdits (<c>&lt;&gt;:"/\|?*</c>, contrôles) remplacés par « _ »,
    /// espaces multiples réduits, points et espaces de fin retirés, noms réservés (CON, NUL…) suffixés par « _ »,
    /// 100 caractères au plus ; « ntlike » si rien ne subsiste.
    /// </summary>
    public static string SanitizeFileName(string? name)
    {
        var builder = new StringBuilder();
        foreach (var c in (name ?? string.Empty).Trim())
        {
            var mapped = char.IsControl(c) || Array.IndexOf(InvalidNameCharacters, c) >= 0 ? '_' : char.IsWhiteSpace(c) ? ' ' : c;
            if (mapped == ' ' && builder.Length > 0 && builder[^1] == ' ')
            {
                continue;
            }

            builder.Append(mapped);
        }

        var result = builder.ToString().Trim().TrimEnd('.', ' ');
        if (result.Length > 100)
        {
            result = result[..100].TrimEnd('.', ' ');
        }

        if (result.Length == 0)
        {
            return "ntlike";
        }

        var stem = StemOf(result);
        return ReservedNames.Contains(stem) ? stem + "_" + result[stem.Length..] : result;
    }

    /// <summary>Résout le chemin de l'ISO de sortie pour le contexte de planification.</summary>
    public static IsoOutputResolution Resolve(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var defaultName = DefaultFileName(context.Preset.Name);
        var raw = FirstNonEmpty(context.Request.IsoOutputPath, context.Preset.Output.IsoPath);
        if (raw is null)
        {
            return new IsoOutputResolution(WinPath.Combine(context.Layout.OutputDirectory, defaultName), null);
        }

        string expanded;
        try
        {
            expanded = context.ExpandTokens(raw.Trim().Trim('"').Trim());
        }
        catch (InvalidOperationException)
        {
            return new IsoOutputResolution(null, $"le jeton {{mount}} n'est pas disponible pour l'ISO de sortie ({raw})");
        }

        if (string.IsNullOrWhiteSpace(expanded))
        {
            return new IsoOutputResolution(WinPath.Combine(context.Layout.OutputDirectory, defaultName), null);
        }

        var path = WinPath.Normalize(expanded.Trim());
        if (!WinPath.IsRooted(path))
        {
            path = WinPath.Combine(context.Layout.OutputDirectory, path);
        }

        if (path.EndsWith(WinPath.Separator))
        {
            path = WinPath.Combine(path, defaultName);
        }

        if (FindProblem(path) is { } problem)
        {
            return new IsoOutputResolution(null, $"{problem} ({path})");
        }

        return new IsoOutputResolution(WithExtension(path), null);
    }

    /// <summary>Ajoute <c>.iso</c> au nom qui n'a ni cette extension ni <c>.img</c> : « ubuntu-24.04 » n'a pas d'extension.</summary>
    internal static string WithExtension(string path) => WinPath.GetExtension(path).ToLowerInvariant() is ".iso" or ".img" ? path : path + ".iso";

    private static string? FindProblem(string path)
    {
        var name = WinPath.GetFileName(path);
        if (name.Length == 0)
        {
            return "nom de fichier manquant";
        }

        var body = WinPath.IsUnc(path) ? path[2..] : path.Length >= 2 && path[1] == ':' ? path[2..] : path;
        var invalid = body.FirstOrDefault(c => char.IsControl(c) || c is '<' or '>' or ':' or '"' or '|' or '?' or '*');
        if (invalid != default)
        {
            return $"caractère non autorisé « {invalid} » dans le chemin";
        }

        if (ReservedNames.Contains(StemOf(name)))
        {
            return $"« {name} » est un nom réservé de Windows";
        }

        if (name.EndsWith('.') || name.EndsWith(' '))
        {
            return "un nom de fichier ne peut pas se terminer par un point ou une espace";
        }

        return null;
    }

    /// <summary>Partie du nom avant le premier point (« CON » pour « CON.iso »).</summary>
    private static string StemOf(string name)
    {
        var dot = name.IndexOf('.');
        return dot >= 0 ? name[..dot] : name;
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
}
