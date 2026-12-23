using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Scripts;

namespace Ntlike.Core.Linux.Kernel;

/// <summary>Noyaux d'un système Linux, lus sans l'exécuter.</summary>
/// <param name="Versions">Versions installées (<c>6.17.0-8-generic</c>), la plus récente en premier.</param>
/// <param name="Modules">Noms des modules de tous les noyaux, triés.</param>
/// <param name="Parameters">Paramètres du démarrage écrits par la distribution, dans l'ordre.</param>
public sealed record LinuxKernelInventory(IReadOnlyList<string> Versions, IReadOnlyList<string> Modules, IReadOnlyList<string> Parameters)
{
    private const string ModulesFolder = "/usr/lib/modules";

    public static LinuxKernelInventory Read(ILinuxRoot root, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(root);
        var versions = root.List(ModulesFolder).Where(e => e.Type == LinuxEntryType.Directory).Select(e => e.Name).OrderDescending(NumericOrder).ToList();
        var modules = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var version in versions)
        {
            foreach (var file in new[] { "modules.dep", "modules.builtin" })
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var line in (root.ReadText($"{ModulesFolder}/{version}/{file}") ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var path = line.Split(':')[0];
                    var name = path[(path.LastIndexOf('/') + 1)..];
                    if (name.IndexOf(".ko", StringComparison.Ordinal) is var end and > 0)
                    {
                        // « modprobe » ne distingue pas « snd-hda-intel » de « snd_hda_intel » ; le noyau n'affiche que le second.
                        modules.Add(name[..end].Replace('-', '_'));
                    }
                }
            }
        }

        return new LinuxKernelInventory(versions, [.. modules], ReadParameters(root));
    }

    private static readonly StringComparer NumericOrder = StringComparer.Create(System.Globalization.CultureInfo.InvariantCulture, System.Globalization.CompareOptions.NumericOrdering);

    private static List<string> ReadParameters(ILinuxRoot root)
    {
        var lines = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in root.List("/etc/default/grub.d").Where(e => e.Name.EndsWith(".cfg", StringComparison.Ordinal)).Select(e => "/etc/default/grub.d/" + e.Name).Prepend("/etc/default/grub"))
        {
            foreach (var line in (root.ReadText(file) ?? string.Empty).Split('\n'))
            {
                var text = line.Trim();
                foreach (var name in new[] { "GRUB_CMDLINE_LINUX", "GRUB_CMDLINE_LINUX_DEFAULT" }.Where(n => text.StartsWith(n + "=", StringComparison.Ordinal)))
                {
                    lines[name] = text[(name.Length + 1)..].Trim('"', '\'');
                }
            }
        }

        return lines.Values.Append(root.ReadText("/etc/kernel/cmdline") ?? string.Empty)
            .SelectMany(l => LinuxArguments.Split(l) ?? [])
            // Propres à chaque disque ou à d'autres variables : ils ne se retirent pas d'ici.
            .Where(p => !p.Contains('$', StringComparison.Ordinal) && !p.StartsWith("root=", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }
}
