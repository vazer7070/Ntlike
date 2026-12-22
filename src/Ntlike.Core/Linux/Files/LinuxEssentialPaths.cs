namespace Ntlike.Core.Linux.Files;

/// <summary>Éléments sans lesquels un système Linux ne démarre pas, n'ouvre plus de session ou ne se met plus à jour : leur retrait avertit.</summary>
public static class LinuxEssentialPaths
{
    public static IReadOnlyList<string> All { get; } =
    [
        "/bin", "/boot", "/dev", "/etc", "/lib", "/lib64", "/proc", "/root", "/run", "/sbin", "/sys", "/usr", "/var",
        "/bin/sh", "/bin/bash", "/sbin/init",
        "/etc/passwd", "/etc/shadow", "/etc/group", "/etc/pam.d", "/etc/nsswitch.conf", "/etc/os-release", "/etc/systemd",
        "/usr/bin", "/usr/sbin", "/usr/lib", "/usr/lib64", "/usr/lib/modules", "/usr/lib/systemd", "/usr/lib/x86_64-linux-gnu", "/usr/lib/aarch64-linux-gnu",
        "/usr/lib/os-release", "/usr/lib/sysimage", "/usr/share",
        "/usr/bin/bash", "/usr/bin/sh", "/usr/bin/env", "/usr/bin/login", "/usr/bin/mount", "/usr/bin/systemctl", "/usr/bin/dpkg", "/usr/bin/apt-get", "/usr/bin/rpm", "/usr/sbin/init",
        "/var/lib", "/var/lib/dpkg", "/var/lib/rpm", "/var/lib/pacman", "/var/log",
    ];

    /// <summary>Premier élément essentiel que la ligne retire et qu'aucune ligne suivante ne garde, ou null.</summary>
    /// <param name="lines">Liste entière des retraits.</param>
    /// <param name="line">Position de la ligne.</param>
    public static string? Hit(IReadOnlyList<string> lines, int line)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (LinuxPathRules.IsKeep(lines[line]))
        {
            return null;
        }

        var rules = new LinuxPathRules(lines);
        var own = new LinuxPathRules([lines[line]]);
        return All.FirstOrDefault(p => own.Evaluate(p).State == LinuxPathState.Removed && rules.Evaluate(p).State == LinuxPathState.Removed);
    }

    /// <summary>L'élément est essentiel, ou contient un élément essentiel.</summary>
    public static bool Contains(string path) => All.Any(p => p == path || p.StartsWith(path + "/", StringComparison.Ordinal));
}
