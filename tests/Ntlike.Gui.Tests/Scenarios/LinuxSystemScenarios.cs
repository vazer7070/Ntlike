using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Linux;
using Ntlike.Core.Linux.Settings;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Tests.Shared;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Pages « Système », « Réglages » et « Services » d'une image Linux : remplies, sans image, avec des erreurs.</summary>
internal sealed class LinuxSystemScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(LinuxSystemViewModel), typeof(LinuxSettingsViewModel), typeof(LinuxServicesViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("linux-systeme", static (host, _) =>
        {
            Open(host, Filled(), withImage: true);
            var page = host.Get<LinuxSettingsViewModel>();
            LinuxFilesScenarios.Wait(page.OnActivatedAsync());

            // Un réglage que « Copier dans Valeurs » accepte.
            page.SelectedRow = page.Rows.First(r => r.Entry is { } setting && LinuxSettingPreview.TryExpand(setting, null, [], out var values) && values.Values.Count > 0);
        }),
        new("linux-navigateurs", static (host, _) =>
        {
            Open(host, Filled(), withImage: true);
            var page = host.Get<LinuxSettingsViewModel>();
            LinuxFilesScenarios.Wait(page.OnActivatedAsync());
            page.SearchText = "chrome edge";
            page.SelectedRow = page.Rows.First(r => r.Id == "browsers.search-engine");
        }) { Pages = [typeof(LinuxSettingsViewModel)] },
        new("linux-systeme-sans-image", static (host, _) => Open(host, Filled(), withImage: false)),
        new("linux-systeme-erreurs", static (host, _) => Open(host, Wrong(), withImage: true)),
    ];

    private static void Open(TestHost host, Preset preset, bool withImage)
    {
        FavoritesScenarios.Star(host, "linux-settings", "browsers.search-engine");
        FavoritesScenarios.Star(host, "linux-services", "ssh.service", "cron.service");
        host.Session.LoadPreset(preset, @"C:\Presets\postes.ntlike.json");
        if (withImage)
        {
            host.Session.LinuxImage = LinuxSamples.UbuntuServer();
            host.Session.SourcePath = @"D:\ISO\ubuntu-26.04.1-live-server-amd64.iso";
        }
    }

    private static Preset Filled()
    {
        var preset = new Preset { Name = "Postes", System = PresetSystem.Linux };
        var identity = preset.Linux.Identity;
        identity.HostName = "pc-{SERIAL:8}";
        identity.Language = "fr_FR.UTF-8";
        identity.Locales.Add("en_US.UTF-8");
        identity.KeyboardLayout = "fr";
        identity.KeyboardVariant = "oss";
        identity.TimeZone = "Europe/Paris";
        identity.TimeServers.AddRange(["ntp1.contoso.com", "ntp2.contoso.com"]);
        identity.Accounts.AddRange(
        [
            new()
            {
                Name = "technicien", FullName = "Technicien Contoso", Password = SecretValue.PromptAtBuild(), Administrator = true, ChangePassword = true, Picture = @"{preset}\images\technicien.png",
                Groups = ["docker", "lpadmin"], SshKeys = ["ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIHk0dGVzdGNsZWVkZXRlc3RudGxpa2UwMDAwMDAwMDAw technicien@contoso"],
            },
            new() { Name = "sauvegarde", System = true, Home = "/var/lib/sauvegarde", Shell = "/usr/sbin/nologin" },
        ]);
        identity.Groups.Add(new() { Name = "support", Gid = 2000, Members = ["technicien"] });
        identity.RemoveAccounts.AddRange(["games", "ubuntu"]);
        identity.RemoveGroups.Add("lxd");
        identity.LockRoot = true;
        identity.SudoRules.Add("%support ALL=(ALL) NOPASSWD: /usr/bin/apt");

        var settings = preset.Linux.Settings;
        settings.Apply.AddRange(["security.password-length=12", "privacy.clean-old-files=15", "update.kernels-kept", "ancien.reglage", "browsers.homepage=https://intranet.contoso.com/", "browsers.search-engine", "browsers.no-first-run"]);
        settings.Sysctl.AddRange([new() { Name = "net.ipv4.ip_forward", Value = "0" }, new() { Name = "vm.swappiness", Value = "10" }]);
        settings.Values.AddRange(
        [
            new() { File = "/etc/systemd/logind.conf", Section = "Login", Key = "KillUserProcesses", Value = "yes" },
            new() { File = "/etc/ssh/sshd_config", Key = "X11Forwarding", Separator = " " },
        ]);
        settings.Environment.Add(new() { Name = "EDITOR", Value = "vim" });
        settings.Limits.Add(new() { Domain = "@support", Item = "nofile", Value = "65536" });
        settings.TemporaryFiles.Add("d /srv/echange 1777 root root 7d");

        var services = preset.Linux.Services;
        services.Disable.AddRange(["cups", "systemd-timesyncd"]);
        services.Mask.Add("networkd-*");
        services.DefaultTarget = "multi-user.target";
        services.Add.Add(new() { Name = "inventaire.service", Content = "[Unit]\nDescription=Agent d'inventaire\n\n[Service]\nExecStart=/opt/inventaire/agent\nRestart=on-failure\n\n[Install]\nWantedBy=multi-user.target\n" });
        services.Override.Add(new() { Name = "cron.service", Content = "[Service]\nNice=10\nIOSchedulingClass=idle\n" });
        services.Tasks.AddRange(
        [
            new() { Name = "sauvegarde", Schedule = "Mon..Fri *-*-* 07:00", Command = "rsync -a /home/ sauvegarde.contoso.com::postes/$(hostname)/", User = "sauvegarde" },
            new() { Name = "nettoyage", Schedule = "0 3 * * 1", Command = "find /srv/echange -mtime +30 -delete", Enabled = false },
        ]);
        return preset;
    }

    private static Preset Wrong()
    {
        var preset = new Preset { Name = "Postes", System = PresetSystem.Linux };
        var identity = preset.Linux.Identity;
        identity.HostName = "poste_de_travail";
        identity.Language = "français";
        identity.TimeZone = "Paris";
        identity.KeyboardLayout = "FR!";
        identity.Accounts.AddRange([new() { Name = "Jean Dupont" }, new() { Name = "admin", Uid = 0, SshKeys = ["clé"] }, new() { Name = "admin" }]);
        identity.Groups.Add(new() { Name = "", Members = ["jean"] });
        identity.SudoRules.Add("support tout");
        var settings = preset.Linux.Settings;
        settings.Apply.AddRange(["security.password-length=beaucoup", "inconnu"]);
        settings.Sysctl.Add(new() { Name = "net ipv4", Value = "" });
        settings.Values.Add(new() { File = "logind.conf", Key = "" });
        settings.Limits.Add(new() { Domain = "*", Item = "fichiers", Value = "tous" });
        settings.TemporaryFiles.Add("srv/echange");
        var services = preset.Linux.Services;
        services.Disable.AddRange(["dbus", "service interdit", "systemd-*"]);
        services.DefaultTarget = "bureau";
        services.Add.Add(new() { Name = "agent", Content = "ExecStart=/opt/agent" });
        services.Tasks.Add(new() { Name = "ma tâche", Schedule = "demain", Command = "" });
        return preset;
    }
}
