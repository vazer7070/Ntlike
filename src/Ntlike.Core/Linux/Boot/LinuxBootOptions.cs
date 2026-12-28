using Ntlike.Core.Security;

namespace Ntlike.Core.Linux.Boot;

/// <summary>Mot de passe et images du démarrage (<c>linux.boot</c>).</summary>
public sealed class LinuxBootOptions
{
    /// <summary>Mot de passe demandé pour modifier une entrée du menu ou ouvrir sa console ; les entrées démarrent sans lui.</summary>
    public SecretValue? Password { get; set; }

    /// <summary>Fond du menu de démarrage : image de l'ordinateur, ou chemin de l'image Linux.</summary>
    public string? Background { get; set; }

    /// <summary>Thème de GRUB : dossier ou archive de l'ordinateur, avec un <c>theme.txt</c> ; remplace le fond.</summary>
    public string? MenuTheme { get; set; }

    /// <summary>Logo de l'écran de démarrage : image de l'ordinateur, ou chemin de l'image Linux.</summary>
    public string? Logo { get; set; }

    /// <summary>Thème de Plymouth : dossier ou archive de l'ordinateur, avec un fichier <c>.plymouth</c>.</summary>
    public string? SplashTheme { get; set; }
}
