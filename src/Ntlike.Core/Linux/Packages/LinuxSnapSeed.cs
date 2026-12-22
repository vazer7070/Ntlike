namespace Ntlike.Core.Linux.Packages;

/// <summary>Fichier <c>/var/lib/snapd/seed/seed.yaml</c> : snaps installés au premier démarrage.</summary>
internal static class LinuxSnapSeed
{
    /// <summary>Champs de chaque snap ; le fichier n'emploie que des listes simples « - name: x ».</summary>
    public static IEnumerable<IReadOnlyDictionary<string, string>> Read(string? text)
    {
        Dictionary<string, string>? current = null;
        foreach (var line in (text ?? string.Empty).Split('\n').Select(l => l.Trim()))
        {
            var field = line;
            if (line == "-" || line.StartsWith("- ", StringComparison.Ordinal))
            {
                if (current is { Count: > 0 })
                {
                    yield return current;
                }

                current = new Dictionary<string, string>(StringComparer.Ordinal);
                field = line[1..].TrimStart();
            }

            if (current is not null && !field.StartsWith('#') && field.IndexOf(':', StringComparison.Ordinal) is var colon and > 0)
            {
                current[field[..colon]] = field[(colon + 1)..].Trim().Trim('"', '\'');
            }
        }

        if (current is { Count: > 0 })
        {
            yield return current;
        }
    }
}
