namespace Ntlike.Core.Linux.Packages;

/// <summary>Applications Flatpak (<c>linux.flatpaks</c>).</summary>
public sealed class LinuxFlatpakOptions
{
    /// <summary>Applications à retirer, par identifiant ; <c>*</c> accepté, <c>!</c> devant une exception.</summary>
    public List<string> Remove { get; set; } = new();

    /// <summary>Applications à ajouter, par identifiant (<c>org.videolan.VLC</c>), précédé d'un dépôt au besoin (<c>flathub/org.videolan.VLC</c>).</summary>
    public List<string> Install { get; set; } = new();

    /// <summary>Fichiers <c>.flatpak</c> et <c>.flatpakref</c> de l'ordinateur.</summary>
    public List<string> Files { get; set; } = new();

    /// <summary>Dépôts Flatpak ajoutés.</summary>
    public List<LinuxFlatpakRemote> Remotes { get; set; } = new();
}

/// <summary>Dépôt Flatpak.</summary>
public sealed class LinuxFlatpakRemote
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Adresse ou fichier <c>.flatpakrepo</c> ; une autre adresse est celle d'un dépôt sans signature.</summary>
    public string Url { get; set; } = string.Empty;
}
