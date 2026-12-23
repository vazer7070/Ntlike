namespace Ntlike.Tests.Shared;

/// <summary>Systèmes racine d'exemple, remplis comme ceux des images officielles.</summary>
internal static class LinuxRootSamples
{
    /// <summary>Unités systemd d'un Ubuntu : activées, désactivées, bloquées, démarrées par d'autres, des sessions.</summary>
    public static FakeLinuxRoot Services(FakeLinuxRoot? root = null)
    {
        const string units = "/usr/lib/systemd/system/";
        return (root ?? new FakeLinuxRoot())
            .File(units + "cups.service", Unit("CUPS Scheduler", "Also=cups.socket cups.path\nWantedBy=printer.target multi-user.target"))
            .File(units + "cups.socket", Unit("CUPS Scheduler", "WantedBy=sockets.target", "[Socket]\nListenStream=/run/cups/cups.sock"))
            .File(units + "cups.path", Unit("CUPS Scheduler", "WantedBy=multi-user.target", "[Path]\nPathExists=/var/cache/cups/org.cups.cupsd"))
            .File(units + "cron.service", Unit("Regular background program processing daemon", "WantedBy=multi-user.target"))
            .File(units + "apport.service", Unit("automatic crash report generation", "WantedBy=multi-user.target"))
            .File(units + "networkd-dispatcher.service", Unit("Dispatcher daemon for systemd-networkd", "WantedBy=multi-user.target"))
            .File(units + "getty@.service", Unit("Getty on %I", "WantedBy=getty.target\nDefaultInstance=tty1"))
            .File(units + "systemd-timesyncd.service", Unit("Network Time Synchronization", "Alias=dbus-org.freedesktop.timesync1.service\nWantedBy=sysinit.target"))
            .File(units + "systemd-tmpfiles-clean.service", Unit("Cleanup of Temporary Directories", null))
            .File(units + "systemd-tmpfiles-clean.timer", Unit("Daily Cleanup of Temporary Directories", null, "[Timer]\nOnUnitActiveSec=1d"))
            .Link(units + "timers.target.wants/systemd-tmpfiles-clean.timer", "../systemd-tmpfiles-clean.timer")
            .Link(units + "default.target", "graphical.target")
            .File("/usr/lib/systemd/user/pipewire.service", Unit("PipeWire Multimedia Service", "Also=pipewire.socket\nWantedBy=default.target"))
            .File("/usr/lib/systemd/user/pipewire.socket", Unit("PipeWire Multimedia System Sockets", "WantedBy=sockets.target", "[Socket]\nListenStream=%t/pipewire-0"))
            .Link("/etc/systemd/user/sockets.target.wants/pipewire.socket", "/usr/lib/systemd/user/pipewire.socket")
            .Link("/etc/systemd/system/multi-user.target.wants/cron.service", "/usr/lib/systemd/system/cron.service")
            .Link("/etc/systemd/system/multi-user.target.wants/cups.path", "/usr/lib/systemd/system/cups.path")
            .Link("/etc/systemd/system/sockets.target.wants/cups.socket", "/usr/lib/systemd/system/cups.socket")
            .Link("/etc/systemd/system/getty.target.wants/getty@tty1.service", "/usr/lib/systemd/system/getty@.service")
            .Link("/etc/systemd/system/sysinit.target.wants/systemd-timesyncd.service", "/usr/lib/systemd/system/systemd-timesyncd.service")
            .Link("/etc/systemd/system/dbus-org.freedesktop.timesync1.service", "/usr/lib/systemd/system/systemd-timesyncd.service")
            .Link("/etc/systemd/system/apport.service", "/dev/null")
            .File("/etc/systemd/system/cups.service.d/override.conf", "[Service]\nNice=5\n")
            .File("/usr/share/dbus-1/system-services/org.freedesktop.timesync1.service", "[D-BUS Service]\nName=org.freedesktop.timesync1\nExec=/bin/false\nSystemdService=dbus-org.freedesktop.timesync1.service\n")
            .File("/var/lib/dpkg/info/cups-daemon.list", "/.\n/usr/lib/systemd/system/cups.path\n/usr/lib/systemd/system/cups.service\n/usr/lib/systemd/system/cups.socket\n")
            .File("/var/lib/dpkg/info/cron.list", "/.\n/lib/systemd/system/cron.service\n");
    }

    private static string Unit(string description, string? install, string body = "[Service]\nExecStart=/bin/true") =>
        $"[Unit]\nDescription={description}\n\n{body}\n" + (install is null ? string.Empty : $"\n[Install]\n{install}\n");
}
