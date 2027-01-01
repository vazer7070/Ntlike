using System.Text.RegularExpressions;

namespace Ntlike.Core.Inventory;

/// <summary>
/// Composant d'interface de Windows 11 au nom codé, <c>MicrosoftWindows.54792954.Filons_…</c> : le nombre change d'une version à
/// l'autre, le mot non. Ce qu'il fait n'est pas documenté : seules les applications de son manifeste sont montrées.
/// </summary>
/// <param name="Name">Mot qui désigne la famille : Filons, Voiess, Speion…</param>
/// <param name="Pattern">Motif qui la désigne quel que soit le nombre.</param>
public sealed partial record ShellPart(string Name, string Pattern)
{
    /// <summary>Nom affiché.</summary>
    public string Title => $"Composant d'interface ({Name})";

    /// <summary>Famille d'un dossier, d'une identité ou d'un nom complet, ou null.</summary>
    public static ShellPart? Find(string? name) =>
        name is not null && Code().Match(name.Trim()) is { Success: true } match
            ? new ShellPart(match.Groups["name"].Value, $"MicrosoftWindows.{(match.Groups["number"].Success ? "*." : string.Empty)}{match.Groups["name"].Value}_*")
            : null;

    // Les cinq mots connus existent aussi sans nombre (docs/dev/research/catalogs.md).
    [GeneratedRegex(@"^MicrosoftWindows\.(?:(?<number>\d+)\.(?<name>[A-Za-z]+)|(?<name>Voiess|Speion|Livtop|InpApp|Filons))(?:_|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Code();
}
