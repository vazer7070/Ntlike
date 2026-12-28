using System.Globalization;
using System.Text;
using Ntlike.Core.Linux.Hosts;

namespace Ntlike.Core.Linux.Install;

/// <summary>Choix des disques sur le poste, pour les installeurs dont les réponses nomment un disque : texte bash placé avant le partitionnement.</summary>
internal static class LinuxDiskShell
{
    /// <summary>Fonctions, puis choix : les disques trouvés sont <c>$1</c>, <c>$2</c>…, dans l'ordre du preset.</summary>
    /// <param name="storage">Disques demandés.</param>
    /// <param name="erase">Les remplit de données aléatoires.</param>
    public static string Choose(LinuxStorage storage, bool erase)
    {
        var text = new StringBuilder(LinuxShell.Template("install/disks.sh")).Append('\n');
        foreach (var rule in storage.Disks)
        {
            var words = Words(rule);
            text.Append("ntl_disk_choose ").Append(words[0]).Append(string.Concat(words.Skip(1).Select(w => " " + LinuxShell.Quote(w)))).Append('\n');
        }

        text.Append("# shellcheck disable=SC2086\nset -- $NTL_DISKS\n");
        if (erase)
        {
            text.Append(CultureInfo.InvariantCulture, $"if [ $# = {storage.Disks.Count} ]; then ntl_disk_fill \"$@\"; fi\n");
        }

        return text.ToString();
    }

    /// <summary>Mot d'une règle pour <c>disks.sh</c> et <c>storage.py</c>, puis son motif s'il y en a un.</summary>
    public static IReadOnlyList<string> Words(LinuxDiskRule rule) => rule.Choice switch
    {
        LinuxDiskChoice.Path => ["path", rule.Pattern],
        LinuxDiskChoice.Name => ["name", rule.Pattern],
        _ => [LinuxDiskRule.Words.First(w => w.Choice == rule.Choice).Word],
    };
}
