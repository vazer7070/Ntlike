using System.Globalization;
using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Install;

/// <summary>Contrôle la forme d'un kickstart : commandes connues de la version installée, sections fermées, commandes obligatoires.</summary>
internal static class KickstartValidator
{
    /// <summary>Commandes d'Anaconda depuis RHEL 7.</summary>
    private static readonly HashSet<string> Commands = new(
        ("auth authconfig authselect autopart autostep bootc bootloader btrfs cdrom clearpart cmdline device deviceprobe dmraid driverdisk eula fcoe firewall firstboot graphical group halt harddrive hmc ignoredisk install "
        + "iscsi iscsiname keyboard lang liveimg logging logvol mediacheck method module mount multipath network nfs nvdimm ostreecontainer ostreesetup part partition poweroff raid rdp realm reboot repo reqpart rescue rhsm "
        + "rootpw selinux services shutdown skipx snapshot sshkey sshpw stratisfs stratispool syspurpose text timesource timezone unsupported_hardware updates upgrade url user vnc volgroup xconfig zerombr zfcp zipl").Split(' '),
        StringComparer.Ordinal);

    private static readonly HashSet<string> Sections = new(StringComparer.Ordinal) { "%packages", "%pre", "%pre-install", "%post", "%onerror", "%traceback", "%addon", "%anaconda", "%certificate" };

    /// <summary>Commande retirée : première version de RHEL, puis de Fedora, qui la refuse.</summary>
    private static readonly Dictionary<string, (int RedHat, int Fedora)> Removed = new(StringComparer.Ordinal)
    {
        ["auth"] = (9, 35),
        ["authconfig"] = (9, 35),
        ["autostep"] = (9, 40),
        ["btrfs"] = (9, int.MaxValue),
        ["device"] = (9, 34),
        ["deviceprobe"] = (9, 34),
        ["dmraid"] = (9, 34),
        ["install"] = (9, 34),
        ["method"] = (9, 40),
        ["multipath"] = (9, 34),
        ["upgrade"] = (8, 30),
        ["vnc"] = (11, 45),
    };

    /// <summary>Commande récente : première version de RHEL, puis de Fedora, qui la connaît.</summary>
    private static readonly Dictionary<string, (int RedHat, int Fedora)> Added = new(StringComparer.Ordinal)
    {
        ["bootc"] = (10, 43),
        ["ostreecontainer"] = (9, 38),
        ["rdp"] = (10, 43),
        ["timesource"] = (9, 33),
    };

    public static IReadOnlyList<LinuxAnswerProblem> Validate(string text, LinuxImageInfo? image)
    {
        ArgumentNullException.ThrowIfNull(text);
        var problems = new List<LinuxAnswerProblem>();
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var (section, opened, count) = (string.Empty, 0, 0);
        for (var i = 0; i < lines.Length; i++)
        {
            var (number, line) = (i + 1, lines[i].Trim());
            if (section.Length > 0)
            {
                section = line == "%end" ? string.Empty : section;
                continue;
            }

            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            count++;
            var word = line.Split((char[]?)null, 2)[0];
            if (word is "%include" or "%ksappend")
            {
                continue;
            }

            if (word[0] == '%')
            {
                if (Sections.Contains(word))
                {
                    (section, opened) = (word, number);
                }
                else
                {
                    problems.Add(new LinuxAnswerProblem(number, word == "%end" ? "%end sans section ouverte." : $"Section inconnue : {word}."));
                }

                continue;
            }

            if (!Commands.Contains(word))
            {
                problems.Add(new LinuxAnswerProblem(number, $"Commande inconnue : {word}."));
            }
            else if (Version(image) is { } version)
            {
                if (Removed.TryGetValue(word, out var removed) && version.IsAtLeast(removed) && !(word == "btrfs" && image!.Distribution == "almalinux" && version.Number >= 10))
                {
                    problems.Add(new LinuxAnswerProblem(number, $"Commande retirée de cette version : {word}."));
                }
                else if (Added.TryGetValue(word, out var added) && !version.IsAtLeast(added))
                {
                    problems.Add(new LinuxAnswerProblem(number, $"Commande inconnue de cette version : {word}."));
                }
            }

            if (line.Count(c => c == '"') % 2 != 0 && !line.Contains("\\\"", StringComparison.Ordinal))
            {
                problems.Add(new LinuxAnswerProblem(number, "Guillemet non fermé."));
            }
        }

        if (section.Length > 0)
        {
            problems.Add(new LinuxAnswerProblem(opened, $"Section {section} sans %end."));
        }

        return count == 0 ? [new LinuxAnswerProblem(0, "Aucune réponse.")] : problems;
    }

    private static ProductVersion? Version(LinuxImageInfo? image) =>
        image?.Version is { } text && int.TryParse(text.Split('.')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? new ProductVersion(number, image.Distribution == "fedora") : null;

    private sealed record ProductVersion(int Number, bool IsFedora)
    {
        public bool IsAtLeast((int RedHat, int Fedora) first) => Number >= (IsFedora ? first.Fedora : first.RedHat);
    }
}
