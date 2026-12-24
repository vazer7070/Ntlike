using Ntlike.Core.Linux.Desktop;
using Ntlike.Core.Linux.Domain;
using Ntlike.Core.Linux.Kernel;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Software;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    private sealed partial class Checker
    {
        /// <summary>
        /// Chemins de l'ordinateur dans la section <c>linux</c>. Un élément qui peut aussi être un paquet, une adresse ou un nom n'est rendu que
        /// s'il désigne un fichier ; un chemin vide que son module signale déjà n'est pas exigé ici.
        /// </summary>
        private IEnumerable<(string Path, string? Value, bool Required)> LinuxHostPaths()
        {
            var linux = P.Linux;
            foreach (var (i, repository) in Items(linux.Repositories.Add).Where(r => r.Item.Enabled))
            {
                var path = Index("linux.repositories.add", i);
                yield return (path + ".url", OnlyFile(repository.Url, LinuxArguments.IsHostPath), false);
                yield return (path + ".key", OnlyFile(repository.Key, LinuxArguments.IsHostPath), false);
            }

            foreach (var (i, file) in Items(linux.Packages.Files))
            {
                yield return (Index("linux.packages.files", i), file, false);
            }

            foreach (var (i, snap) in Items(linux.Snaps.Install))
            {
                yield return (Index("linux.snaps.install", i) + ".file", snap.File, false);
                yield return (Index("linux.snaps.install", i) + ".assertion", snap.Assertion, false);
            }

            foreach (var (i, file) in Items(linux.Flatpaks.Files))
            {
                yield return (Index("linux.flatpaks.files", i), file, false);
            }

            foreach (var (i, remote) in Items(linux.Flatpaks.Remotes))
            {
                yield return (Index("linux.flatpaks.remotes", i) + ".url", OnlyFile(remote.Url, LinuxArguments.IsHostPath), false);
            }

            foreach (var (i, package) in Items(linux.Kernel.Install))
            {
                yield return (Index("linux.kernel.install", i), OnlyFile(package, LinuxKernelModule.IsFile), false);
            }

            foreach (var (i, firmware) in Items(linux.Kernel.Firmware))
            {
                yield return (Index("linux.kernel.firmware", i), firmware, false);
            }

            foreach (var (i, driver) in Items(linux.Kernel.Drivers))
            {
                yield return (Index("linux.kernel.drivers", i) + ".path", driver.Path, false);
            }

            yield return ("linux.kernel.signing.keyFile", linux.Kernel.Signing.KeyFile, false);
            yield return ("linux.kernel.signing.certificateFile", linux.Kernel.Signing.CertificateFile, false);
            foreach (var (i, wifi) in Items(linux.Network.Wifi))
            {
                yield return (Index("linux.network.wifi", i) + ".authorityFile", wifi.AuthorityFile, false);
                yield return (Index("linux.network.wifi", i) + ".certificateFile", wifi.CertificateFile, false);
            }

            foreach (var (i, connection) in Items(linux.Network.Connections))
            {
                yield return (Index("linux.network.connections", i), connection, true);
            }

            foreach (var (i, authority) in Items(linux.Security.Authorities))
            {
                yield return (Index("linux.security.authorities", i), authority, true);
            }

            var desktop = linux.Desktop;
            yield return ("linux.desktop.wallpaper", OnlyPicture(desktop.Wallpaper), false);
            yield return ("linux.desktop.lockScreen", OnlyPicture(desktop.LockScreen), false);
            yield return ("linux.desktop.loginScreen", OnlyPicture(desktop.LoginScreen), false);
            foreach (var (i, font) in Items(desktop.Fonts))
            {
                yield return (Index("linux.desktop.fonts", i), font, false);
            }

            foreach (var (i, shortcut) in Items(desktop.Shortcuts))
            {
                yield return (Index("linux.desktop.shortcuts", i) + ".icon", OnlyFile(shortcut.Icon, LinuxDesktopModule.IsHostFile), false);
            }

            foreach (var (i, copy) in Items(linux.Files.Copy))
            {
                yield return (Index("linux.files.copy", i) + ".source", copy.Source, false);
            }

            if (linux.Domain is { Enabled: true, Method: LinuxDomainMethod.Keytab } domain)
            {
                yield return ("linux.domain.keytabFile", domain.KeytabFile, false);
            }

            foreach (var (i, printer) in Items(linux.Printers))
            {
                yield return (Index("linux.printers", i) + ".ppdFile", printer.PpdFile, false);
            }

            foreach (var (i, software) in Items(linux.Software.Items).Where(s => s.Item.Enabled))
            {
                yield return (Index("linux.software.items", i) + ".source", Has(software.Source) && LinuxSoftwareModule.IsHostFile(software) ? software.Source : null, false);
            }

            foreach (var (i, script) in Items(linux.Scripts.Items).Where(s => s.Item.Enabled && !Has(s.Item.Content)))
            {
                yield return (Index("linux.scripts.items", i) + ".path", script.Path, false);
            }

            if (linux.Install.Enabled)
            {
                yield return ("linux.install.answerFile", linux.Install.AnswerFile, false);
                foreach (var (i, profile) in Items(linux.Install.Profiles))
                {
                    yield return (Index("linux.install.profiles", i) + ".answerFile", profile.AnswerFile, false);
                }
            }

            foreach (var (i, copy) in Items(linux.Media.Copy))
            {
                yield return (Index("linux.media.copy", i) + ".source", copy.Source, false);
            }

            foreach (var (i, copy) in Items(linux.Media.InitrdFiles))
            {
                yield return (Index("linux.media.initrdFiles", i) + ".source", copy.Source, false);
            }

            foreach (var (i, package) in Items(linux.Media.Packages))
            {
                yield return (Index("linux.media.packages", i), OnlyFile(package, LinuxMediaModule.IsFile), false);
            }

            yield return ("linux.media.whitelabel", linux.Media.Whitelabel, false);
            var output = linux.Output;
            yield return ("linux.output.iso.path", output.Iso.Enabled ? output.Iso.Path : null, false);
            yield return ("linux.output.disk.path", output.Disk.Enabled ? output.Disk.Path : null, false);
            yield return ("linux.output.archive.path", output.Archive.Enabled ? output.Archive.Path : null, false);
            yield return ("linux.output.archive.wsl.icon", output.Archive.Enabled ? output.Archive.Wsl.Icon : null, false);
            yield return ("linux.output.content.path", output.Content.Enabled ? output.Content.Path : null, false);

            static string? OnlyFile(string? value, Func<string, bool> isFile) => Has(value) && isFile(value!.Trim()) ? value : null;

            static string? OnlyPicture(string? value) => Has(value) && !LinuxDesktopModule.IsInImage(value!) ? value : null;
        }
    }
}
