using Ntlike.Core.Linux.Planning;

namespace Ntlike.Core.Linux.Media;

/// <summary>Contenu du support et menu de démarrage (<c>linux.media</c>).</summary>
/// <remarks>Les menus sont changés par <see cref="LinuxBootMenus.Apply"/>, d'après les mêmes options.</remarks>
public sealed class LinuxMediaModule : LinuxModule
{
    public override string Section => "media";

    public override void PlanMedia(LinuxMediaContent content, LinuxPlanContext context)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(context);
        var options = context.Options.Media;
        content.Files.AddRange(options.Copy
            .Where(c => !string.IsNullOrWhiteSpace(c.Source))
            .Select(c => new LinuxFile { Path = Target(c), Source = context.HostPath(c.Source.Trim()) }));
        content.Remove.AddRange(options.Remove.Where(r => !string.IsNullOrWhiteSpace(r)));
    }

    /// <summary>Chemin sur le support ; vide ou terminé par « / » : un dossier qui reçoit la source.</summary>
    private static string Target(LinuxMediaCopy copy)
    {
        var path = copy.Path.Trim().Replace('\\', '/').TrimStart('/');
        var name = copy.Source.Trim().TrimEnd('/', '\\');
        return path.Length == 0 || path.EndsWith('/') ? path + name[(name.LastIndexOfAny(['/', '\\']) + 1)..] : path;
    }
}
