namespace Ntlike.Core.Linux.FirstBoot;

/// <summary>Premier démarrage du poste (<c>linux.firstBoot</c>).</summary>
public sealed class LinuxFirstBootOptions
{
    /// <summary>L'écran de connexion n'apparaît qu'à la fin des étapes.</summary>
    public bool HoldLogin { get; set; } = true;

    /// <summary>Attente du réseau, en secondes, pour les étapes qui en ont besoin.</summary>
    public int NetworkTimeoutSeconds { get; set; } = 300;

    /// <summary>Nombre maximal de redémarrages demandés par les étapes ; au-delà, la suite continue sans redémarrer.</summary>
    public int MaximumRestarts { get; set; } = 10;

    /// <summary>Redémarre toujours à la fin.</summary>
    public bool RestartWhenDone { get; set; }
}
