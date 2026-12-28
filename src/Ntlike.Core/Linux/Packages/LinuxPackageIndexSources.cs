using System.Globalization;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Planning;

namespace Ntlike.Core.Linux.Packages;

/// <summary>Dépôts du poste qu'installera une image sans système à ouvrir, lus par le système Linux qui construit (<c>ntl_index_media</c>).</summary>
internal static class LinuxPackageIndexSources
{
    /// <summary>Arguments « genre valeur » ; aucun dépôt pour une installation hors ligne, ni pour un éditeur qui demande un abonnement.</summary>
    public static List<string> Arguments(LinuxPlanContext context, List<LinuxInput> inputs)
    {
        var (image, options) = (context.Image, context.Options);
        var arguments = new List<string>();
        LinuxArguments.Add(arguments, "arch", image.Architecture);
        if (options.Install.Offline == true)
        {
            return arguments;
        }

        var major = PreseedWriter.Major(image).ToString(CultureInfo.InvariantCulture);
        if (image.Family == LinuxFamily.Debian)
        {
            LinuxArguments.Add(arguments, "deb", LinuxInstallSources.Installed(image, options));
        }
        else
        {
            LinuxArguments.Add(arguments, "release", image.Family == LinuxFamily.Suse || image.Distribution == "fedora" ? image.Version ?? major : major);
            LinuxArguments.Add(arguments, "repo", RpmMediaPool.Repositories(image, options).Select(r => string.Join(' ', r.Name, r.Kind, r.Address)));
        }

        foreach (var repository in options.Repositories.Add.Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.Url)))
        {
            Add(context, repository, major, arguments, inputs);
        }

        return arguments;
    }

    private static void Add(LinuxPlanContext context, LinuxRepository repository, string major, List<string> arguments, List<LinuxInput> inputs)
    {
        var image = context.Image;
        var isDebian = image.Family == LinuxFamily.Debian;
        var url = Expand(repository.Url);
        var extension = LinuxArguments.Extension(url);
        if (url.StartsWith("ppa:", StringComparison.OrdinalIgnoreCase))
        {
            var owner = url[4..];
            url = $"https://ppa.launchpadcontent.net/{(owner.Contains('/', StringComparison.Ordinal) ? owner : owner + "/ppa")}/ubuntu";
        }

        // Le paquet d'un éditeur qui déclare son dépôt ne se lit qu'installé ; un espace couperait la ligne.
        if (isDebian && extension.Length > 0 || !LinuxArguments.IsHostPath(url) && url.Any(char.IsWhiteSpace))
        {
            LinuxArguments.Add(arguments, "unread", repository.Name.Trim().Length > 0 ? repository.Name : url);
            return;
        }

        var address = LinuxArguments.IsHostPath(url) ? LinuxArguments.Input(inputs, context, "depot", url) : url;
        if (isDebian)
        {
            var suite = Expand(repository.Suite is { } own && !string.IsNullOrWhiteSpace(own) ? own : "{codename}");
            var components = repository.Components.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).DefaultIfEmpty("main");
            LinuxArguments.Add(arguments, "deb", string.Join(' ', new[] { address == url ? url : "input:" + address, suite }.Concat(suite.EndsWith('/') ? [] : components)));
            return;
        }

        var kind = extension is ".rpm" or ".repo" ? "file" : url.Contains("metalink", StringComparison.Ordinal) ? "metalink" : url.Contains("mirrorlist", StringComparison.Ordinal) ? "mirrorlist" : "baseurl";
        LinuxArguments.Add(arguments, "repo", $"{(repository.Name.Trim() is { Length: > 0 } name ? name.Replace(' ', '-') : "ajout")} {kind} {address}");

        string Expand(string text) => text.Trim()
            .Replace("{id}", image.Family switch
            {
                LinuxFamily.RedHat => image.Distribution == "fedora" ? "fedora" : "rhel",
                LinuxFamily.Suse => image.Distribution?.StartsWith("opensuse", StringComparison.Ordinal) == true ? "opensuse" : "sles",
                _ => image.Distribution,
            }, StringComparison.Ordinal)
            .Replace("{version}", image.Family == LinuxFamily.Suse || image.Distribution == "ubuntu" ? image.Version ?? major : major, StringComparison.Ordinal)
            .Replace("{codename}", image.Codename, StringComparison.Ordinal);
    }
}
