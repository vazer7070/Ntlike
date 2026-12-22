namespace Ntlike.Core.Linux.Packages;

/// <summary>Applications Flatpak (<c>linux.flatpaks</c>).</summary>
public sealed class LinuxFlatpakOptions
{
    /// <summary>Applications à retirer, par identifiant.</summary>
    public List<string> Remove { get; set; } = new();

    /// <summary>Applications à ajouter, par identifiant (<c>org.videolan.VLC</c>).</summary>
    public List<string> Install { get; set; } = new();

    /// <summary>Dépôts Flatpak ajoutés.</summary>
    public List<LinuxFlatpakRemote> Remotes { get; set; } = new();
}

/// <summary>Dépôt Flatpak.</summary>
public sealed class LinuxFlatpakRemote
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Adresse du fichier <c>.flatpakrepo</c>.</summary>
    public string Url { get; set; } = string.Empty;
}
