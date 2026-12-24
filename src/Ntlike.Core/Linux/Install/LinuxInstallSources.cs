using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Install;

/// <summary>Dépôts de la distribution : ceux d'où viennent, à la construction, les paquets joints à un support Debian ou Ubuntu, et ceux du poste.</summary>
public static class LinuxInstallSources
{
    /// <summary>Lignes « adresse suite composants » ; vide si le nom de code de l'image est inconnu.</summary>
    public static IReadOnlyList<string> Of(LinuxImageInfo image, LinuxOptions options) =>
        Lines(image, options, (options?.Repositories.Mirror, options?.Repositories.SecurityMirror), image?.Distribution == "ubuntu" ? Ubuntu : Major(image) < 12 ? ["main", "contrib", "non-free"] : ["main", "contrib", "non-free", "non-free-firmware"], []);

    /// <summary>Dépôts d'un poste installé sans miroir : l'installeur Debian ne lui laisse que son support.</summary>
    /// <inheritdoc cref="Of"/>
    public static IReadOnlyList<string> Installed(LinuxImageInfo image, LinuxOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        string[] components = image?.Distribution == "ubuntu" ? Ubuntu : [.. Major(image) < 12 ? ["main"] : new[] { "main", "non-free-firmware" }, .. options.Install.ThirdParty ? ["contrib", "non-free"] : Array.Empty<string>()];
        return Lines(image, options, LinuxAnswers.MachineMirrors(options), components.Union(Words(options.Repositories.Components)), Words(options.Repositories.Suites));
    }

    private static readonly string[] Ubuntu = ["main", "restricted", "universe", "multiverse"];

    private static int Major(LinuxImageInfo? image) => image is null ? 0 : PreseedWriter.Major(image);

    private static IEnumerable<string> Words(IEnumerable<string> values) => values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim());

    private static IReadOnlyList<string> Lines(LinuxImageInfo? image, LinuxOptions? options, (string? Main, string? Security) mirrors, IEnumerable<string> names, IEnumerable<string> suites)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(options);
        if (image.Codename is not { Length: > 0 } name)
        {
            return [];
        }

        var isUbuntu = image.Distribution == "ubuntu";
        var isMain = IsMain(image);
        var own = First(options.Install.Mirror, mirrors.Main);
        var mirror = own ?? Publisher(image);

        // Un miroir d'Ubuntu porte aussi la suite de sécurité ; celle de Debian est une autre archive.
        var security = First(mirrors.Security) ?? (!isUbuntu ? "http://security.debian.org/debian-security" : own is null && isMain ? "http://security.ubuntu.com/ubuntu" : mirror);
        var isOld = !isUbuntu && PreseedWriter.Major(image) < 11;
        var components = string.Join(' ', names);
        return
        [
            $"{mirror} {name} {components}",
            $"{mirror} {name}-updates {components}",
            $"{security} {name}{(isOld ? "/updates" : "-security")} {components}",
            .. suites.Select(s => s.StartsWith(name, StringComparison.Ordinal) ? s : $"{name}-{s}").Except([name, name + "-updates", name + "-security"]).Select(s => $"{mirror} {s} {components}"),
        ];
    }

    /// <summary>Archive de la distribution, sans miroir choisi.</summary>
    internal static string Publisher(LinuxImageInfo image) => image.Distribution != "ubuntu" ? "http://deb.debian.org/debian"
        : IsMain(image) ? "http://archive.ubuntu.com/ubuntu" : "http://ports.ubuntu.com/ubuntu-ports";

    /// <summary>Miroir que demande l'installeur Debian : celui du preset, sinon l'archive de la distribution.</summary>
    internal static Uri Mirror(LinuxImageInfo image, string? mirror) => Uri.TryCreate(mirror, UriKind.Absolute, out var own) ? own : new Uri(Publisher(image));

    /// <summary>Architecture de l'archive principale d'Ubuntu ; les autres sont dans la sienne.</summary>
    private static bool IsMain(LinuxImageInfo image) => image.Distribution != "ubuntu" || image.Architecture is "amd64" or "i386" or null;

    private static string? First(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim().TrimEnd('/');
}
