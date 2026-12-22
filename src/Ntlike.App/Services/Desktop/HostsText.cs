using System.Net;
using Ntlike.Core.Presets;

namespace Ntlike.App.Services.Desktop;

/// <summary>Lecture d'un fichier <c>hosts</c> ou de lignes collées.</summary>
public static class HostsText
{
    private static readonly char[] Separators = [' ', '\t', ',', ';', '\r', '\n'];

    /// <summary>Lignes « adresse nom [nom…] » ; les commentaires et les autres lignes sont ignorés.</summary>
    public static IReadOnlyList<HostsEntry> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Split('\n')
            .Select(line => SplitNames(line.Split('#')[0]))
            .Where(parts => parts.Count > 1 && IPAddress.TryParse(parts[0], out _))
            .Select(parts => new HostsEntry { Address = parts[0], Names = parts.Skip(1).ToList() })
            .ToList();
    }

    /// <summary>Noms séparés par des espaces, des virgules ou des points-virgules.</summary>
    public static IReadOnlyList<string> SplitNames(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
    }
}
