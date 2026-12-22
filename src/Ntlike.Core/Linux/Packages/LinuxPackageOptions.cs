namespace Ntlike.Core.Linux.Packages;

/// <summary>Paquets d'une image Linux (<c>linux.packages</c>).</summary>
public sealed class LinuxPackageOptions
{
    /// <summary>Paquets à retirer, avec leurs réglages.</summary>
    public List<string> Remove { get; set; } = new();

    /// <summary>Paquets à ajouter depuis les dépôts.</summary>
    public List<string> Install { get; set; } = new();
}
