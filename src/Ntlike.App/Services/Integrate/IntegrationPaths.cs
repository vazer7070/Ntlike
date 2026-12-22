using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Integrate;

/// <summary>
/// Remplacement des jetons d'un chemin du preset par leur valeur actuelle, pour examiner les fichiers de l'ordinateur
/// depuis l'interface. Mêmes règles que la construction du plan, sauf <c>{media}</c> : le support ouvert dans l'interface
/// (et non sa future copie dans l'espace de travail).
/// </summary>
/// <param name="MediaRoot">Racine du support ouvert, ou null.</param>
/// <param name="PresetDirectory">Dossier du fichier preset, ou null s'il n'a jamais été enregistré.</param>
/// <param name="WorkspaceRoot">Racine de l'espace de travail.</param>
public sealed record IntegrationPaths(string? MediaRoot, string? PresetDirectory, string WorkspaceRoot)
{
    private const string DefaultWorkspace = @"C:\NTLike";

    /// <summary>Valeurs actuelles des jetons.</summary>
    public static IntegrationPaths FromSession(ProjectSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new IntegrationPaths(
            string.IsNullOrWhiteSpace(session.MediaRoot) ? null : session.MediaRoot,
            string.IsNullOrWhiteSpace(session.PresetPath) ? null : WinPath.GetDirectoryName(session.PresetPath),
            string.IsNullOrWhiteSpace(session.Settings.WorkspaceRoot) ? DefaultWorkspace : session.Settings.WorkspaceRoot);
    }

    /// <summary>
    /// Chemin Windows complet, ou null si le chemin est vide ou contient un jeton sans valeur pour l'instant
    /// (<c>{media}</c> sans support, <c>{mount}</c>).
    /// </summary>
    public string? Resolve(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var value = path.Trim();
        if (UsesMedia(value))
        {
            if (MediaRoot is null)
            {
                return null;
            }

            value = value.Replace("{media}", MediaRoot, StringComparison.OrdinalIgnoreCase);
        }

        if (value.Contains("{mount}", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        value = WinPath.Normalize(value
            .Replace("{temp}", WinPath.Combine(WorkspaceRoot, "Temp"), StringComparison.OrdinalIgnoreCase)
            .Replace("{output}", WinPath.Combine(WorkspaceRoot, "Output"), StringComparison.OrdinalIgnoreCase)
            .Replace("{workspace}", WorkspaceRoot, StringComparison.OrdinalIgnoreCase)
            .Replace("{preset}", PresetDirectory ?? WorkspaceRoot, StringComparison.OrdinalIgnoreCase));
        if (!WinPath.IsRooted(value))
        {
            value = WinPath.Combine(PresetDirectory ?? WorkspaceRoot, value);
        }

        return WinPath.TrimTrailingSeparator(value);
    }

    /// <summary>Vrai si le chemin désigne un élément du support (<c>{media}</c>).</summary>
    public static bool UsesMedia(string? path) => path?.Contains("{media}", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// Nettoie un chemin saisi ou collé : espaces superflus et guillemets de « Copier en tant que chemin d'accès » retirés.
    /// </summary>
    public static string Clean(string? path)
    {
        var value = (path ?? string.Empty).Trim();
        return value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value[1..^1].Trim() : value;
    }

    /// <summary>
    /// Écrit un chemin choisi dans une boîte de dialogue : sous le dossier du preset, il commence par <c>{preset}</c> pour
    /// que le preset reste utilisable après la copie du dossier entier sur un autre ordinateur.
    /// </summary>
    public string MakePortable(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var cleaned = Clean(path);
        if (PresetDirectory is null || !WinPath.IsRooted(cleaned) || !WinPath.IsUnder(cleaned, PresetDirectory))
        {
            return cleaned;
        }

        var root = WinPath.TrimTrailingSeparator(WinPath.Normalize(PresetDirectory));
        var normalized = WinPath.TrimTrailingSeparator(WinPath.Normalize(cleaned));

        // La racine d'un lecteur contient tous ses fichiers : « {preset} » n'aurait alors aucun intérêt.
        return root.Length <= 3 || normalized.Length <= root.Length ? cleaned : "{preset}" + normalized[root.Length..];
    }
}
