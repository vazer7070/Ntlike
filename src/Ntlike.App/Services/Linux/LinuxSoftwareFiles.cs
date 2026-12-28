using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Software;
using Ntlike.Core.Planning;

namespace Ntlike.App.Services.Linux;

/// <summary>Reconnaît les logiciels Linux d'après leur nom de fichier ou leur adresse.</summary>
internal static partial class LinuxSoftwareFiles
{
    internal const string Filter =
        "Logiciels (*.deb;*.rpm;*.run;*.sh;*.bin;*.tar.*;*.tgz;*.zip;*.AppImage;*.snap;*.flatpak;*.flatpakref;*.pkg.tar.*)|*.deb;*.rpm;*.run;*.sh;*.bin;*.tar;*.tar.*;*.tgz;*.txz;*.zip;*.AppImage;*.snap;*.flatpak;*.flatpakref|Tous les fichiers (*.*)|*.*";

    public static bool IsUrl(string? source) => source?.Contains("://", StringComparison.Ordinal) == true;

    /// <summary>La source est un fichier de cet ordinateur.</summary>
    public static bool IsFile(LinuxSoftwareItem item) =>
        !string.IsNullOrWhiteSpace(item.Source) && !IsUrl(item.Source) && !LinuxSoftwareModule.IsIdentifier(item)
        && (item.Kind is not (LinuxSoftwareKind.Snap or LinuxSoftwareKind.Flatpak) || KnownKind(item.Source) == item.Kind);

    /// <summary>Nature d'un fichier ; un nom inconnu est pris pour un programme d'installation.</summary>
    public static LinuxSoftwareKind KindOf(string source) => KnownKind(source) ?? LinuxSoftwareKind.Installer;

    /// <summary>« code_1.93.1_amd64.deb » : « code ».</summary>
    public static string NameOf(string source)
    {
        var file = FileName(source);
        var stem = Extension().Replace(file, string.Empty);
        var name = Version().Replace(stem, string.Empty);
        return name.Length > 0 ? name : stem.Length > 0 ? stem : file;
    }

    public static string FileName(string source) => source.Split('?', '#')[0].TrimEnd('/', '\\').Split('/', '\\')[^1];

    /// <summary>Logiciels d'un dossier et de ses sous-dossiers.</summary>
    public static IReadOnlyList<string> Find(string folder, IPlanInputs inputs) =>
        [.. inputs.EnumerateFiles(folder, "*", recurse: true).Where(f => KnownKind(f) is not null)];

    private static LinuxSoftwareKind? KnownKind(string source)
    {
        var name = FileName(source).ToLowerInvariant();
        bool Ends(params string[] endings) => endings.Any(e => name.EndsWith(e, StringComparison.Ordinal));
        return Ends(".deb", ".rpm") || name.Contains(".pkg.tar", StringComparison.Ordinal) ? LinuxSoftwareKind.Package
            : Ends(".appimage") ? LinuxSoftwareKind.AppImage
            : Ends(".snap") ? LinuxSoftwareKind.Snap
            : Ends(".flatpak", ".flatpakref") ? LinuxSoftwareKind.Flatpak
            : Ends(".zip", ".tar", ".tgz", ".txz", ".tbz2") || name.Contains(".tar.", StringComparison.Ordinal) ? LinuxSoftwareKind.Archive
            : Ends(".run", ".sh", ".bin") ? LinuxSoftwareKind.Installer
            : null;
    }

    [GeneratedRegex(@"(\.pkg)?\.tar(\.\w+)?$|\.(deb|rpm|run|sh|bin|zip|tgz|txz|tbz2|appimage|snap|flatpak|flatpakref)$", RegexOptions.IgnoreCase)]
    private static partial Regex Extension();

    /// <summary>Tout ce qui suit la version, ou l'architecture : « _1.93.1_amd64 », « -3.2-1.x86_64 ».</summary>
    [GeneratedRegex(@"[-_.](v?\d+[.\d].*|\d+|(linux[-_.]?)?(amd64|x86[-_]64|x64|arm64|aarch64|noarch|all).*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Version();
}
