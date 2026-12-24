using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Linux.Install;

/// <summary>Fichier de réponses d'une installation du preset, sans l'image refaite.</summary>
/// <param name="Name">Nom du fichier (<c>auto.yaml</c>, <c>auto-2.cfg</c>).</param>
/// <param name="Title">Titre de l'installation dans le menu.</param>
/// <param name="Text">Contenu ; null si le preset donne son propre fichier, dans <paramref name="Source"/>.</param>
/// <param name="Source">Fichier de l'utilisateur sur l'ordinateur, ou null.</param>
/// <param name="Writer">Format.</param>
public sealed record LinuxAnswerFile(string Name, string Title, string? Text, string? Source, LinuxAnswerWriter Writer);

/// <summary>Fichiers de réponses d'un preset, seuls : aperçu, <c>ntlike answer generate</c>.</summary>
public static class LinuxAnswerFiles
{
    /// <summary>
    /// Fichiers de toutes les installations, comme sur le support, même si <c>linux.install</c> est désactivé. Un compte dont l'installeur refuse le nom
    /// y est en plus : sur le support, il est dans l'image.
    /// </summary>
    /// <param name="context">Contexte ; ses secrets paraissent dans les textes : un résolveur masqué donne un aperçu.</param>
    /// <param name="image">Image, ou <see cref="Sample"/>.</param>
    /// <returns>Vide si l'installeur de l'image n'accepte aucune réponse.</returns>
    public static IReadOnlyList<LinuxAnswerFile> Generate(PlanContext context, LinuxImageInfo image)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(image);
        if (LinuxAnswerWriter.For(image.Installer) is not { IsAvailable: true } writer)
        {
            return [];
        }

        var plan = new LinuxPlanContext(context, image);
        var content = new LinuxMediaContent();
        foreach (var module in LinuxModules.All.Where(m => m is not LinuxInstallModule))
        {
            // Le noyau installé et ses paramètres font partie des réponses.
            module.PlanMedia(content, plan);
        }

        return LinuxAnswers.All(plan, content, isAlone: true)
            .Select(a => a.Install.AnswerFile is { Length: > 0 } own
                ? new LinuxAnswerFile(a.Id + writer.Extension, a.Title, null, plan.HostPath(own), writer)
                : new LinuxAnswerFile(a.Id + writer.Extension, a.Title, writer.Write(a), null, writer))
            .ToList();
    }

    /// <summary>Image réduite à son installeur, pour écrire des réponses sans image.</summary>
    public static LinuxImageInfo Sample(LinuxInstaller installer) => installer switch
    {
        LinuxInstaller.Subiquity or LinuxInstaller.DesktopProvision or LinuxInstaller.Ubiquity => new() { Kind = LinuxImageKind.Casper, Family = LinuxFamily.Debian, Distribution = "ubuntu", Installer = installer },
        LinuxInstaller.DebianInstaller => new() { Kind = LinuxImageKind.DebianInstaller, Family = LinuxFamily.Debian, Distribution = "debian", Installer = installer },
        LinuxInstaller.Anaconda => new() { Kind = LinuxImageKind.Anaconda, Family = LinuxFamily.RedHat, Installer = installer },
        LinuxInstaller.Yast or LinuxInstaller.Agama => new() { Kind = LinuxImageKind.SuseInstaller, Family = LinuxFamily.Suse, Installer = installer },
        LinuxInstaller.Archinstall => new() { Kind = LinuxImageKind.Archiso, Family = LinuxFamily.Arch, Distribution = "arch", Installer = installer },
        _ => new() { Kind = LinuxImageKind.RootFileSystem, Installer = installer },
    };
}
