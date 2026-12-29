using System.Globalization;
using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Trials;

/// <summary>
/// Preuve qu'un Linux essayé a démarré : ce que lui seul écrit en démarrant. Un écran figé sur GRUB, un micrologiciel sans rien à lancer
/// ou un noyau arrêté laissent le disque tel qu'il était.
/// </summary>
internal static class TrialLinuxStart
{
    /// <summary>Un installeur peut aussi les écrire dans le système qu'il pose : seul leur changement est une preuve.</summary>
    private static readonly string[] Weak = ["/var/lib/systemd/random-seed", "/var/lib/systemd/timesync"];

    /// <summary>Fichiers et dossiers qu'un démarrage écrit : journal, dates des minuteries, heure, graine aléatoire.</summary>
    private static readonly string[] Places =
    [
        "/var/log/journal", "/var/log/syslog", "/var/log/messages", "/var/log/kern.log", "/var/log/boot.log", "/var/log/dmesg", "/var/log/wtmp", "/var/log/ntlike/results.json",
        "/var/lib/systemd/timers", .. Weak,
    ];

    /// <summary>État de ces fichiers : taille et date.</summary>
    public static IReadOnlyDictionary<string, string> Traces(ILinuxRoot root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var traces = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var place in Places)
        {
            if (root.Find(place) is { Type: LinuxEntryType.Directory })
            {
                foreach (var (path, entry) in root.Walk(place))
                {
                    Add(path, entry);
                }
            }
            else if (root.Find(place) is { } file)
            {
                Add(place, file);
            }
        }

        return traces;

        void Add(string path, LinuxEntry entry)
        {
            if (entry is { Type: LinuxEntryType.File, Size: > 0 } || (entry.Type == LinuxEntryType.File && path.StartsWith("/var/lib/systemd/", StringComparison.Ordinal)))
            {
                traces[path] = string.Create(CultureInfo.InvariantCulture, $"{entry.Size} {entry.Modified.UtcTicks}");
            }
        }
    }

    /// <summary>Le système a démarré depuis que ces traces ont été relevées.</summary>
    /// <param name="after">Traces du disque après l'essai.</param>
    /// <param name="before">Traces de l'image d'origine ; null si le système vient d'être installé.</param>
    public static bool HasStarted(IReadOnlyDictionary<string, string> after, IReadOnlyDictionary<string, string>? before) =>
        before is null ? after.Keys.Any(k => !Weak.Any(w => k.StartsWith(w, StringComparison.Ordinal))) : after.Any(t => !before.TryGetValue(t.Key, out var state) || state != t.Value);
}
