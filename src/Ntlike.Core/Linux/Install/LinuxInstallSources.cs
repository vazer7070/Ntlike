using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Install;

/// <summary>Dépôts de la distribution d'où viennent, à la construction, les paquets joints à un support Debian ou Ubuntu.</summary>
public static class LinuxInstallSources
{
    /// <summary>Lignes « adresse suite composants » ; vide si le nom de code de l'image est inconnu.</summary>
    public static IReadOnlyList<string> Of(LinuxImageInfo image, LinuxOptions options)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(options);
        if (image.Codename is not { Length: > 0 } name)
        {
            return [];
        }

        var isUbuntu = image.Distribution == "ubuntu";
        var isMain = !isUbuntu || image.Architecture is "amd64" or "i386" or null;
        var own = First(options.Install.Mirror, options.Repositories.Mirror);
        var mirror = own ?? (isUbuntu ? isMain ? "http://archive.ubuntu.com/ubuntu" : "http://ports.ubuntu.com/ubuntu-ports" : "http://deb.debian.org/debian");

        // Un miroir d'Ubuntu porte aussi la suite de sécurité ; celle de Debian est une autre archive.
        var security = First(options.Repositories.SecurityMirror) ?? (!isUbuntu ? "http://security.debian.org/debian-security" : own is null && isMain ? "http://security.ubuntu.com/ubuntu" : mirror);
        var isOld = !isUbuntu && PreseedWriter.Major(image) < 11;
        var components = isUbuntu ? "main restricted universe multiverse" : PreseedWriter.Major(image) < 12 ? "main contrib non-free" : "main contrib non-free non-free-firmware";
        return
        [
            $"{mirror} {name} {components}",
            $"{mirror} {name}-updates {components}",
            $"{security} {name}{(isOld ? "/updates" : "-security")} {components}",
        ];
    }

    private static string? First(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim().TrimEnd('/');
}
