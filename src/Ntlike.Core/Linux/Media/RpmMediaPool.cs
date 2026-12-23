using System.Globalization;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Linux.Media;

/// <summary>Paquets rpm joints au support, avec ce qui leur manque (<c>ntlike/repo</c>).</summary>
internal sealed class RpmMediaPool
{
    private readonly List<string> _arguments = [];
    private readonly List<LinuxInput> _inputs = [];

    private RpmMediaPool()
    {
    }

    /// <summary>Paquets montrés dans le plan.</summary>
    public List<string> Packages { get; } = [];

    /// <summary>Paquets demandés par les étapes et par <c>linux.media.packages</c> ; null s'il n'y en a pas.</summary>
    /// <param name="context">Contexte du plan.</param>
    /// <param name="content">Contenu du support.</param>
    /// <param name="basis">Ce que l'installation pose de toute façon : groupes et paquets.</param>
    public static RpmMediaPool? Of(LinuxPlanContext context, LinuxMediaContent content, IEnumerable<string> basis)
    {
        var (image, options, pool) = (context.Image, context.Options, new RpmMediaPool());
        var names = options.Media.EmbedPackages ? Trimmed(content.Packages) : [];
        foreach (var package in Trimmed(options.Media.Packages))
        {
            if (LinuxMediaModule.IsFile(package))
            {
                LinuxArguments.Add(pool._arguments, "file", LinuxArguments.Input(pool._inputs, context, "rpm", package));
                pool.Packages.Add(package);
            }
            else
            {
                names.Add(package);
            }
        }

        // Ceux que porte déjà la charge : il ne manque que ce dont ils dépendent.
        var local = options.Media.EmbedPackages ? Trimmed(options.Packages.Files) : [];
        LinuxArguments.Add(pool._arguments, "local", local.Select(f => LinuxArguments.Input(pool._inputs, context, "rpm", f)));
        pool.Packages.AddRange(local.Select(f => "dépendances de " + f));
        names = names.Distinct(StringComparer.Ordinal).ToList();
        pool.Packages.InsertRange(0, names);
        if (pool.Packages.Count == 0)
        {
            return null;
        }

        var major = PreseedWriter.Major(image).ToString(CultureInfo.InvariantCulture);
        var release = image.Family == LinuxFamily.Suse || image.Distribution == "fedora" ? image.Version ?? major : major;
        LinuxArguments.Add(pool._arguments, "arch", Architecture(image));
        LinuxArguments.Add(pool._arguments, "release", release);
        if (image.Family == LinuxFamily.RedHat)
        {
            LinuxArguments.Add(pool._arguments, "platform", $"platform:{(image.Distribution == "fedora" ? "f" : "el")}{major}");
        }

        if (options.Packages.Recommended == false)
        {
            LinuxArguments.Add(pool._arguments, "weak", "no");
        }

        LinuxArguments.Add(pool._arguments, "repo", Repositories(image, options).Select(r => string.Join(' ', r.Name, r.Kind, r.Address)));
        LinuxArguments.Add(pool._arguments, "repo", options.Repositories.Add.Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.Url)).Select(r => pool.Added(context, r, major)));
        LinuxArguments.Add(pool._arguments, "base", basis);
        LinuxArguments.Add(pool._arguments, "package", names);
        return pool;
    }

    /// <summary>Script de l'étape qui les joint.</summary>
    public LinuxScript Script(LinuxPlanContext context) => context.HostScript(
        "pool", "ntl_rpm_pool \"$SOURCE\" " + string.Join(' ', _arguments.Select(LinuxShell.Quote)),
        new Dictionary<string, string> { ["SOURCE"] = context.Common.Request.SourcePath }, _inputs);

    /// <summary>Architecture au sens de rpm.</summary>
    public static string Architecture(LinuxImageInfo image) => image.Architecture switch { null or "amd64" => "x86_64", "arm64" => "aarch64", "armhf" => "armv7hl", "ppc64el" => "ppc64le", "i386" => "i686", var other => other };

    /// <summary>Dépôts publics de la distribution, ou le miroir du preset ; aucun pour Red Hat et SUSE Linux Enterprise, qui demandent un abonnement.</summary>
    internal static IEnumerable<(string Name, string Kind, string Address)> Repositories(LinuxImageInfo image, LinuxOptions options)
    {
        var mirror = First(options.Repositories.Mirror);
        var major = PreseedWriter.Major(image);
        var isStream = image.Distribution == "centos";
        if (First(options.Install.Mirror) is { } tree)
        {
            yield return ("install", "baseurl", tree);
        }

        switch (image.Distribution)
        {
            case "fedora" when mirror is not null:
                yield return ("fedora", "baseurl", mirror + "/releases/$releasever/Everything/$basearch/os/");
                yield return ("updates", "baseurl", mirror + "/updates/$releasever/Everything/$basearch/");
                break;
            case "fedora":
                yield return ("fedora", "metalink", "https://mirrors.fedoraproject.org/metalink?repo=fedora-$releasever&arch=$basearch");
                yield return ("updates", "metalink", "https://mirrors.fedoraproject.org/metalink?repo=updates-released-f$releasever&arch=$basearch");
                break;
            case "almalinux" or "rocky" or "centos" when mirror is not null:
                foreach (var name in new[] { "BaseOS", "AppStream" }.Concat(options.Repositories.Suites.Any(s => s.Trim().Equals("crb", StringComparison.OrdinalIgnoreCase)) ? ["CRB"] : []))
                {
                    yield return (name, "baseurl", $"{mirror}/$releasever{(isStream ? "-stream" : string.Empty)}/{name}/$basearch/os/");
                }

                break;
            case "almalinux":
                foreach (var name in Names("baseos", "appstream", "extras", major < 9 ? "powertools" : "crb"))
                {
                    yield return (name, "mirrorlist", "https://mirrors.almalinux.org/mirrorlist/$releasever/" + name);
                }

                break;
            case "rocky":
                foreach (var name in Names("BaseOS", "AppStream", "extras", major < 9 ? "PowerTools" : "CRB"))
                {
                    yield return (name, "mirrorlist", $"https://mirrors.rockylinux.org/mirrorlist?arch=$basearch&repo={name}-$releasever");
                }

                break;
            case "centos" when major >= 9:
                foreach (var name in Names("baseos", "appstream", null, "crb"))
                {
                    yield return (name, "metalink", $"https://mirrors.centos.org/metalink?repo=centos-{name}-$releasever-stream&arch=$basearch&protocol=https,http");
                }

                break;
            case "opensuse-leap":
                // Leap 16 réunit tout dans « oss » ; Leap 15 tient les mises à jour à part.
                var leap = mirror ?? "https://download.opensuse.org";
                if (major >= 16)
                {
                    yield return ("oss", "baseurl", leap + "/distribution/leap/$releasever/repo/oss/$basearch");
                    break;
                }

                yield return ("oss", "baseurl", leap + "/distribution/leap/$releasever/repo/oss/");
                yield return ("update", "baseurl", leap + "/update/leap/$releasever/oss/");
                yield return ("sle", "baseurl", leap + "/update/leap/$releasever/sle/");
                yield return ("backports", "baseurl", leap + "/update/leap/$releasever/backports/");
                break;
            case "opensuse-tumbleweed":
                yield return ("oss", "baseurl", (mirror ?? "https://download.opensuse.org") + "/tumbleweed/repo/oss/");
                break;
        }

        IEnumerable<string> Names(string baseName, string applications, string? extras, string builder) =>
            new[] { baseName, applications, extras, options.Repositories.Suites.Any(s => s.Trim().ToLowerInvariant() is "crb" or "powertools") ? builder : null }.OfType<string>();
    }

    private string Added(LinuxPlanContext context, LinuxRepository repository, string major)
    {
        var id = context.Image.Distribution switch { "fedora" => "fedora", var d when context.Image.Family == LinuxFamily.RedHat => "rhel", { } d when d.StartsWith("opensuse", StringComparison.Ordinal) => "opensuse", _ => "sles" };
        var url = repository.Url.Trim().Replace("{id}", id, StringComparison.Ordinal).Replace("{version}", context.Image.Family == LinuxFamily.RedHat ? major : context.Image.Version ?? major, StringComparison.Ordinal);
        var kind = LinuxArguments.Extension(url) is ".rpm" or ".repo" ? "file" : url.Contains("metalink", StringComparison.Ordinal) ? "metalink" : url.Contains("mirrorlist", StringComparison.Ordinal) ? "mirrorlist" : "baseurl";
        return $"{(repository.Name.Trim() is { Length: > 0 } name ? name.Replace(' ', '-') : "ajout")} {kind} {(LinuxArguments.IsHostPath(url) ? LinuxArguments.Input(_inputs, context, "depot", url) : url)}";
    }

    private static List<string> Trimmed(IEnumerable<string> values) => values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).ToList();

    private static string? First(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().TrimEnd('/');
}
