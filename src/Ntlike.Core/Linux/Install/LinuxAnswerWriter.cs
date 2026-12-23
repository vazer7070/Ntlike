using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;

namespace Ntlike.Core.Linux.Install;

/// <summary>Écart relevé dans un fichier de réponses.</summary>
/// <param name="Line">Ligne, à partir de 1 ; 0 = tout le fichier.</param>
/// <param name="Message">Une phrase.</param>
public sealed record LinuxAnswerProblem(int Line, string Message)
{
    /// <summary>L'installeur s'arrêterait ou ignorerait tout le fichier.</summary>
    public bool IsError { get; init; } = true;
}

/// <summary>Format de réponses d'un installeur. Une équipe remplit sa classe sans modifier <see cref="All"/>.</summary>
public abstract class LinuxAnswerWriter
{
    /// <summary>Installeurs qui lisent ce format.</summary>
    public abstract IReadOnlyList<LinuxInstaller> Installers { get; }

    /// <summary>Nom du format (<c>autoinstall</c>).</summary>
    public abstract string Name { get; }

    /// <summary>Extension du fichier, avec le point.</summary>
    public abstract string Extension { get; }

    /// <summary>Faux tant que le format n'est pas écrit : l'installation garde alors ses questions.</summary>
    public virtual bool IsAvailable => true;

    /// <summary>Texte du fichier de réponses, secrets compris.</summary>
    public abstract string Write(LinuxAnswers answers);

    /// <summary>Ajoute au support le fichier de réponses et son entrée de menu.</summary>
    /// <param name="content">Contenu du support.</param>
    /// <param name="answers">Installation.</param>
    /// <param name="file">Fichier de réponses, sans son chemin sur le support : <see cref="Write"/>, ou celui de l'utilisateur.</param>
    public abstract void AddTo(LinuxMediaContent content, LinuxAnswers answers, LinuxFile file);

    /// <summary>Le même fichier, à un chemin du support.</summary>
    protected static LinuxFile Place(LinuxFile file, string path)
    {
        ArgumentNullException.ThrowIfNull(file);
        return new LinuxFile { Path = path, Content = file.Content, Source = file.Source, Mode = file.Mode, Sensitive = file.Sensitive };
    }

    /// <summary>Signale ce que cet installeur ne sait pas faire.</summary>
    /// <param name="context">Contexte du contrôle ; ses options donnent les autres sections.</param>
    /// <param name="install">Installation à contrôler : la principale, ou un profil avec les réglages qu'il reprend.</param>
    public virtual void Check(LinuxCheckContext context, LinuxInstallOptions install)
    {
    }

    /// <summary>Systèmes de fichiers que cette installation emploie ; la liste des partitions ne compte que si elle est appliquée.</summary>
    protected static IEnumerable<string> FileSystems(LinuxInstallOptions install)
    {
        ArgumentNullException.ThrowIfNull(install);
        return (install.Layout == LinuxDiskLayout.Custom ? install.Partitions.Select(p => p.FileSystem) : []).Prepend(install.FileSystem).OfType<string>().Select(n => n.Trim()).Where(n => n.Length > 0);
    }

    /// <summary>Le fichier de l'utilisateur est dans ce format : <see cref="Validate"/> peut le lire.</summary>
    /// <param name="path">Chemin du fichier.</param>
    public virtual bool Reads(string path) => true;

    /// <summary>Écarts d'un fichier de ce format ; vide s'il est correct.</summary>
    /// <param name="text">Texte du fichier.</param>
    /// <param name="image">Image visée, si elle est connue : ses questions et ses variantes.</param>
    public virtual IReadOnlyList<LinuxAnswerProblem> Validate(string text, LinuxImageInfo? image = null) => [];

    /// <summary>Vrai si ce texte est, d'après sa forme, un fichier de ce format.</summary>
    public virtual bool Recognizes(string text) => false;

    /// <summary>Formats connus.</summary>
    public static IReadOnlyList<LinuxAnswerWriter> All { get; } =
    [
        new AutoinstallWriter(),
        new PreseedWriter(),
        new UbiquityWriter(),
        new KickstartWriter(),
        new AutoYastWriter(),
        new AgamaWriter(),
        new ArchinstallWriter(),
    ];

    /// <summary>Format lu par un installeur, ou null s'il n'accepte aucune réponse (Calamares).</summary>
    public static LinuxAnswerWriter? For(LinuxInstaller installer) => All.FirstOrDefault(w => w.Installers.Contains(installer));
}
