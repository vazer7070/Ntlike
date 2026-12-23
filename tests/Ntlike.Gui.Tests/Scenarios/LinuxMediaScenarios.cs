using Ntlike.App.ViewModels.Linux;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Tests.Shared;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Page « Support » d'une image Linux, toutes ses listes remplies.</summary>
internal sealed class LinuxMediaScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(LinuxMediaViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("linux-support", static (host, _) =>
        {
            LinuxFilesScenarios.Open(host, CreatePreset());
            host.Session.LinuxImage = LinuxSamples.UbuntuServer();
            host.Session.SourcePath = CreateMedia();
            var page = host.Get<LinuxMediaViewModel>();
            LinuxFilesScenarios.Wait(page.OnActivatedAsync());
            foreach (var path in new[] { "/casper", "/pool", "/pool/main", "/pool/main/g" })
            {
                page.Explorer.Rows.First(r => r.Path == path).IsExpanded = true;
            }

            page.Copies.Selected = page.Copies.Rows[1];
            page.InitrdFiles.Selected = page.InitrdFiles.Rows[0];
        }),
    ];

    /// <summary>Support extrait dans un dossier temporaire.</summary>
    private static string CreateMedia()
    {
        var root = Path.Combine(Path.GetTempPath(), "ntlike-support");
        foreach (var file in new[]
        {
            ".disk/info", "EFI/boot/bootx64.efi", "boot/grub/grub.cfg", "casper/install-sources.yaml", "casper/ubuntu-server-minimal.squashfs", "casper/vmlinuz",
            "dists/resolute/Release", "doc/README", "md5sum.txt", "pool/main/g/grub2.deb", "pool/main/g/gcc.deb", "pool/main/l/linux.deb", "pool/restricted/n/nvidia.deb",
        })
        {
            var path = Path.Combine(root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, new byte[file.Length * 700]);
        }

        return root;
    }

    private static Preset CreatePreset()
    {
        var preset = LinuxSystemSample.Preset();
        var media = preset.Linux.Media;
        media.MenuTimeout = 5;
        media.MenuDefault = "Absente";
        media.RemoveEntries.Add("Test memory");
        media.KernelParameters.AddRange(["console=ttyS0,115200", "a=\"b"]);
        media.RemoveKernelParameters.Add("quiet");
        media.Copy.AddRange([new() { Source = @"{preset}\outils", Path = "/outils" }, new() { Source = @"{preset}\sommes.txt", Path = "/md5sum.txt" }, new()]);
        media.Remove.AddRange(["/pool/restricted", "/pool/main/g", "!/pool/main/g/grub2.deb", "/casper"]);
        media.Packages.AddRange(["openssh-server", @"{preset}\agent.deb", "deux mots"]);
        media.StartCommands.AddRange(["systemctl start ssh", "echo prêt >/dev/tty1"]);
        media.InstalledKernel = true;
        media.Whitelabel = @"{preset}\whitelabel.yaml";
        media.InitrdFiles.Add(new() { Source = @"{preset}\r8125.ko", Path = "/usr/lib/modules/r8125.ko" });
        var output = preset.Linux.Output;
        output.Iso.Label = "Étiquette";
        output.Iso.Path = @"{output}\postes.iso";
        output.Compact = true;
        return preset;
    }
}
