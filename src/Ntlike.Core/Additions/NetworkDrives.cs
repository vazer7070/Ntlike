using System.Text.RegularExpressions;
using Ntlike.Core.Catalog;
using Ntlike.Core.Media;

namespace Ntlike.Core.Additions;

/// <summary>
/// Lecteurs réseau (<c>additions.networkDrives</c>) : une tâche planifiée les connecte dans chaque session, après son ouverture, donc
/// aussi pour les comptes créés plus tard et ceux du domaine, sans jamais la retarder.
/// </summary>
internal static partial class NetworkDrives
{
    public const string ScriptName = "Drives.ps1";

    /// <summary>Lettre en majuscule (<c>S</c>, <c>s:</c>), ou null.</summary>
    public static char? Letter(string? text)
    {
        var value = (text ?? string.Empty).Trim().TrimEnd('\\').TrimEnd(':');
        return value.Length == 1 && char.IsAsciiLetter(value[0]) ? char.ToUpperInvariant(value[0]) : null;
    }

    /// <summary>Dossier partagé (<c>\\serveur\partage</c>, <c>%LOGONSERVER%\partage</c>) ou adresse WebDAV.</summary>
    public static bool IsPath(string? text)
    {
        var value = text?.Trim() ?? string.Empty;
        return Share().IsMatch(value) || FromVariable().IsMatch(value) || (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0);
    }

    /// <summary>Serveur d'un dossier partagé ou d'une adresse WebDAV, ou null.</summary>
    public static string? Server(string? text)
    {
        var value = text?.Trim() ?? string.Empty;
        return Share().Match(value) is { Success: true } share
            ? share.Groups[1].Value
            : IsPath(value) && !FromVariable().IsMatch(value) ? new Uri(value).Host : null;
    }

    /// <summary>
    /// Script <c>Network\Drives.ps1</c> : lecteurs du preset, sans mot de passe, puis traitement, que le script lancé par la tâche confie à
    /// un processus sans fenêtre (<c>Templates/PostSetup/Window.ps1</c>).
    /// </summary>
    public static string Script(List<object?> drives, string template) => MediaScripts.ToCrLf(
        $"param([object[]]$Save, [switch]$NoWindow)\n$NtlDrives = {MediaScripts.Value(drives)}\n"
        + EmbeddedTemplates.ReadText("PostSetup/Window.ps1").TrimStart('\uFEFF').ReplaceLineEndings("\n") + "\n" + template.ReplaceLineEndings("\n").TrimEnd() + "\n");

    [GeneratedRegex(@"^\\\\([^\\/:*?""<>|]+)\\[^\\/:*?""<>|]+(\\[^\\/:*?""<>|]+)*\\?$", RegexOptions.CultureInvariant)]
    private static partial Regex Share();

    /// <summary>Chemin qui commence par une variable de l'utilisateur.</summary>
    [GeneratedRegex(@"^%[^\\/:*?""<>|%]+%(\\[^\\/:*?""<>|]+)*\\?$", RegexOptions.CultureInvariant)]
    private static partial Regex FromVariable();
}
