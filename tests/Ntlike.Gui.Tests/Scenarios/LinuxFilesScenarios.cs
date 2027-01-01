using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Tests.Shared;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Page « Fichiers » d'une image Linux : explorateur ouvert, listes remplies, recherche.</summary>
internal sealed class LinuxFilesScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(LinuxFilesViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("linux-fichiers", static (host, _) =>
        {
            Open(host, CreatePreset());
            var page = host.Get<LinuxFilesViewModel>();
            Wait(page.Explorer.OpenAsync());
            foreach (var path in new[] { "/etc", "/etc/ssh", "/usr", "/usr/share", "/usr/share/doc", "/opt" })
            {
                page.Explorer.Rows.First(r => r.Path == path).IsExpanded = true;
                WpfHost.PumpWhile(() => page.Explorer.IsBusy, TimeSpan.FromSeconds(10));
            }

            page.Explorer.Current = page.Explorer.Rows.First(r => r.Path == "/etc/ssh/ssh_config");
            foreach (var (list, index) in new[] { (page.Texts, 0), (page.Copies, 1), (page.Edits, 0), (page.Links, 1), (page.Permissions, 0) })
            {
                list.Selected = list.Rows[index];
            }
        }),
        new("linux-fichiers-recherche", static (host, _) =>
        {
            Open(host, CreatePreset());

            // Deux systèmes : celui des fichiers montrés se choisit.
            host.Session.LinuxImage = LinuxSystemSample.TwoSystems;
            var explorer = host.Get<LinuxFilesViewModel>().Explorer;
            Wait(explorer.OpenAsync());
            explorer.Query = "*.desktop";
            Wait(explorer.GoCommand.ExecuteAsync(null));
        }),
    ];

    /// <summary>Ouvre l'image d'exemple avec un preset.</summary>
    internal static void Open(TestHost host, Preset preset)
    {
        if (host.Get<ILinuxRootReader>() is FakeLinuxRootReader reader)
        {
            reader.Root = _ => LinuxSystemSample.Create();
        }

        host.Session.LoadPreset(preset, @"C:\Presets\postes.ntlike.json");
        host.Session.SourcePath = @"D:\ISO\ubuntu-26.04-desktop-amd64.iso";
        host.Session.LinuxImage = LinuxSystemSample.Image;
    }

    /// <summary>Fait tourner la boucle de messages jusqu'à la fin d'une lecture.</summary>
    internal static void Wait(Task task) => WpfHost.PumpWhile(() => !task.IsCompleted, TimeSpan.FromSeconds(10));

    private static Preset CreatePreset()
    {
        var preset = LinuxSystemSample.Preset();
        var files = preset.Linux.Files;
        files.Remove.AddRange(["/usr/share/doc", "!/usr/share/doc/bash/copyright", "/etc/motd", "/home/*/", "sans-barre"]);
        files.Write.AddRange(
        [
            new() { Path = "/etc/ssh/sshd_config.d/10-entreprise.conf", Content = "PermitRootLogin no\nPasswordAuthentication no\n", Mode = "0600" },
            new() { Path = "/etc/profile", Content = "umask 027\n", Append = true },
        ]);
        files.Copy.AddRange(
        [
            new() { Source = @"{preset}\ca-certificates", Path = "/opt/entreprise/" },
            new() { Source = @"D:\outils\inventaire", Path = "/usr/local/bin/inventaire", Mode = "0755", Owner = "root:root" },
        ]);
        files.Edit.Add(new() { Path = "/etc/ssh/sshd_config", Find = "^#?PermitRootLogin .*", Replace = "PermitRootLogin no", Regex = true });
        files.Links.AddRange([new() { Path = "/usr/local/bin/inv", Target = "inventaire" }, new() { Path = "etc/lien", Target = "/opt" }]);
        files.Permissions.Add(new() { Path = "/opt/entreprise", Mode = "0640", FolderMode = "0750", Owner = "root:adm", Recursive = true });
        return preset;
    }
}
